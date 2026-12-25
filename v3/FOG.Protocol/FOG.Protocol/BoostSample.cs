#nullable enable
namespace FOG.Protocol;

public sealed record BoostSample(int DownKbps,int UpKbps,int? LinkMbps,int? SharedDelayMs,string State);
