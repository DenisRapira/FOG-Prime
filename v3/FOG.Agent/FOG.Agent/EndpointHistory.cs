using System;
using System.Collections.Generic;
using FOG.Protocol;

namespace FOG.Agent;

// Consume only measurements already accepted by the supervisor. No additional probes.
internal sealed class EndpointHistory
{
	private readonly Dictionary<string, (long Since, long Reported)> _down = new();
	internal void Reset() => _down.Clear();

	internal void Observe(IEnumerable<ProbeResult> results, long now, Action<string> report)
	{
		foreach (var result in results)
		{
			string key = result.Name switch
			{
				"gateway" => "gateway",
				"discord.com" => "discord",
				"cdn.discordapp.com" => "cdn",
				"www.youtube.com" => "youtube",
				_ => null
			};
			if (key == null) continue;
			if (!_down.TryGetValue(key, out var entry))
			{
				if (!result.Ok)
				{
					_down[key] = (now, now);
					report($"FOG41: {key} down 0s");
				}
				continue;
			}
			long seconds = Math.Max(0, now - entry.Since);
			if (result.Ok)
			{
				_down.Remove(key);
				report($"FOG41: {key} restored {seconds}s");
			}
			else if (now - entry.Reported >= 120)
			{
				_down[key] = (entry.Since, now);
				report($"FOG41: {key} still-down {seconds}s");
			}
		}
	}
}
