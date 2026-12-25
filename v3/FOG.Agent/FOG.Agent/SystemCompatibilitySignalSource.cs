using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace FOG.Agent;

public sealed class SystemCompatibilitySignalSource : ICompatibilitySignalSource
{
	private readonly SnapshotCache<IReadOnlyCollection<string>> _cache = new SnapshotCache<IReadOnlyCollection<string>>(CollectSignals, TimeSpan.FromSeconds(15L));

	public IReadOnlyCollection<string> GetActiveSignals()
	{
		return _cache.Read();
	}

	private static IReadOnlyCollection<string> CollectSignals()
	{
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		Process[] processes = Process.GetProcesses();
		foreach (Process process in processes)
		{
			using (process)
			{
				try
				{
					hashSet.Add(process.ProcessName);
				}
				catch (InvalidOperationException)
				{
				}
			}
		}
		return hashSet;
	}
}
