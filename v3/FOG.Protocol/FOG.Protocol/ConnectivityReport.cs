#nullable enable
using System;
using System.Collections.Generic;

namespace FOG.Protocol;

// Only bounded, well-known service and reason codes. No URLs, addresses, headers or logs.
public sealed record ServiceHealth(string Service, string Status, string Stage, int Attempts, int Series, string Source)
{
    public string? Family { get; init; }
}
public sealed record ConnectivityReport(string Status, string Reason, DateTimeOffset MeasuredAt,
    IReadOnlyList<ServiceHealth> Components, string Context)
{
    public bool Fresh(DateTimeOffset now) =>
        now >= MeasuredAt && now - MeasuredAt <= TimeSpan.FromSeconds(150);
}
