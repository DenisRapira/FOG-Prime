using System;
using System.Collections.Generic;
using System.IO;

namespace FOG.Agent;

public sealed class CompatibilityGuard(ICompatibilitySignalSource signalSource)
{
	private static readonly HashSet<string> ProtectedGameSignals = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "EasyAntiCheat", "EasyAntiCheat_EOS", "EasyAntiCheat_EOS_Setup", "EasyAntiCheat_Setup", "EasyAntiCheatLauncher", "EACLauncher", "start_protected_game" };

	public CompatibilityBlock Check()
	{
		foreach (string activeSignal in signalSource.GetActiveSignals())
		{
			if (ProtectedGameSignals.Contains(Normalize(activeSignal)))
			{
				return new CompatibilityBlock(IsActive: true, activeSignal, "protectedGame");
			}
		}
		return CompatibilityBlock.None;
	}

	public static string Normalize(string processName)
	{
		string fileName = Path.GetFileName(processName.Trim());
		if (!fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
		{
			return fileName;
		}
		string text = fileName;
		return text.Substring(0, text.Length - 4);
	}
}
