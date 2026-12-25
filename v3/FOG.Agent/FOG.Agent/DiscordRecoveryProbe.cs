using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FOG.Protocol;

namespace FOG.Agent;

internal sealed class DiscordRecoveryProbe(ConnectionHealthChecker? shared=null) : IRecoveryProbe
{
	public async Task<IReadOnlyList<RecoverySample>> MeasureAsync(CancellationToken cancellationToken)
	{
        // Use the supervisor's per-host Retry-After state while keeping fresh transports and
        // the original address order. Never turn application/policy errors into a rule trial.
        using var owned = shared==null ? new ConnectionHealthChecker() : null;
        var checker = shared ?? owned!;
        List<RecoverySample> results = new(6);
        for(int i=0;i<3;i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var gateway = checker.FreshGatewayAsync(TargetedRecovery.Gateway,cancellationToken,ConnectionHealthChecker.ConfirmationTimeout);
            var control = checker.CheckHttpAttemptAsync("https://"+TargetedRecovery.Control,cancellationToken,
                ConnectionHealthChecker.ConfirmationTimeout,fresh:true);
            await Task.WhenAll(gateway,control);
            var sample=await gateway;
            var paired=await control;
            if (!sample.Ok && !ConnectivityTracker.IsPathFailure(new ProbeResult("gateway",false,sample.LatencyMs,"")
                {FailureStage=sample.FailureStage}) || !paired.Ok && !HttpProbePolicy.Retryable(paired.FailureStage))
                return Array.Empty<RecoverySample>();
            results.Add(new(TargetedRecovery.Gateway,sample.Ok,sample.LatencyMs,DateTimeOffset.UtcNow));
            results.Add(new(TargetedRecovery.Control,paired.Ok,paired.LatencyMs,DateTimeOffset.UtcNow));
        }
		return results;
	}
}
