using System;
using System.Collections.Generic;

namespace FOG.Protocol;

public sealed record AgentSnapshot(string State, bool EngineRunning, bool ConnectionHealthy, string? ActiveProfile, DateTimeOffset UpdatedAt, IReadOnlyList<ProbeResult> Probes, CompatibilityInfo? Compatibility = null, string TransportMode = "engine", string? ActiveTunnel = null, bool GameFilterEnabled = false)
{
    // Optional on the wire: a .46 snapshot has no connectivity or recovery data.
    public bool? EngineChanged { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public StabilitySample? Stability { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public long NetworkEpoch { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public long PublicationSequence { get; init; }
    public ConnectivityReport? Connectivity { get; init; }
    public RecoveryReport? LastRecovery { get; init; }
    public DateTimeOffset? LastRecoveryAt { get; init; }
}
