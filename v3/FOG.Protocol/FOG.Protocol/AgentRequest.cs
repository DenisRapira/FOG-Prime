namespace FOG.Protocol;

public sealed record AgentRequest(string Command, string? CorrelationId = null, string? SessionToken = null);
