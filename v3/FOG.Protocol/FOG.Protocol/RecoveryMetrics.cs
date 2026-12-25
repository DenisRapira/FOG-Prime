using System;

namespace FOG.Protocol;

public sealed record RecoveryMetrics(int Count, int Failures, double FailureFraction, double? MedianMs, int? MinMs, int? MaxMs, DateTimeOffset? LastMeasuredAt);
