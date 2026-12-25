using System;

namespace FOG.WebView2;

internal sealed record RecoveryResult(RecoveryKind Kind, string Message, RecoverySnapshot? Snapshot = null, DnsObservation? System = null, DnsObservation? Comparison = null)
{
	internal DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

	internal bool CacheCleared { get; init; }
}
