using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using FOG.Protocol;

namespace FOG.Agent;

public static class TransportPolicy
{
	public static readonly TimeSpan EngineLaunchSettleDelay = TimeSpan.FromMilliseconds(300L);

	public static readonly TimeSpan InitialHealthInterval = TimeSpan.FromSeconds(3L);

	public static readonly TimeSpan DirectHealthInterval = TimeSpan.FromSeconds(15L);

	public static readonly TimeSpan EngineHealthInterval = TimeSpan.FromSeconds(60L);

	public static readonly TimeSpan StoppedHealthInterval = TimeSpan.FromMinutes(2L);

	public static readonly TimeSpan DegradedHealthInterval = TimeSpan.FromSeconds(10L);

	internal static bool ShouldPersistSnapshot(bool changed, TimeSpan sinceLastWrite)
	{
		if (!changed)
		{
			return sinceLastWrite >= TimeSpan.FromMinutes(2L);
		}
		return true;
	}

	internal static TimeSpan GetCompatibilityInterval(string state)
	{
		if (!(state == "recovering"))
		{
			if (!(state == "stopped"))
			{
				return TimeSpan.FromSeconds(15L);
			}
			return StoppedHealthInterval;
		}
		return InitialHealthInterval;
	}

	public static bool ShouldProbeBeforeEngine([NotNullWhen(true)] NetworkAdapterInfo? activeTunnel)
	{
		return (object)activeTunnel != null;
	}

	public static bool CanRememberEngineProfile(NetworkAdapterInfo? activeTunnel)
	{
		return (object)activeTunnel == null;
	}

	public static bool CanUseDirectMode(NetworkAdapterInfo? activeTunnel, IReadOnlyCollection<ProbeResult> probes, bool engineRunning = false)
	{
		if ((object)activeTunnel != null && !engineRunning && probes.Count > 0)
		{
			return probes.All((ProbeResult probe) => probe.Ok);
		}
		return false;
	}

	public static TimeSpan GetHealthInterval(string? transportMode, string? state = null)
	{
		if (!string.Equals(state, "recovering", StringComparison.OrdinalIgnoreCase))
		{
			if (!string.Equals(state, "stopped", StringComparison.OrdinalIgnoreCase))
			{
				if (!string.Equals(state, "degraded", StringComparison.OrdinalIgnoreCase))
				{
					if (!string.Equals(transportMode, "engine", StringComparison.OrdinalIgnoreCase))
					{
						return DirectHealthInterval;
					}
					return EngineHealthInterval;
				}
				return DegradedHealthInterval;
			}
			return StoppedHealthInterval;
		}
		return InitialHealthInterval;
	}

	public static bool ShouldRotateProfile(bool engineRunning, IReadOnlyCollection<ProbeResult> probes)
	{
		return !engineRunning;
	}

	public static bool ShouldRotatePendingProfile(bool engineRunning, int consecutiveFailures, int attemptedProfiles, int totalProfiles, IReadOnlyCollection<ProbeResult> probes)
	{
        // A failed probe isn't a failed process. Live sessions never enter global rotation.
        return !engineRunning && attemptedProfiles == 1 && totalProfiles > 1;
    }
}
