using System;

namespace FOG.Protocol;

public sealed record RecoverySample(string Endpoint, bool Ok, int DurationMs, DateTimeOffset MeasuredAt);
