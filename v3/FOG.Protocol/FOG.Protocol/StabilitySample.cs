#nullable enable
namespace FOG.Protocol;

// Interval deltas, never percentages or a per-application packet loss estimate.
public sealed record StabilitySample(int? WindowMs, int? RxDiscarded, int? TxDiscarded,
    int? RxErrors, int? TxErrors, int? HostTcp4Resent, int? HostTcp6Resent,
    int? GatewayVariationMs, int? YoutubeVariationMs, bool Guarded)
{
    public BoostSample? Boost { get; init; }
}
