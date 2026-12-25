namespace FOG.WebView2;

internal sealed record ManualNetworkResult(ManualEndpointResult Discord, ManualEndpointResult YouTube)
{
    public FOG.Protocol.ConnectivityReport? Report {get;init;}
}
