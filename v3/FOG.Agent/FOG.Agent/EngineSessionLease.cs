namespace FOG.Agent;

public sealed record EngineSessionLease(int Version, int ProcessId, long ProcessStartUtcTicks, string ProfileId, string ExecutablePath, string Signature, bool GameFilterEnabled = false);
