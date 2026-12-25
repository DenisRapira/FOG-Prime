using System;
using System.Linq;

namespace FOG.Protocol;

public static class AgentProtocol
{
	public const string PipeName = "fog-prime-agent-v3";

	public const string LegacyPipeName = "fog-prime-agent-v2";

	public const string LegacyPipeNameV1 = "fog-prime-agent-v1";

	public const int Version = 3;

	public const string SessionPipeEnvironment = "FOG_PRIME_PIPE_NAME";

	public static bool IsSessionPipeName(string? name)
	{
		if (name != null && name.StartsWith("fog-prime-session-", StringComparison.Ordinal) && name.Length == 50)
		{
			return name.AsSpan(18).ToArray().All(Uri.IsHexDigit);
		}
		return false;
	}
}
