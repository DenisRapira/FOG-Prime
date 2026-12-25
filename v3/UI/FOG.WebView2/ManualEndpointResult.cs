using System;

namespace FOG.WebView2;

internal sealed record ManualEndpointResult(bool Ok, long ElapsedMs, DateTimeOffset MeasuredAt)
{
    internal int? GatewayRttMs { get; init; }
}
