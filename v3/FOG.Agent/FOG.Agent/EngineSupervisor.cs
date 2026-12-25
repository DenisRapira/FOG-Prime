using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FOG.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FOG.Agent;

public sealed class EngineSupervisor(IOptions<AgentOptions> options, RuntimeIntegrityVerifier integrityVerifier, ProfileCatalog catalog, ConnectionHealthChecker healthChecker, CompatibilityGuard compatibilityGuard, ExternalTunnelDetector tunnelDetector, DriverConflictBackoff driverBackoff, ProfileRotation profileRotation, PreferredProfileStore preferredProfileStore, WinDivertServiceManager winDivertService, EngineSessionLeaseStore sessionLeaseStore, ILogger<EngineSupervisor> logger)
{
	internal enum HealthCheckKind
	{
		Regular,
		Direct,
		Startup,
		Confirmation,
        Manual
	}

	private sealed record ProbeTopology(long Generation, string NetworkIdentity, AccessContext Context);

	private sealed class ProbeCancellation(long generation, CancellationToken caller, ILogger logger)
	{
		private readonly object _sync = new object();

		private readonly CancellationTokenSource _source = CancellationTokenSource.CreateLinkedTokenSource(caller);

		private Task? _cancellation;

		private bool _completed;

		public long Generation { get; } = generation;

		public CancellationToken Token => _source.Token;

		public TaskCompletionSource Superseded { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		public Task Cleanup { get; private set; } = Task.CompletedTask;

		public void Supersede()
		{
			lock (_sync)
			{
				if (!_completed && _cancellation == null)
				{
					Superseded.TrySetResult();
					_cancellation = _source.CancelAsync();
				}
			}
		}

		public void Complete(Task? pending)
		{
			lock (_sync)
			{
				_completed = true;
                if (_cancellation==null && pending is { IsCompletedSuccessfully:true })
                {
                    _source.Dispose();
                    return;
                }
				Cleanup = Task.Run(async () =>
				{
					_ = 1;
					try
					{
						if (pending != null)
						{
							try
							{
								await pending.ConfigureAwait(continueOnCapturedContext: false);
							}
							catch (OperationCanceledException)
							{
							}
							catch (Exception ex2)
							{
								LoggerExtensions.LogDebug(logger, ex2, "Retired health probe failed", Array.Empty<object>());
							}
						}
						if (_cancellation != null)
						{
							try
							{
								await _cancellation.ConfigureAwait(continueOnCapturedContext: false);
								return;
							}
							catch (Exception ex3)
							{
								LoggerExtensions.LogDebug(logger, ex3, "Health probe cancellation callback failed", Array.Empty<object>());
								return;
							}
						}
					}
					finally
					{
						_source.Dispose();
					}
				});
			}
		}
	}

	private sealed class EngineInstance(Process process, string profileId, DateTimeOffset startedAt)
	{
		public volatile bool StopRequested;

		public int DriverConflictRecorded;

		public GameFilterAssetLease? GameAssets;

		public ExperimentalEngineControl? TargetedControl;

		public Process Process { get; } = process;

		public string ProfileId { get; } = profileId;

		public DateTimeOffset StartedAt { get; } = startedAt;
	}

	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private readonly GameFilterSettings _gameFilterSettings = new GameFilterSettings(Path.Combine(options.Value.ResolveDataDirectory(), "game-filter.json"));

	private bool? _gameFilterEnabled;

	private readonly HealthRefreshSignal _healthRefresh = new HealthRefreshSignal();

	private readonly HealthRefreshSignal _environmentRefresh = new HealthRefreshSignal();

	private ProbeTopology? _observedTopology;
    private long _manualUntil;
    private readonly ConnectivityTracker _connectivity = new();
    private RecoveryReport? _lastRecovery;
    private DateTimeOffset? _lastRecoveryAt;
    private EngineInstance? _unconfirmed;
    private (int Pid,long Started)? _priorEngine;
    private bool? _engineChanged;

	private long _topologyGeneration;
    private long _historyEpoch, _publicationSequence;
    private readonly StabilityMonitor _stability = new();
    private StabilitySample? _batchStability;
    private sealed record Published(long Generation,AgentSnapshot Data);


	private long _adapterSnapshotGeneration;

	private ProbeCancellation? _activeProbe;

	private ProbeTopology? _lastProbeTopology;

	private readonly Func<HealthCheckKind, CancellationToken, Task<IReadOnlyList<ProbeResult>>> _checkHealth = (HealthCheckKind kind, CancellationToken token) => kind switch
	{
		HealthCheckKind.Direct => healthChecker.CheckDirectAsync(token),
        HealthCheckKind.Manual => healthChecker.CheckManualAsync(token), 
		HealthCheckKind.Startup => healthChecker.CheckStartupAsync(token), 
		HealthCheckKind.Confirmation => healthChecker.CheckStartupAsync(token, confirm: true), 
		_ => healthChecker.CheckAsync(token), 
	};

	private readonly ProfileSearch _profileSearch = new ProfileSearch();


	private EngineInstance? _engine;

	private EngineProfile? _activeProfile;

	private readonly ServiceLearning _services = new(options.Value.ResolveDataDirectory());
    private readonly bool _localMode = options.Value.StandDirectory==null && LocalMode.Enabled;
    private long _nextGatewayTrial;
    private int _failedTrials;
    private ProbeTopology? _gatewayTrial;
    private ProbeCancellation? _automaticProbe;
    private int _trialPid;

    internal async Task<bool> RunPendingTrialAsync(CancellationToken token)
    {
        var request=Interlocked.Exchange(ref _gatewayTrial,null);
        if(request == null) return false;
        await CheckDiscordRecoveryAsync(token,request);
        return true;
    }

    private readonly EndpointHistory _history = new();
	private readonly AdaptiveCore _adaptive = new(options.Value.ResolveDataDirectory());

	internal TimeSpan NextHealthInterval(AgentSnapshot snapshot) =>
		_connectivity.Interval(_adaptive.Interval(snapshot.TransportMode, snapshot.State),
            snapshot.State, Random.Shared.NextDouble() * 0.1 - 0.05);
	private IReadOnlyList<ProbeResult> _lastProbes = Array.Empty<ProbeResult>();

	private Published _latestSnapshot = new(0,new AgentSnapshot("stopped", EngineRunning: false, ConnectionHealthy: false, null, DateTimeOffset.UtcNow, Array.Empty<ProbeResult>(), null, "stopped"));

	private CompatibilityInfo? _compatibility;

	private string? _activeTunnel;


	private bool _directMode;


	private volatile bool _desiredRunning;


	private string? _lastProbeLogSignature;

	private DateTimeOffset _lastProbeLogAt;

	private bool _preferredProfileLoaded;

	private string? _rememberedProfileId;

	private string? _preferredContext;

	private bool _startupQualificationPending;

	private int _startupQualificationFailures;



	private bool GameFilterEnabled
	{
		get
		{
			bool valueOrDefault = _gameFilterEnabled == true;
			if (!_gameFilterEnabled.HasValue)
			{
				valueOrDefault = _gameFilterSettings.Load();
				_gameFilterEnabled = valueOrDefault;
				return valueOrDefault;
			}
			return valueOrDefault;
		}
	}

	private HealthCheckKind EngineHealthCheckKind
	{
		get
		{
			if (_startupQualificationPending)
			{
				if (_startupQualificationFailures <= 0)
				{
					return HealthCheckKind.Startup;
				}
				return HealthCheckKind.Confirmation;
			}
			return HealthCheckKind.Regular;
		}
	}

    private string CurrentState
    {
        get
        {
            if (!_desiredRunning && !IsRunning) return "stopped";
            if (_startupQualificationPending) return "recovering";
            if (!IsRunning && !_directMode && _lastProbeTopology?.Context is null or AccessContext.Home)
                return "recovering";
            return _connectivity.Current is { Status: "healthy" } report && report.Fresh(DateTimeOffset.UtcNow)
                ? "ready" : "degraded";
        }
    }

	private bool IsRunning
	{
		get
		{
			try
			{
				EngineInstance engine = _engine;
				int result;
				if (engine != null)
				{
					Process process = engine.Process;
					if (process != null)
					{
						result = ((!process.HasExited) ? 1 : 0);
						goto IL_0020;
					}
				}
				result = 0;
				goto IL_0020;
				IL_0020:
				return (byte)result != 0;
			}
			catch (InvalidOperationException)
			{
				return false;
			}
		}
	}

	public Task<RecoveryReport> CheckDiscordRecoveryAsync(CancellationToken cancellationToken)
        => CheckDiscordRecoveryAsync(cancellationToken,null);

    private async Task<RecoveryReport> CheckDiscordRecoveryAsync(CancellationToken cancellationToken, ProbeTopology? expected)
	{
		if (!(await _gate.WaitAsync(0, cancellationToken)))
		{
			return TargetedRecovery.Report("busy", "FOG is changing state. Try after the connection settles.");
		}
		ProbeCancellation cancellation = null;
		Task<RecoveryReport> pending = null;
		try
		{
			ProbeTopology topology = CaptureProbeTopology();
			cancellation = new ProbeCancellation(topology.Generation, cancellationToken, (ILogger)(object)logger);
			Volatile.Write(ref _activeProbe, cancellation);
            if(expected!=null) Volatile.Write(ref _automaticProbe,cancellation);
			ExperimentalEngineControl experimentalEngineControl = _engine?.TargetedControl;
			if (topology.Context != AccessContext.Home || !_desiredRunning || !IsRunning)
                return TargetedRecovery.Report("skipped","No current home session.");
            // The foreground check is diagnostic only. It can never obtain a rule lease.
            IRecoveryTransport transport = expected != null && experimentalEngineControl != null
                ? experimentalEngineControl : new StartupOnlyRecoveryTransport();
            if (_unconfirmed != null && ReferenceEquals(_unconfirmed,_engine))
            {
                if (experimentalEngineControl == null || !await experimentalEngineControl.ConfirmIdleAsync(cancellation.Token))
                    return TargetedRecovery.Report("rollback-unconfirmed","Waiting for native idle acknowledgement.");
                _unconfirmed = null;
                _lastRecovery = null;
                _lastRecoveryAt = null;
            }
            if (expected!=null && (_stability.Current?.Guarded==true || !LocalMode.Enabled || !Equals(expected,topology) ||
                !_desiredRunning || !IsRunning || _engine.Process.Id!=_trialPid || !transport.SupportsNewFlowRules ||
                !IsCurrentTopology(topology,true) || DiscordGatewayEvidence.Read(DateTimeOffset.UtcNow.AddMinutes(-2)).Gateway!=false))
                return TargetedRecovery.Report("skipped","No current desktop outage.");
			TargetedRecovery targetedRecovery = new TargetedRecovery(new DiscordRecoveryProbe(healthChecker), transport, Capture,
                expected==null?null:since=>DiscordGatewayEvidence.Read(since).Gateway==true);
			pending = targetedRecovery.RunAsync(cancellation.Token);
			RecoveryReport recoveryReport = await pending;
            if (recoveryReport.Status == "rollback-unconfirmed") _unconfirmed = _engine;
			if (!IsCurrentTopology(topology,true))
			{
				DiscardStaleProbes();
                return _unconfirmed != null ? RecordTrial("rollback-unconfirmed") :
                    TargetedRecovery.Report("network-changed", "Network changed; measurements discarded.");
			}
			LoggerExtensions.LogInformation((ILogger)(object)logger, "Scoped Gateway result {Status}; applied={Applied}; committed={Committed}; pid={Pid}; before={BeforeMedian}ms; after={AfterMedian}ms", new object[6]
			{
				recoveryReport.Status,
				recoveryReport.Applied,
				recoveryReport.Committed,
				recoveryReport.EnginePid,
				recoveryReport.BeforeGateway.MedianMs,
				recoveryReport.AfterGateway.MedianMs
			});
            if (expected != null)
            {
                _lastRecovery = recoveryReport with { EnginePid = null, Evidence = string.Empty,
                    Before = Array.Empty<RecoverySample>(), After = Array.Empty<RecoverySample>() };
                _lastRecoveryAt = DateTimeOffset.UtcNow;
                _failedTrials = recoveryReport.Committed || recoveryReport.Status=="reachable"
                    ? 0 : Math.Min(3,_failedTrials+1);
                _nextGatewayTrial = Environment.TickCount64 + TrialDelayMs(_failedTrials);
                if (recoveryReport.Committed) _healthRefresh.Request();
            }
            if(expected!=null && recoveryReport.Committed && _activeProfile!=null)
                _services.Clear(GetPreferredContext(topology.NetworkIdentity),_activeProfile.Id);
			return recoveryReport;
		}
		finally
		{
			if (cancellation != null)
			{
				Interlocked.CompareExchange(ref _automaticProbe, null, cancellation);
                Interlocked.CompareExchange(ref _activeProbe, null, cancellation);
				cancellation.Complete(pending);
			}
			_gate.Release();
		}
		RecoveryContext Capture()
		{
            if(!IsRunning || tunnelDetector.Context()!=AccessContext.Home || expected!=null && !LocalMode.Enabled)
                throw new InvalidOperationException("Environment changed.");
			return new RecoveryContext(tunnelDetector.GetNetworkIdentity(), Interlocked.Read(in _topologyGeneration), IsRunning ? new int?(_engine.Process.Id) : ((int?)null), IsRunning ? new long?(_engine.StartedAt.UtcTicks) : ((long?)null));
		}
	}

	private RecoveryReport RecordTrial(string status)
    {
        _lastRecoveryAt = DateTimeOffset.UtcNow;
        return _lastRecovery = TargetedRecovery.Report(status,string.Empty);
    }

    internal Task WaitForHealthRefreshAsync(TimeSpan interval, CancellationToken cancellationToken)
	{
		return _healthRefresh.WaitAsync(interval, cancellationToken);
	}

	internal Task<bool> WaitForEnvironmentRefreshAsync(TimeSpan interval, CancellationToken cancellationToken)
	{
		return _environmentRefresh.WaitAsync(interval, cancellationToken);
	}

	internal void NotifyNetworkChanged()
	{
		long num = Interlocked.Increment(ref _topologyGeneration);
		ProbeCancellation probeCancellation = Volatile.Read(in _activeProbe);
		if (probeCancellation != null && probeCancellation.Generation < num)
		{
			probeCancellation.Supersede();
		}
		_environmentRefresh.Request();
	}

	public async Task<AgentSnapshot> SetGameFilterAsync(bool enabled, CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken);
		try
		{
			if (GameFilterEnabled == enabled)
			{
				return CreateSnapshot(CurrentState);
			}
			bool restart = _desiredRunning && !_directMode && tunnelDetector.Context()==AccessContext.Home;
            if (restart)
            {
				await StopInternalAsync(cancellationToken);
			}
			_gameFilterSettings.Save(enabled);
			_gameFilterEnabled = enabled;
			LoggerExtensions.LogInformation((ILogger)(object)logger, "Game filter changed: enabled={Enabled}", new object[1] { enabled });
			if (!restart)
			{
				return CreateSnapshot(CurrentState);
			}
			ResetStartupCycle();
			_lastProbes = Array.Empty<ProbeResult>();
			driverBackoff.Reset();
			return await StartBestInternalAsync(cancellationToken);
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task<AgentSnapshot> StartBestAsync(CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken);
		try
		{
			_desiredRunning = true;
			driverBackoff.Reset();
			if (IsRunning)
			{
				LoggerExtensions.LogInformation((ILogger)(object)logger, "FOG Engine is already running; preserving the active session", Array.Empty<object>());
				return await RefreshHealthInternalAsync(cancellationToken);
			}
            ResetStartupCycle();
            return await StartBestInternalAsync(cancellationToken);
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task<AgentSnapshot> StopAsync(CancellationToken cancellationToken)
	{
        Interlocked.Exchange(ref _gatewayTrial,null);
        Volatile.Read(ref _automaticProbe)?.Supersede();
		await _gate.WaitAsync(cancellationToken);
		try
		{
			_desiredRunning = false;
			_directMode = false;
			_compatibility = null;
			_activeTunnel = null;
			ResetStartupCycle();
			driverBackoff.Reset();
			await StopInternalAsync(cancellationToken);
			_adaptive.Flush();
			return CreateSnapshot("stopped");
		}
		finally
		{
			_gate.Release();
		}
	}

	public async Task<AgentSnapshot> GetSnapshotAsync(CancellationToken cancellationToken)
	{
		if (!(await _gate.WaitAsync(0, cancellationToken)))
		{
			var generation=Interlocked.Read(ref _topologyGeneration);
            var published=Volatile.Read(ref _latestSnapshot);
            var cached=published.Data;
            return generation==published.Generation &&
                generation==Interlocked.Read(ref _topologyGeneration) ? cached :
                cached with {State=_desiredRunning?"recovering":"stopped",ConnectionHealthy=false,
                    Probes=Array.Empty<ProbeResult>(), Connectivity=null, LastRecovery=null, LastRecoveryAt=null};
		}
		try
		{
			return CreateSnapshot(CurrentState);
		}
		finally
		{
			_gate.Release();
		}
	}

    public async Task<AgentSnapshot> RefreshHealthAsync(CancellationToken cancellationToken)
    {
        var requested = DateTimeOffset.UtcNow;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_desiredRunning) return CreateSnapshot("stopped");
            var topology = CaptureProbeTopology();
            if (_connectivity.Current is {} latest && latest.MeasuredAt>=requested &&
                latest.Fresh(DateTimeOffset.UtcNow) && Equals(topology,_lastProbeTopology))
                return CreateSnapshot(CurrentState);
            _connectivity.ResetDelay();
            if (topology.Context is not (AccessContext.Home or AccessContext.Tunnel))
                return await ProtectedSnapshotAsync(topology,cancellationToken);
            if (!IsRunning && topology.Context==AccessContext.Home) return CreateSnapshot(CurrentState);
            if (!await TryRefreshProbesAsync(topology, HealthCheckKind.Manual, cancellationToken))
                return CreateSnapshot(CurrentState);
            // Wake the worker to recompute its wait from this result, not send a duplicate batch.
            _manualUntil=Environment.TickCount64+2500;
            _healthRefresh.Request();
            return CreateSnapshot(CurrentState);
        }
        finally { _gate.Release(); }
    }

    public async Task<AgentSnapshot> ReconcileCompatibilityAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var topology = CaptureProbeTopology();
            bool changed = _observedTopology != null && !Equals(_observedTopology,topology);
            if (changed && _observedTopology?.Generation==topology.Generation)
            {
                // A policy or route changed without an adapter notification.
                NotifyNetworkChanged();
                topology=CaptureProbeTopology();
            }
            _observedTopology = topology;
            UpdateCompatibility();
            if (!_desiredRunning) return CreateSnapshot("stopped");
            if (changed && !Equals(topology,_lastProbeTopology))
            {
                DiscardStaleProbes(false);
                _healthRefresh.Request();
            }
            // Compatibility polling must not start another series during an outage backoff.
            if (topology.Context != AccessContext.Home)
            {
                if (!Equals(_lastProbeTopology,topology) && !changed) _healthRefresh.Request();
                return CreateSnapshot(CurrentState);
            }
            _directMode = false;
            if (IsRunning)
            {

                return CreateSnapshot(CurrentState);
            }
            if (driverBackoff.TryGetActivePause(DateTimeOffset.UtcNow, out _))
                return CreateSnapshot("recovering");
            ResetStartupCycle();
            return await StartBestInternalAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task<AgentSnapshot> RecoverIfNeededAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_desiredRunning) return CreateSnapshot("stopped");
            if (_manualUntil>Environment.TickCount64 && _lastProbeTopology is {} current &&
                (IsRunning || current.Context!=AccessContext.Home) && IsCurrentTopology(current,true))
                return CreateSnapshot(CurrentState);
            if (IsRunning || CaptureProbeTopology().Context != AccessContext.Home)
                return await RefreshHealthInternalAsync(cancellationToken);
            if (driverBackoff.TryGetActivePause(DateTimeOffset.UtcNow, out _))
                return CreateSnapshot("recovering");
            ResetStartupCycle();
            return await StartBestInternalAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    private async Task<AgentSnapshot> ProtectedSnapshotAsync(ProbeTopology topology, CancellationToken token)
    {
        CompleteStartupQualification();
        _directMode = topology.Context == AccessContext.Tunnel && !IsRunning;
        UpdateCompatibility();
        // Keep a live Engine attached. Do not start one to compensate for a failing VPN.
        if (topology.Context == AccessContext.Tunnel)
        {
            if (!await TryRefreshProbesAsync(topology, HealthCheckKind.Direct, token))
                return CreateSnapshot(CurrentState);
        }
        else
        {
            if (!Equals(_lastProbeTopology,topology)) ResetMeasurements();
            _lastProbeTopology = topology;
            _lastProbes = Array.Empty<ProbeResult>();
            _connectivity.Observe(_lastProbes,topology.Context,DateTimeOffset.UtcNow);
        }
        return CreateSnapshot(CurrentState);
    }

    private async Task<AgentSnapshot> RefreshHealthInternalAsync(CancellationToken cancellationToken)
    {
        var topology = CaptureProbeTopology();
        if (topology.Context != AccessContext.Home)
            return await ProtectedSnapshotAsync(topology,cancellationToken);
        _directMode = false;
        if (!IsRunning) return CreateSnapshot(_desiredRunning ? "recovering" : "stopped");
        if (!await TryRefreshProbesAsync(topology, EngineHealthCheckKind, cancellationToken))
            return CreateSnapshot(CurrentState);
        LogProbeResults(_lastProbes, "Health");
        cancellationToken.ThrowIfCancellationRequested();
        if (RejectStaleProbeCache()) return CreateSnapshot(CurrentState);
        if (!IsRunning)
        {
            ResetMeasurements();
            return CreateSnapshot(_desiredRunning ? "recovering" : "stopped");
        }
        var decision = _connectivity.Current;
        if (decision?.Status == "healthy")
        {
            driverBackoff.Reset();
            if (_activeProfile != null && _stability.Current?.Guarded != true && _lastProbes.All(p => p.Ok && p.Attempts <= 1) &&
                IsCurrentTopology(topology,true)) RememberSuccessfulProfile(_activeProfile.Id);
            CompleteStartupQualification();
            _profileSearch.Reset();
            UpdateCompatibility();
            return CreateSnapshot("ready");
        }
        // Confirm only a transport failure. A control HTTP error, partial success or an
        // inconclusive second series must never tear down a live, possibly busy process.
        if (_startupQualificationPending && _startupQualificationFailures == 0 &&
            _lastProbes.Any(ConnectivityTracker.IsPathFailure) &&
            !ProfileSearch.PreserveConnectedClient(_lastProbes))
        {
            _startupQualificationFailures++;
            return CreateSnapshot("recovering");
        }
        CompleteStartupQualification();
        return CreateSnapshot("degraded");
    }

	private void MarkStartupQualificationPending(EngineProfile profile)
	{
		_activeProfile = profile;
		_startupQualificationPending = true;
		_startupQualificationFailures = 0;
        ResetMeasurements();
        _healthRefresh.Request();
	}

	private void CompleteStartupQualification()
	{
		_startupQualificationPending = false;
		_startupQualificationFailures = 0;
	}

	private void ResetStartupCycle()
	{
		CompleteStartupQualification();
        _profileSearch.Reset();
        ResetMeasurements();
	}

	private async Task<AgentSnapshot> StartBestInternalAsync(CancellationToken cancellationToken)
	{
		UpdateCompatibility();
		if (!_desiredRunning)
		{
			return CreateSnapshot("stopped");
		}
		if (driverBackoff.TryGetActivePause(DateTimeOffset.UtcNow, out var pauseUntil))
		{
			return CreateSnapshot("recovering");
		}
		var launch = CaptureProbeTopology();
        if (launch.Context != AccessContext.Home)
            return await ProtectedSnapshotAsync(launch,cancellationToken);
        _directMode = false;
        await integrityVerifier.VerifyAsync(cancellationToken);
		EngineProfile engineProfile = TryAdoptSessionEngine();
		if ((object)engineProfile != null)
		{
			profileRotation.Prefer(engineProfile.Id);
			MarkStartupQualificationPending(engineProfile);
			UpdateCompatibility();
			return CreateSnapshot("recovering");
		}
		if (!IsCurrentTopology(launch,true))
        {
            DiscardStaleProbes();
            return CreateSnapshot(CurrentState);
        }
        await StopStaleEnginesAsync(cancellationToken);
		await winDivertService.StopOwnedAsync(cancellationToken);
		LoadPreferredProfile();
        var order=profileRotation.Order(catalog.All);
        if(_localMode && LocalMode.Enabled && IsCurrentTopology(launch,true))
        {
            order=_services.Next(GetPreferredContext(),order,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if(order[0].Id!=profileRotation.Order(catalog.All)[0].Id)
                logger.LogInformation("Trying an alternative trusted profile after an isolated service outage: {Profile}",order[0].Id);
        }
		int attempts = 0;
        foreach (EngineProfile profile in order)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (!_desiredRunning)
			{
				return CreateSnapshot("stopped");
			}
			if (attempts > 0 && !TransportPolicy.ShouldRotatePendingProfile(IsRunning, 0,
                attempts, order.Count, _lastProbes)) break;
            attempts++;
			LoggerExtensions.LogInformation((ILogger)(object)logger, "Trying profile {ProfileId} with priority {Priority}", new object[2] { profile.Id, profile.Priority });
			await StopInternalAsync(cancellationToken);
			if (!IsCurrentTopology(launch,true))
            {
                DiscardStaleProbes();
                return CreateSnapshot(CurrentState);
            }
            await StartProfileAsync(profile, cancellationToken);
            await Task.Delay(TransportPolicy.EngineLaunchSettleDelay, cancellationToken);
            if (!IsCurrentTopology(launch,true))
            {
                DiscardStaleProbes();
                return CreateSnapshot(CurrentState);
            }
			if (!IsRunning)
			{
				ForgetPreferredProfile(profile.Id);
				profileRotation.MovePast(profile.Id, catalog.All);
				if (driverBackoff.TryGetActivePause(DateTimeOffset.UtcNow, out pauseUntil))
				{
					UpdateCompatibility();
					return CreateSnapshot("recovering");
				}
				continue;
			}
			_activeProfile = profile;
			profileRotation.Prefer(profile.Id);
			MarkStartupQualificationPending(profile);
			UpdateCompatibility();
			LoggerExtensions.LogInformation((ILogger)(object)logger, "Profile {ProfileId} is active; readiness qualification will continue in the background", new object[1] { profile.Id });
			return CreateSnapshot("recovering");
		}
		if (IsRunning)
		{
			LoggerExtensions.LogWarning((ILogger)(object)logger, "All profiles are degraded; keeping the last live Engine active for manual verification", Array.Empty<object>());
			UpdateCompatibility();
			return CreateSnapshot("degraded");
		}
		await StopInternalAsync(cancellationToken);
		UpdateCompatibility();
		return CreateSnapshot("degraded");
	}

	private void UpdateCompatibility()
	{
		RefreshNetworkSnapshot(Interlocked.Read(in _topologyGeneration));
		UpdateCompatibility(tunnelDetector.FindActiveTunnel());
	}

	private void UpdateCompatibility(NetworkAdapterInfo? tunnel)
	{
		_activeTunnel = tunnel==null ? null : "vpn";
		CompatibilityBlock compatibilityBlock = compatibilityGuard.Check();
		if (compatibilityBlock.IsActive)
		{
			_compatibility = new CompatibilityInfo(Paused: false, compatibilityBlock.Reason, compatibilityBlock.Signal, null);
		}
		else if ((object)tunnel != null)
		{
			_compatibility = new CompatibilityInfo(Paused: false, "externalTunnel", "vpn", null);
		}
		else
		{
			_compatibility = (driverBackoff.TryGetActivePause(DateTimeOffset.UtcNow, out var pauseUntil) ? new CompatibilityInfo(Paused: false, "driverRecovery", null, pauseUntil) : null);
		}
	}

	private void LogProbeResults(IReadOnlyCollection<ProbeResult> probes, string source)
	{
		DateTimeOffset utcNow = DateTimeOffset.UtcNow;
		string text = ((probes.Count == 0) ? "none" : string.Join('|', probes.Select((ProbeResult probe) => $"{probe.Name}:{probe.Ok}:{ConnectivityTracker.Stage(probe.FailureStage)}")));
		if (string.Equals(text, _lastProbeLogSignature, StringComparison.Ordinal) && utcNow - _lastProbeLogAt < TimeSpan.FromMinutes(2L))
		{
			return;
		}
		_lastProbeLogSignature = text;
		_lastProbeLogAt = utcNow;
		if (probes.Count == 0)
		{
			LoggerExtensions.LogInformation((ILogger)(object)logger, "{Source}: no probe results available", new object[1] { source });
			return;
		}
		LoggerExtensions.LogInformation((ILogger)(object)logger, "{Source}: probe results: {ProbeDetails}", new object[2]
		{
			source,
			string.Join(", ", probes.Select((ProbeResult probe) => $"{probe.Name}={(probe.Ok ? "ok" : "fail")}({probe.LatencyMs}ms; {ConnectivityTracker.Stage(probe.FailureStage)})"))
		});
	}

	private async Task StartProfileAsync(EngineProfile profile, CancellationToken cancellationToken)
	{
		profile = GameFilterPolicy.Apply(profile, GameFilterEnabled);
		string text = options.Value.ResolveFromBase(options.Value.RuntimeDirectory);
		string executable = Path.GetFullPath(Path.Combine(text, profile.Executable));
		string relativePath = Path.GetRelativePath(text, executable);
		if (relativePath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativePath) || !File.Exists(executable))
		{
			throw new InvalidDataException("Engine executable is outside the trusted runtime directory.");
		}
		ProcessStartInfo startInfo = new ProcessStartInfo
		{
			FileName = executable,
			WorkingDirectory = text,
			UseShellExecute = false,
			CreateNoWindow = true
		};
		bool experimental = ExperimentalEngineControl.ConfigureLaunch(startInfo, _localMode && LocalMode.Enabled && tunnelDetector.FindActiveTunnel()==null);
		foreach (string argument in profile.Arguments)
		{
			startInfo.ArgumentList.Add(ExpandRuntimePath(argument, text));
		}
		LoggerExtensions.LogInformation((ILogger)(object)logger, "Starting FOG Engine profile {ProfileId} with {ArgumentCount} arguments; executable={Executable}", new object[3]
		{
			profile.Id,
			profile.Arguments.Count,
			executable
		});
		GameFilterAssetLease assets = (GameFilterEnabled ? GameFilterAssetLease.Acquire(text) : null);
		Process process;
		try
		{
			if (assets != null)
			{
				await integrityVerifier.VerifyAsync(cancellationToken);
			}
			process = Process.Start(startInfo) ?? throw new InvalidOperationException("Engine process could not be created.");
		}
		catch
		{
			assets?.Dispose();
			throw;
		}
		healthChecker.BeginProfileObservation();
		EngineInstance engineInstance = new EngineInstance(process, profile.Id, new DateTimeOffset(process.StartTime.ToUniversalTime()))
		{
			GameAssets = assets
		};
		if (experimental)
		{
			engineInstance.TargetedControl = new ExperimentalEngineControl(process, () => Interlocked.Read(in _topologyGeneration), 1, (string line) =>
			{
				LoggerExtensions.LogDebug((ILogger)(object)logger, "Experimental Engine: {Line}", new object[1] { line });
			});
		}
		AttachEngine(engineInstance, profile);
		sessionLeaseStore.Save(process, profile.Id, executable, GameFilterEnabled);
		LoggerExtensions.LogInformation((ILogger)(object)logger, "FOG Engine started; pid={ProcessId}; profile={ProfileId}", new object[2] { process.Id, profile.Id });
	}

	private EngineProfile? TryAdoptSessionEngine()
	{
		if (ExperimentalEngineControl.OptedIn || _localMode)
		{
			return null;
		}
		EngineSessionLease lease = sessionLeaseStore.TryLoad();
		if ((object)lease == null)
		{
			return null;
		}
		EngineProfile engineProfile = catalog.All.FirstOrDefault((EngineProfile candidate) => candidate.Id.Equals(lease.ProfileId, StringComparison.OrdinalIgnoreCase));
		string path = options.Value.ResolveFromBase(options.Value.RuntimeDirectory);
		string text = (((object)engineProfile == null) ? null : Path.GetFullPath(Path.Combine(path, engineProfile.Executable)));
		if ((object)engineProfile == null || lease.GameFilterEnabled != GameFilterEnabled || GameFilterEnabled || text == null || !text.Equals(Path.GetFullPath(lease.ExecutablePath), StringComparison.OrdinalIgnoreCase))
		{
			sessionLeaseStore.Clear(lease.ProcessId);
			return null;
		}
		try
		{
			Process processById = Process.GetProcessById(lease.ProcessId);
			long ticks = processById.StartTime.ToUniversalTime().Ticks;
			if (processById.HasExited || Math.Abs(ticks - lease.ProcessStartUtcTicks) > TimeSpan.FromSeconds(2L).Ticks || !HasExecutablePath(processById, text))
			{
				processById.Dispose();
				sessionLeaseStore.Clear(lease.ProcessId);
				profileRotation.MovePast(engineProfile.Id, catalog.All);
				return null;
			}
			EngineInstance engineInstance = new EngineInstance(processById, engineProfile.Id, new DateTimeOffset(new DateTime(ticks, DateTimeKind.Utc)));
			AttachEngine(engineInstance, engineProfile);
			LoggerExtensions.LogInformation((ILogger)(object)logger, "Adopted running FOG Engine after Agent recovery; pid={ProcessId}; profile={ProfileId}; uptime={UptimeMs}ms", new object[3]
			{
				processById.Id,
				engineProfile.Id,
				(long)(DateTimeOffset.UtcNow - engineInstance.StartedAt).TotalMilliseconds
			});
			return engineProfile;
		}
		catch (Exception ex) when ((ex is ArgumentException || ex is InvalidOperationException || ex is Win32Exception || ex is NotSupportedException) ? true : false)
		{
			sessionLeaseStore.Clear(lease.ProcessId);
			profileRotation.MovePast(engineProfile.Id, catalog.All);
			LoggerExtensions.LogWarning((ILogger)(object)logger, ex, "Previous Engine session could not be adopted; a reserve profile will be used", Array.Empty<object>());
			return null;
		}
	}

	private void AttachEngine(EngineInstance instance, EngineProfile profile)
	{
		Process process = instance.Process;
        var identity = (process.Id,instance.StartedAt.UtcTicks);
        _engineChanged = _priorEngine.HasValue ? _priorEngine.Value != identity : null;
        _priorEngine = identity;
		_engine = instance;
        _unconfirmed = null;
		_activeProfile = profile;
		process.EnableRaisingEvents = true;
		process.Exited += (object? _, EventArgs _) =>
		{
			_environmentRefresh.Request();
			instance.GameAssets?.Dispose();
			sessionLeaseStore.Clear(process.Id);
			int? num = TryGetExitCode(process);
			TimeSpan timeSpan = DateTimeOffset.UtcNow - instance.StartedAt;
			if (instance.StopRequested)
			{
				LoggerExtensions.LogDebug((ILogger)(object)logger, "FOG Engine stopped; pid={ProcessId}; profile={ProfileId}; exit={ExitCode} ({ExitCodeHex}); uptime={UptimeMs}ms", new object[5]
				{
					process.Id,
					instance.ProfileId,
					num,
					FormatExitCode(num),
					(long)timeSpan.TotalMilliseconds
				});
			}
			else if (num == 232)
			{
				LoggerExtensions.LogWarning((ILogger)(object)logger, "FOG Engine exited with WinDivert failure; pid={ProcessId}; profile={ProfileId}; exit={ExitCode} ({ExitCodeHex}); uptime={UptimeMs}ms", new object[5]
				{
					process.Id,
					instance.ProfileId,
					num,
					FormatExitCode(num),
					(long)timeSpan.TotalMilliseconds
				});
				RecordDriverConflict(instance, "WinDivert exit code 232");
			}
			else
			{
				ForgetPreferredProfile(instance.ProfileId);
				LoggerExtensions.LogWarning((ILogger)(object)logger, "FOG Engine exited unexpectedly; pid={ProcessId}; profile={ProfileId}; exit={ExitCode} ({ExitCodeHex}); uptime={UptimeMs}ms", new object[5]
				{
					process.Id,
					instance.ProfileId,
					num,
					FormatExitCode(num),
					(long)timeSpan.TotalMilliseconds
				});
				profileRotation.MovePast(instance.ProfileId, catalog.All);
			}
		};
	}

	private void RecordDriverConflict(EngineInstance instance, string source)
	{
		if (!instance.StopRequested && Interlocked.Exchange(ref instance.DriverConflictRecorded, 1) == 0)
		{
			DateTimeOffset dateTimeOffset = driverBackoff.RecordFailure(DateTimeOffset.UtcNow);
			ForgetPreferredProfile(instance.ProfileId);
			profileRotation.MovePast(instance.ProfileId, catalog.All);
			LoggerExtensions.LogWarning((ILogger)(object)logger, "{Source}; automatic retry scheduled for {RetryAt}", new object[2] { source, dateTimeOffset });
		}
	}

	private async Task StopInternalAsync(CancellationToken cancellationToken)
	{
        ResetMeasurements();
		EngineInstance instance = _engine;
		if (instance != null)
		{
			instance.StopRequested = true;
			sessionLeaseStore.Clear(instance.Process.Id);
		}
		if (instance == null)
		{
			_activeProfile = null;
			return;
		}
		try
		{
			if (!instance.Process.HasExited)
			{
				instance.Process.Kill(entireProcessTree: true);
				await instance.Process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5L));
			}
		}
		catch (InvalidOperationException)
		{
		}
		finally
		{
			if (!instance.Process.HasExited)
			{
				LoggerExtensions.LogWarning((ILogger)(object)logger, "Engine termination was not confirmed; retaining process ownership and asset locks", Array.Empty<object>());
				throw new IOException("Engine termination was not confirmed.");
			}
			if (instance.TargetedControl != null)
			{
				await instance.TargetedControl.DisposeAsync();
			}
			_engine = null;
			_activeProfile = null;
			instance.GameAssets?.Dispose();
			instance.Process.Dispose();
			await winDivertService.StopOwnedAsync(CancellationToken.None);
		}
	}

	private async Task StopStaleEnginesAsync(CancellationToken cancellationToken)
	{
		string path = options.Value.ResolveFromBase(options.Value.RuntimeDirectory);
		string expectedPath = Path.GetFullPath(Path.Combine(path, "FOG.Engine.exe"));
		Process[] processesByName = Process.GetProcessesByName("FOG.Engine");
		foreach (Process process in processesByName)
		{
			using (process)
			{
				if ((_engine == null || process.Id != _engine.Process.Id) && HasExecutablePath(process, expectedPath))
				{
					try
					{
						LoggerExtensions.LogWarning((ILogger)(object)logger, "Stopping stale FOG Engine process {ProcessId}", new object[1] { process.Id });
						process.Kill(entireProcessTree: true);
						await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(5L), cancellationToken);
					}
					catch (InvalidOperationException)
					{
					}
				}
			}
		}
	}

	private static bool HasExecutablePath(Process process, string expectedPath)
	{
		try
		{
			string text = process.MainModule?.FileName;
			return text != null && Path.GetFullPath(text).Equals(expectedPath, StringComparison.OrdinalIgnoreCase);
		}
		catch (Exception ex) when ((ex is InvalidOperationException || ex is Win32Exception || ex is NotSupportedException) ? true : false)
		{
			return false;
		}
	}

	private void LoadPreferredProfile()
	{
		string preferredContext = GetPreferredContext();
		if (_preferredProfileLoaded && _preferredContext == preferredContext)
		{
			return;
		}
		_preferredProfileLoaded = true;
		_preferredContext = preferredContext;
		_rememberedProfileId = null;
		PreferredProfileState state = preferredProfileStore.TryLoad(preferredContext);
		EngineProfile engineProfile = (((object)state == null) ? null : catalog.All.FirstOrDefault((EngineProfile candidate) => candidate.Id.Equals(state.ProfileId, StringComparison.OrdinalIgnoreCase)));
		if ((object)engineProfile == null)
		{
			if ((object)state != null)
			{
				preferredProfileStore.Clear(preferredContext);
			}
		}
		else
		{
			_rememberedProfileId = engineProfile.Id;
			profileRotation.Prefer(engineProfile.Id);
			LoggerExtensions.LogInformation((ILogger)(object)logger, "Using remembered profile {ProfileId}; last verified at {VerifiedAt}", new object[2] { engineProfile.Id, state.VerifiedAt });
		}
	}

	private void RememberSuccessfulProfile(string profileId)
	{
		if ((_engine?.TargetedControl == null || _localMode && !ExperimentalEngineControl.OptedIn) && !RejectStaleProbeCache() && TransportPolicy.CanRememberEngineProfile(tunnelDetector.FindActiveTunnel()))
		{
			string preferredContext = GetPreferredContext(_lastProbeTopology?.NetworkIdentity);
			if (!(_preferredContext == preferredContext) || !string.Equals(_rememberedProfileId, profileId, StringComparison.OrdinalIgnoreCase))
			{
				preferredProfileStore.Save(profileId, preferredContext);
				_preferredContext = preferredContext;
				_rememberedProfileId = profileId;
				_preferredProfileLoaded = true;
				LoggerExtensions.LogInformation((ILogger)(object)logger, "Remembered working profile {ProfileId} for the next launch", new object[1] { profileId });
			}
		}
	}

	private void ForgetPreferredProfile(string profileId)
	{
		if (string.Equals(_rememberedProfileId, profileId, StringComparison.OrdinalIgnoreCase))
		{
			preferredProfileStore.Clear(_preferredContext);
			_rememberedProfileId = null;
			LoggerExtensions.LogInformation((ILogger)(object)logger, "Remembered profile {ProfileId} is no longer ready; reserve selection is enabled", new object[1] { profileId });
		}
	}

    // The verified catalog is read once per Agent process. Preserve the .47 cache key byte for byte.
    private readonly Lazy<string> _catalogHash = new(() =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(catalog.All))));

	private string GetPreferredContext(string? networkIdentity = null)
	{
        string text = _catalogHash.Value;
		return (networkIdentity ?? tunnelDetector.GetNetworkIdentity()) + ":" + text + ":game=" + GameFilterEnabled + ":" + GameCatalog.Fingerprint;
	}

	private ProbeTopology CaptureProbeTopology()
	{
		long generation = Interlocked.Read(in _topologyGeneration);
		RefreshNetworkSnapshot(generation);
		return new ProbeTopology(generation, tunnelDetector.GetNetworkIdentity(), tunnelDetector.Context());
	}

	private void RefreshNetworkSnapshot(long generation)
	{
		if (_adapterSnapshotGeneration != generation)
		{
			tunnelDetector.Invalidate();
			_adapterSnapshotGeneration = generation;
		}
	}

	private bool IsCurrentTopology(ProbeTopology topology, bool verifyContext = false)
	{
		if (topology.Generation == Interlocked.Read(in _topologyGeneration) && topology.NetworkIdentity == tunnelDetector.GetNetworkIdentity() &&
            (!verifyContext || topology.Context == tunnelDetector.Context()))
		{
			return topology.Generation == Interlocked.Read(in _topologyGeneration);
		}
		return false;
	}

    internal TimeSpan ProbeDeadline { get; init; } = TimeSpan.FromSeconds(15);
    private Task? _retiringProbe;

	private async Task<bool> TryRefreshProbesAsync(ProbeTopology topology, HealthCheckKind kind, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
        if (_retiringProbe is { IsCompleted:false } retiring)
        {
            // Cleanup owns any exception. Bound the join even if a transport ignores cancellation.
            await Task.WhenAny(retiring,Task.Delay(300,cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            if (!retiring.IsCompleted) return false;
        }
        _retiringProbe = null;
		ProbeCancellation cancellation = new ProbeCancellation(topology.Generation, cancellationToken, (ILogger)(object)logger);
		Task<IReadOnlyList<ProbeResult>> pending = null;
		Volatile.Write(ref _activeProbe, cancellation);
		try
		{
			if (!IsCurrentTopology(topology,true))
			{
				DiscardStaleProbes();
				return false;
			}
			if (_lastProbeTopology!=null && !Equals(_lastProbeTopology,topology))
            {
                ResetMeasurements();
                _profileSearch.Reset();
                healthChecker.BeginProfileObservation();
            }
            var before=DateTimeOffset.UtcNow;
            pending = kind == HealthCheckKind.Confirmation && Equals(topology, _lastProbeTopology) &&
                _connectivity.Current is {} prior && prior.MeasuredAt <= before &&
                before - prior.MeasuredAt <= TimeSpan.FromSeconds(15)
                ? healthChecker.CheckStartupAsync(cancellation.Token, confirm: true, previous: _lastProbes)
                : _checkHealth(kind, cancellation.Token);
            Task task;
            try
            {
                task=await Task.WhenAny(pending,cancellation.Superseded.Task)
                    .WaitAsync(ProbeDeadline,cancellationToken);
            }
            catch (TimeoutException)
            {
                cancellation.Supersede();
                _retiringProbe=pending;
                _connectivity.Reset();
                _lastProbes=Array.Empty<ProbeResult>();
                _batchStability=null;
                _stability.Reset();
                _services.Reset();
                Interlocked.Exchange(ref _gatewayTrial,null);
                logger.LogWarning("Health check deadline reached; preserving active process");
                return false;
            }
			cancellationToken.ThrowIfCancellationRequested();
			if (task != pending)
			{
				DiscardStaleProbes();
				return false;
			}
			IReadOnlyList<ProbeResult> lastProbes = await pending;
            cancellationToken.ThrowIfCancellationRequested();
            if (Worker.ClockGap(before,DateTimeOffset.UtcNow,TimeSpan.FromSeconds(15)))
            {
                NotifyNetworkChanged();
                DiscardStaleProbes();
                return false;
            }
            if (!IsCurrentTopology(topology,true))
			{
				DiscardStaleProbes();
				return false;
			}
			if (!Equals(_lastProbeTopology, topology)) ResetMeasurements();
            _lastProbeTopology = topology;
            _lastProbes = kind == HealthCheckKind.Direct ? lastProbes : _profileSearch.IncludeVoiceRequirement(lastProbes);
            _connectivity.Observe(_lastProbes,topology.Context,DateTimeOffset.UtcNow);
            _batchStability = null;
            if (topology.Context != AccessContext.Home || kind==HealthCheckKind.Manual) return true;
            if (kind != HealthCheckKind.Confirmation)
                _batchStability = _stability.Observe(tunnelDetector.ReadCounters(),lastProbes,Environment.TickCount64);
            if (_stability.Current?.Guarded == true)
            {
                _services.Reset();
                if (_localMode && LocalMode.Enabled && _activeProfile!=null && IsCurrentTopology(topology,true))
                    _services.Clear(GetPreferredContext(topology.NetworkIdentity),_activeProfile.Id);
                _adaptive.Reset();
                Interlocked.Exchange(ref _gatewayTrial,null);
                return true;
            }
            if(_localMode && LocalMode.Enabled && kind==HealthCheckKind.Regular && IsRunning &&
                _activeProfile!=null && IsCurrentTopology(topology,true))
            {
                var isolated=_services.Observe(GetPreferredContext(topology.NetworkIdentity),_activeProfile.Id,
                    _engine.Process.Id,lastProbes,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),_batchStability);
                if (_connectivity.Current?.Status=="healthy") _failedTrials=0;
                if(isolated!=null)
                {
                    logger.LogInformation("Persistent isolated failure: {Service}; active connections retained",isolated);
                    if (_engine.TargetedControl is {} control)
                    {
                        try
                        {
                            if (await control.RevokeOwnedAsync(cancellation.Token))
                            {
                                RecordTrial("revoked");
                                _nextGatewayTrial=Environment.TickCount64+300000;
                            }
                        }
                        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
                        {
                            _unconfirmed = _engine;
                            RecordTrial("rollback-unconfirmed");
                            _nextGatewayTrial=Environment.TickCount64+300000;
                        }
                    }
                    if(isolated=="gateway" && _engine.TargetedControl?.SupportsNewFlowRules==true &&
                        Environment.TickCount64>=_nextGatewayTrial && lastProbes.Any(p=>p.Name=="discord-client" && !p.Ok))
                    {
                        _trialPid=_engine.Process.Id;
                        _nextGatewayTrial=Environment.TickCount64+300000;
                        Interlocked.Exchange(ref _gatewayTrial,topology);
                    }
                }
            }
            else _services.Reset();
			_adaptive.Observe(topology.NetworkIdentity, lastProbes, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			_history.Observe(lastProbes, Environment.TickCount64 / 1000,
				entry => logger.LogInformation("{HealthTransition}", entry));
			return true;
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			cancellationToken.ThrowIfCancellationRequested();
			throw;
		}
		catch (OperationCanceledException) when (cancellation.Superseded.Task.IsCompleted)
		{
			DiscardStaleProbes();
			return false;
		}
		finally
		{
			Interlocked.CompareExchange(ref _activeProbe, null, cancellation);
			cancellation.Complete(pending);
		}
	}

	private bool RejectStaleProbeCache()
	{
		if (_lastProbeTopology == null || IsCurrentTopology(_lastProbeTopology))
		{
			return false;
		}
		DiscardStaleProbes();
		return true;
	}

    internal static long TrialDelayMs(int failures) => 300000L << Math.Clamp(failures-1,0,2);

	private void ResetMeasurements()
    {
        _historyEpoch++;
        _stability.Reset();
        _batchStability = null;
        _history.Reset();
        _adaptive.Reset();
        _services.Reset();
        _connectivity.Reset();
        _lastProbes = Array.Empty<ProbeResult>();
        _lastProbeTopology = null;
        if (_unconfirmed==null || !ReferenceEquals(_unconfirmed,_engine))
        {
            _lastRecovery = null;
            _lastRecoveryAt = null;
        }
        Interlocked.Exchange(ref _gatewayTrial,null);
        _nextGatewayTrial = 0;
        _failedTrials = 0;
        _manualUntil = 0;
    }

    private void DiscardStaleProbes(bool notify = true)
    {
        ResetMeasurements();
        _directMode = false;
        _preferredProfileLoaded = false;
        _preferredContext = null;
        _rememberedProfileId = null;
        _profileSearch.Reset();
        CompleteStartupQualification();
        healthChecker.BeginProfileObservation();
        UpdateCompatibility();
        if (notify)
        {
            _environmentRefresh.Request();
            _healthRefresh.Request();
        }
    }

    private AgentSnapshot CreateSnapshot(string state)
	{
		if (RejectStaleProbeCache())
		{
			state = CurrentState;
		}
		string state2 = state;
		bool isRunning = IsRunning;
		bool connectionHealthy = !_startupQualificationPending && (isRunning || _directMode) &&
            _connectivity.Current is { Status: "healthy" } report && report.Fresh(DateTimeOffset.UtcNow);
		string activeProfile = _activeProfile?.Id;
		DateTimeOffset utcNow = DateTimeOffset.UtcNow;
		IReadOnlyList<ProbeResult> lastProbes = _lastProbes.Select(p=>p with
        {
            Detail=p.Ok ? "ok" : ConnectivityTracker.Stage(p.FailureStage)
        }).ToArray();
		CompatibilityInfo? compatibility = _compatibility;
		string transportMode;
		if (_directMode)
		{
			transportMode = "direct";
		}
		else
		{
			transportMode = (IsRunning ? "engine" : "stopped");
		}
		AgentSnapshot agentSnapshot = new AgentSnapshot(state2, isRunning, connectionHealthy, activeProfile, utcNow, lastProbes, compatibility, transportMode, _activeTunnel, GameFilterEnabled)
        {
            Connectivity = _desiredRunning && (isRunning || _lastProbeTopology?.Context != AccessContext.Home)
                ? _connectivity.Current : null,
            EngineChanged = isRunning ? _engineChanged : null,
            NetworkEpoch = _historyEpoch,
            Stability = isRunning && _lastProbeTopology?.Context == AccessContext.Home ? _batchStability : null,
            PublicationSequence = ++_publicationSequence,
            LastRecovery = _lastRecovery,
            LastRecoveryAt = _lastRecoveryAt
        };
		Volatile.Write(ref _latestSnapshot, new Published(_lastProbeTopology?.Generation ?? Interlocked.Read(ref _topologyGeneration),agentSnapshot));
		return agentSnapshot;
	}

	private static int? TryGetExitCode(Process process)
	{
		try
		{
			return process.ExitCode;
		}
		catch (InvalidOperationException)
		{
			return null;
		}
	}

	private static string FormatExitCode(int? exitCode)
	{
		if (exitCode.HasValue)
		{
			int valueOrDefault = exitCode.GetValueOrDefault();
			return $"0x{(uint)valueOrDefault:X8}";
		}
		return "unknown";
	}

	private static string ExpandRuntimePath(string value, string runtimeDirectory)
	{
		return value.Replace("${runtime}", runtimeDirectory, StringComparison.OrdinalIgnoreCase);
	}
}
