using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using FOG.Protocol;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FOG.Agent;

public sealed class Worker(AgentPipeServer pipeServer, EngineSupervisor supervisor, RuntimeIntegrityVerifier integrityVerifier, AgentStateStore stateStore, ILogger<Worker> logger) : BackgroundService
{
	private readonly SemaphoreSlim _stateGate = new SemaphoreSlim(1, 1);

	private string? _lastStateSignature;

	private long _lastStateSavedAt;

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		LoggerExtensions.LogInformation((ILogger)(object)logger, "FOG Prime Agent started", Array.Empty<object>());
		await integrityVerifier.VerifyAsync(stoppingToken);
		using (new NetworkChangeMonitor(supervisor.NotifyNetworkChanged))
		{
			InlineArray3<Task> buffer = default;
			buffer[0] = pipeServer.RunAsync(stoppingToken);
			buffer[1] = RunCompatibilityLoopAsync(stoppingToken);
			buffer[2] = RunHealthLoopAsync(stoppingToken);
			await Task.WhenAll(buffer);
		}
	}

    internal static bool ClockGap(DateTimeOffset start, DateTimeOffset end, TimeSpan wait)
        => end<start || end-start>wait+TimeSpan.FromSeconds(5);

	private async Task RunCompatibilityLoopAsync(CancellationToken cancellationToken)
	{
		TimeSpan nextDelay = TimeSpan.Zero;
		while (!cancellationToken.IsCancellationRequested)
		{
			try
			{
                var before=DateTimeOffset.UtcNow;
                bool signalled=await supervisor.WaitForEnvironmentRefreshAsync(nextDelay, cancellationToken);
                // NetworkAddressChanged is not guaranteed on resume with an unchanged adapter.
                if (!signalled && ClockGap(before,DateTimeOffset.UtcNow,nextDelay))
                    supervisor.NotifyNetworkChanged();
                if (signalled)
				{
					await Task.Delay(TimeSpan.FromMilliseconds(750L), cancellationToken);
				}
				AgentSnapshot agentSnapshot = await supervisor.ReconcileCompatibilityAsync(cancellationToken);
				nextDelay = TransportPolicy.GetCompatibilityInterval(agentSnapshot.State);
				await PublishSnapshotAsync(agentSnapshot, "state changed", cancellationToken);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex2)
			{
				LoggerExtensions.LogError((ILogger)(object)logger, ex2, "Compatibility reconciliation failed", Array.Empty<object>());
				nextDelay = TransportPolicy.DegradedHealthInterval;
			}
		}
	}

	private async Task RunHealthLoopAsync(CancellationToken cancellationToken)
	{
		TimeSpan nextDelay = TransportPolicy.InitialHealthInterval;
		while (!cancellationToken.IsCancellationRequested)
		{
			await supervisor.WaitForHealthRefreshAsync(nextDelay, cancellationToken);
			try
			{
				AgentSnapshot agentSnapshot = await supervisor.RecoverIfNeededAsync(cancellationToken);
				if (await supervisor.RunPendingTrialAsync(cancellationToken))
                    agentSnapshot = await supervisor.GetSnapshotAsync(cancellationToken);
                nextDelay = supervisor.NextHealthInterval(agentSnapshot);
				await PublishSnapshotAsync(agentSnapshot, "health changed", cancellationToken);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex2)
			{
				LoggerExtensions.LogError((ILogger)(object)logger, ex2, "Agent health refresh failed", Array.Empty<object>());
				nextDelay = TransportPolicy.DirectHealthInterval;
			}
		}
	}

    private DateTimeOffset? _savedMeasurement;
    private long _savedEpoch;
	private async Task PublishSnapshotAsync(AgentSnapshot snapshot, string source, CancellationToken cancellationToken)
	{
		string signature = GetStateSignature(snapshot);
		await _stateGate.WaitAsync(cancellationToken);
		try
		{
			bool changed = signature != _lastStateSignature;
            var measured = snapshot.Connectivity?.MeasuredAt;
			if (snapshot.NetworkEpoch != _savedEpoch || measured != _savedMeasurement ||
                TransportPolicy.ShouldPersistSnapshot(changed, Stopwatch.GetElapsedTime(_lastStateSavedAt)))
			{
				await stateStore.SaveAsync(snapshot, cancellationToken);
                _savedMeasurement = measured;
                _savedEpoch = snapshot.NetworkEpoch;
				_lastStateSignature = signature;
				_lastStateSavedAt = Stopwatch.GetTimestamp();
				if (changed)
				{
					LogSnapshot(source, snapshot);
				}
			}
		}
		finally
		{
			_stateGate.Release();
		}
	}

	private static string GetStateSignature(AgentSnapshot snapshot)
	{
		InlineArray11<object> buffer = default;
		buffer[0] = snapshot.State;
		buffer[1] = snapshot.EngineRunning;
		buffer[2] = snapshot.ConnectionHealthy;
		buffer[3] = snapshot.ActiveProfile;
		buffer[4] = snapshot.Compatibility?.Reason;
		buffer[5] = snapshot.Compatibility?.Signal;
		buffer[6] = snapshot.Compatibility?.RetryAt;
		buffer[7] = snapshot.TransportMode;
		buffer[8] = snapshot.ActiveTunnel;
		buffer[9] = snapshot.GameFilterEnabled;
		buffer[10] = string.Join(',', snapshot.Probes.Select((ProbeResult probe) => probe.Name + "=" + probe.Ok));
		return string.Join('|', (ReadOnlySpan<object?>)buffer) + "|" + snapshot.Connectivity?.Reason +
            "|" + snapshot.Connectivity?.Context + "|" + snapshot.LastRecovery?.Status + "|" + snapshot.LastRecoveryAt?.UtcTicks;
	}

	private void LogSnapshot(string source, AgentSnapshot snapshot)
	{
		string text = ((snapshot.Probes.Count == 0) ? "none" : string.Join(", ", snapshot.Probes.Select((ProbeResult probe) => $"{probe.Name}={(probe.Ok ? "ok" : "fail")}({probe.LatencyMs}ms)")));
		LoggerExtensions.LogInformation((ILogger)(object)logger, "Agent {Source}: state={State}; mode={Mode}; engine={EngineRunning}; healthy={Healthy}; profile={Profile}; tunnel={Tunnel}; probes=[{Probes}]", new object[8]
		{
			source,
			snapshot.State,
			snapshot.TransportMode,
			snapshot.EngineRunning,
			snapshot.ConnectionHealthy,
			snapshot.ActiveProfile ?? "none",
			snapshot.ActiveTunnel == null ? "none" : "active",
			text
		});
	}

	public override async Task StopAsync(CancellationToken cancellationToken)
	{
		await supervisor.StopAsync(cancellationToken);
		await base.StopAsync(cancellationToken);
	}
}
