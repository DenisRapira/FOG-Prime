namespace FOG.Agent;

internal sealed record RecoveryContext(string Network, long Generation, int? EnginePid, long? EngineStarted);
