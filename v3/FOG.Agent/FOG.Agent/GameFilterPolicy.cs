using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FOG.Protocol;

namespace FOG.Agent;

internal static class GameFilterPolicy
{
	public static EngineProfile Apply(EngineProfile profile, bool enabled)
	{
		if (enabled)
		{
			IEnumerable<string> domains = GameCatalog.All.SelectMany((GameDefinition game) => game.Domains);
			string[] array = profile.Arguments.Select((string argument) =>
			{
				if (!argument.StartsWith("--hostlist-domains=", StringComparison.Ordinal))
				{
					return argument;
				}
				string[] array2 = argument.Substring("--hostlist-domains=".Length).Split(',');
				return (!array2.Contains("robrun.com", StringComparer.OrdinalIgnoreCase)) ? argument : ("--hostlist-domains=" + string.Join(',', array2.Concat(domains).Distinct(StringComparer.OrdinalIgnoreCase)));
			}).ToArray();
			if (array.Any((string argument) => argument.Length > 2048))
			{
				throw new InvalidDataException("Expanded game host list exceeds the argument budget.");
			}
			return profile with
			{
				Arguments = array
			};
		}
		List<string> list = profile.Arguments.ToList();
		int num = list.IndexOf("--filter-tcp=1024-65535");
		if (num <= 0 || list[num - 1] != "--new")
		{
			throw new InvalidDataException("Game filter boundary is missing.");
		}
		list.RemoveRange(num - 1, list.Count - num + 1);
		for (int num2 = 0; num2 < list.Count; num2++)
		{
			if (list[num2].StartsWith("--wf-tcp="))
			{
				list[num2] = "--wf-tcp=80,443,2053,2083,2087,2096,5222,8443";
			}
			if (list[num2].StartsWith("--wf-udp="))
			{
				list[num2] = "--wf-udp=443,19294-19344,50000-50100";
			}
		}
		return profile with
		{
			Arguments = list
		};
	}
}
