namespace FOG.Protocol;

public sealed record AgentResponse(bool Ok, string State, string Message, string? CorrelationId, AgentSnapshot? Snapshot = null, RecoveryReport? Recovery = null);
