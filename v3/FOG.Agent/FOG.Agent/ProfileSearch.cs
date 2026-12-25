using System;
using System.Collections.Generic;
using System.Linq;
using FOG.Protocol;

namespace FOG.Agent;

internal sealed class ProfileSearch
{
	private readonly Dictionary<string, int> _scores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	public bool VoiceRequired { get; private set; }

	public IReadOnlyList<ProbeResult> IncludeVoiceRequirement(IReadOnlyList<ProbeResult> probes)
	{
		if (probes.Any((ProbeResult p) => p.Name == "discord-voice-idle"))
		{
			VoiceRequired = false;
		}
		else
		{
			VoiceRequired |= probes.Any((ProbeResult p) => p.Name == "discord-voice");
		}
		if (!VoiceRequired || probes.Any((ProbeResult p) => p.Name == "discord-voice"))
		{
			return probes;
		}
		return probes.Append(new ProbeResult("discord-voice", Ok: false, 0, "Waiting for desktop voice reconnection; audio not verified")).ToArray();
	}

	public void Record(string profile, IReadOnlyList<ProbeResult> probes)
	{
		_scores[profile] = Score(probes);
	}

	public string? Best(string current)
	{
		return (from p in _scores
			orderby p.Value descending, p.Key.Equals(current, StringComparison.OrdinalIgnoreCase) descending
			select p.Key).FirstOrDefault();
	}

	internal static int Score(IReadOnlyList<ProbeResult> probes)
	{
		return probes.Where((ProbeResult p) => p.Ok).Sum((ProbeResult p) => p.Name switch
		{
			"discord-voice" => 100, 
			"discord-client" => 40, 
			"gateway" => 30, 
			"www.youtube.com" => 20, 
			"discord.com" => 10, 
			"cdn.discordapp.com" => 5, 
			_ => 0, 
		});
	}

	internal static bool PreserveConnectedClient(IReadOnlyList<ProbeResult> probes)
	{
		// Desktop evidence is stronger than an unrelated synthetic HTTP check.
		if (probes.Any(p => p.Ok && p.Name is "discord-client" or "discord-voice"))
			return true;
		return probes.Any(p => p.Ok && p.Name == "gateway") &&
			probes.Any(p => p.Ok && p.Name == "www.youtube.com") &&
			probes.Where(p => !p.Ok).All(p => p.Name is "discord.com" or "cdn.discordapp.com" or "dns");
	}

	public void Reset()
	{
		_scores.Clear();
		VoiceRequired = false;
	}
}
