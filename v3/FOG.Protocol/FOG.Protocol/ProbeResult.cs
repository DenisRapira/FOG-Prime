namespace FOG.Protocol;

public sealed record ProbeResult(string Name, bool Ok, int LatencyMs, string Detail)
{
	// Gateway heartbeat RTT is separate from total probe time used by the adaptive engine.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? GatewayRttMs { get; init; }

    // Internal measurement inputs. Only the bounded summary is sent to the UI.
	[System.Text.Json.Serialization.JsonIgnore]
	public int Attempts { get; init; } = 1;

	[System.Text.Json.Serialization.JsonIgnore]
	public string? FailureStage { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public int? RetryAfterSeconds { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? Family { get; init; }
}
