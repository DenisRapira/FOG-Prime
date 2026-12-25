using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FOG.Protocol;

namespace FOG.Agent;

internal sealed class TargetedRecovery(IRecoveryProbe probe, IRecoveryTransport transport, Func<RecoveryContext> captureContext, Func<DateTimeOffset,bool>? clientReady = null)
{
	private sealed class StaleRecoveryException : Exception
	{
	}

	internal const string Gateway = "gateway.discord.gg";

	internal const string Control = "www.youtube.com/generate_204";

	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	internal async Task<RecoveryReport> RunAsync(CancellationToken cancellationToken)
	{
		if (!(await _gate.WaitAsync(0, cancellationToken)))
		{
			return Report("busy", "A check is already running.");
		}
		IReadOnlyList<RecoverySample> before = Array.Empty<RecoverySample>();
		IReadOnlyList<RecoverySample> after = Array.Empty<RecoverySample>();
		RecoveryContext context;
        var started = DateTimeOffset.UtcNow;
        bool InBudget()
        {
            var elapsed = DateTimeOffset.UtcNow - started;
            return elapsed >= TimeSpan.Zero && elapsed <= TimeSpan.FromSeconds(45);
        }
		CancellationTokenSource deadline;
			void CheckCurrent()
			{
				deadline.Token.ThrowIfCancellationRequested();
                if (!InBudget()) throw new OperationCanceledException(deadline.Token);
				if (!Current())
				{
					throw new StaleRecoveryException();
				}
			}
			bool Current()
			{
				try
				{
					return context == captureContext();
				}
				catch (Exception)
				{
					return false;
				}
			}
		try
		{
			context = captureContext();
		}
		catch (Exception)
		{
			_gate.Release();
			return Report("failed", "Current network context could not be captured.");
		}
		bool applied = false;
		bool committed = false;
		IRecoveryLease lease = null;
		string status = "cancelled";
		string evidence = "No change was confirmed.";
		deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		try
		{
			deadline.CancelAfter(TimeSpan.FromSeconds(45L));
			try
			{
				try
				{
					CheckCurrent();
					var beforeStarted = DateTimeOffset.UtcNow;
                    var initial = await probe.MeasureAsync(deadline.Token);
                    var beforeEnded=DateTimeOffset.UtcNow;
                    before=initial.ToArray();
					CheckCurrent();
					if (!CompleteBatch(before,beforeStarted,beforeEnded))
					{
						status = "inconclusive";
						evidence = "Incomplete fresh measurement batch; no rule applied.";
					}
					else if (before.Where((RecoverySample x) => x.Endpoint == "gateway.discord.gg").Any((RecoverySample x) => x.Ok))
					{
						status = "reachable";
						evidence = "Discord Gateway responded; voice audio is not measured. No change applied.";
					}
					else if (!before.Where((RecoverySample x) => x.Endpoint == "www.youtube.com/generate_204").All((RecoverySample x) => x.Ok))
					{
						status = "inconclusive";
						evidence = "Control endpoint also failed. Cause is unknown; no rule applied.";
					}
					else if (!transport.SupportsNewFlowRules || !context.EnginePid.HasValue)
					{
						status = "unsupported";
						evidence = "Gateway failed repeatedly. Live per-flow rule application is unavailable; Engine was not restarted.";
					}
					else
					{
						CheckCurrent();
						lease = await transport.BeginAsync(context, deadline.Token);
						applied = true;
                        var stagedAt = DateTimeOffset.UtcNow;
						CheckCurrent();
						var afterStarted = DateTimeOffset.UtcNow;
                        var observed = await probe.MeasureAsync(deadline.Token);
                        var afterEnded=DateTimeOffset.UtcNow;
                        after=observed.ToArray();
						CheckCurrent();
						if (!CompleteBatch(after,afterStarted,afterEnded) || after.Any((RecoverySample x) => !x.Ok))
						{
							status = "rolled-back";
							evidence = "Fresh endpoint checks did not confirm access; candidate removed.";
						}
						else if (ControlRegressed(before, after))
						{
							status = "rolled-back";
							evidence = "Control response time worsened across the batch; candidate removed.";
						}
                        else if (clientReady?.Invoke(stagedAt)==true)
                        {
                            CheckCurrent();
                            committed=await lease.CommitAsync(context,deadline.Token);
                            CheckCurrent();
                            status=committed?"client-ready":"rolled-back";
                            evidence=committed?"New desktop READY observed during trial; causality not established.":"Native commit rejected.";
                        }
						else
						{
							status = "rolled-back";
							evidence = "Gateway responded, but Engine cannot attest actual rule application to this attempt's probe connection. Candidate removed; recovery not confirmed.";
						}
					}
				}
				catch (StaleRecoveryException)
				{
					committed = false;
					status = "network-changed";
					evidence = "Late or stale result discarded.";
				}
				catch (OperationCanceledException)
				{
					committed = false;
					status = "cancelled";
					evidence = "Check cancelled or deadline exceeded; result not saved.";
				}
				catch (RecoveryControlUncertainException)
				{
					applied = true;
					committed = false;
					status = "rollback-unconfirmed";
					evidence = "Native control acknowledgement lost; channel closed, native expiry pending.";
				}
				catch (Exception)
				{
					committed = false;
					status = "failed";
					evidence = "Check could not complete; no success recorded.";
				}
			}
			finally
			{
				try
				{
					if (lease != null)
					{
						try
						{
							if (!committed)
							{
								using CancellationTokenSource cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3L));
								await lease.RollbackAsync(cleanup.Token);
							}
						}
						finally
						{
							await lease.DisposeAsync();
						}
					}
				}
				catch (Exception)
				{
					committed = false;
					status = "rollback-unconfirmed";
					evidence = "Rule cleanup was not acknowledged; manual inspection required.";
				}
			}
			bool changed = !Current() || status=="network-changed";
            bool cancelled = deadline.IsCancellationRequested || !InBudget();
            if (changed || cancelled && committed)
            {
                if (committed && lease != null)
				{
					try
					{
						using CancellationTokenSource cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3L));
						await lease.RollbackAsync(cleanup.Token);
					}
					catch (Exception)
					{
						status = "rollback-unconfirmed";
						evidence = "Network changed and native cleanup was not acknowledged.";
					}
				}
				before = Array.Empty<RecoverySample>();
				after = Array.Empty<RecoverySample>();
				if (status != "rollback-unconfirmed")
                {
                    status = changed ? "network-changed" : "cancelled";
					evidence = "Context changed; result discarded.";
				}
				committed = false;
			}
			return Report(status, evidence, before, after, applied, committed, context.EnginePid);
		}
		finally
		{
			_gate.Release();
			if (deadline != null)
			{
				((IDisposable)deadline).Dispose();
			}
		}
	}

	private static bool CompleteBatch(IReadOnlyList<RecoverySample> samples,DateTimeOffset measuredSince,DateTimeOffset finished)
	{
		if (samples.Count == 6 && Enumerable.Count(samples, (RecoverySample x) => x.Endpoint == "gateway.discord.gg") == 3 && Enumerable.Count(samples, (RecoverySample x) => x.Endpoint == "www.youtube.com/generate_204") == 3)
		{
			return samples.All(x => x.DurationMs is >=0 and <=45000 && x.MeasuredAt >= measuredSince && x.MeasuredAt<=finished);
		}
		return false;
	}

	private static bool ControlRegressed(IReadOnlyList<RecoverySample> before, IReadOnlyList<RecoverySample> after)
	{
		double value = Metrics(before.Where((RecoverySample x) => x.Endpoint == "www.youtube.com/generate_204")).MedianMs.Value;
		double threshold = Math.Max(value * 1.5, value + 150.0);
		return Enumerable.Count(after, (RecoverySample x) => x.Endpoint == "www.youtube.com/generate_204" && (double)x.DurationMs > threshold) >= 2;
	}

	internal static RecoveryMetrics Metrics(IEnumerable<RecoverySample> source)
	{
		RecoverySample[] array = source.ToArray();
		int[] array2 = (from x in array
			where x.Ok
			select x.DurationMs).Order().ToArray();
		int num = array.Count((RecoverySample x) => !x.Ok);
		double? medianMs = ((array2.Length == 0) ? ((double?)null) : new double?((array2.Length % 2 == 0) ? (((double)array2[array2.Length / 2 - 1] + (double)array2[array2.Length / 2]) / 2.0) : ((double)array2[array2.Length / 2])));
		return new RecoveryMetrics(array.Length, num, (array.Length == 0) ? 0.0 : ((double)num / (double)array.Length), medianMs, (array2.Length == 0) ? ((int?)null) : new int?(array2[0]), (array2.Length == 0) ? ((int?)null) : new int?(array2[^1]), (array.Length == 0) ? ((DateTimeOffset?)null) : new DateTimeOffset?(array.Max((RecoverySample x) => x.MeasuredAt)));
	}

	internal static RecoveryReport Report(string status, string evidence, IReadOnlyList<RecoverySample>? before = null, IReadOnlyList<RecoverySample>? after = null, bool applied = false, bool committed = false, int? pid = null)
	{
		return new RecoveryReport(status, evidence, applied, committed, pid, before ?? Array.Empty<RecoverySample>(), after ?? Array.Empty<RecoverySample>(), Metrics((before ?? Array.Empty<RecoverySample>()).Where((RecoverySample x) => x.Endpoint == "gateway.discord.gg")), Metrics((after ?? Array.Empty<RecoverySample>()).Where((RecoverySample x) => x.Endpoint == "gateway.discord.gg")));
	}
}
