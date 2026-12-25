using System;

namespace FOG.Protocol;

public sealed record CompatibilityInfo(bool Paused, string? Reason, string? Signal, DateTimeOffset? RetryAt);
