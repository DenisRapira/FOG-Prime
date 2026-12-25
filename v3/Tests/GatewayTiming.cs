using System.Net.WebSockets;
using System.Net;
using System.Text;
using System.Text.Json;
using FOG.Agent;
using FOG.Protocol;
using FOG.WebView2;

internal static partial class Home47
{
    private sealed class Millis : TimeProvider
    {
        public long Now;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
    }

    private sealed class GatewaySocket(Millis clock,string hello,string ack) : WebSocket
    {
        private int frame;
        internal int Sent;
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var response = frame switch { 0 => hello, 1 => ack[..2], 2 => ack[2..], _ => throw new InvalidOperationException() };
            clock.Now+=frame switch { 0=>370, 1=>14, _=>24 };
            var size=Encoding.UTF8.GetBytes(response,buffer.AsSpan());
            return Task.FromResult(new WebSocketReceiveResult(size, WebSocketMessageType.Text, frame++!=1));
        }
        public override Task SendAsync(ArraySegment<byte> bytes,WebSocketMessageType type,bool last,CancellationToken token)
        {
            if (frame!=1 || type!=WebSocketMessageType.Text || !last ||
                Encoding.UTF8.GetString(bytes.AsSpan())!="{\"op\":1,\"d\":null}") throw new InvalidOperationException();
            clock.Now+=4;
            Sent++;
            return Task.CompletedTask;
        }
        public override WebSocketState State=>WebSocketState.Open;
        public override WebSocketCloseStatus? CloseStatus=>null;
        public override string? CloseStatusDescription=>null;
        public override string? SubProtocol=>null;
        public override void Abort(){}
        public override void Dispose(){}
        public override Task CloseAsync(WebSocketCloseStatus status,string? message,CancellationToken token)=>Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus status,string? message,CancellationToken token)=>Task.CompletedTask;
    }

    private static async Task GatewayTiming()
    {
        const string hello="""{"op":10,"d":{"heartbeat_interval":40000}}""";
        const string ack="""{"op":11}""";
        var clock=new Millis();
        using var valid=new GatewaySocket(clock,hello,ack);
        var rtt=await GatewayHandshake.MeasureHeartbeatAsync(valid,default,clock);
        Check(clock.Now==412 && rtt==42 && valid.Sent==1,
            "412 ms full / 42 ms heartbeat: fragmented ACK timed without HELLO and no extra packet");
        using var wrong=new GatewaySocket(clock,hello,"{\"op\":12}");
        Check(await GatewayHandshake.MeasureHeartbeatAsync(wrong,default,clock)==null,"unexpected opcode yields no RTT");
        using var bad=new GatewaySocket(clock,"{}",ack);
        Check(await GatewayHandshake.MeasureHeartbeatAsync(bad,default,clock)==null && bad.Sent==0,"invalid HELLO never starts measurement");
        var repeated=await ConnectionHealthChecker.CheckStableAsync("gateway",i=>Task.FromResult(
            i==0 ? new ConnectionHealthChecker.ProbeAttempt(false,3100,"fixture","tcp")
                 : new ConnectionHealthChecker.ProbeAttempt(true,412,"fixture",GatewayRttMs:rtt)));
        Check(repeated is {GatewayRttMs:42,LatencyMs:1756,Attempts:2,Ok:true},"retry keeps last ACK separate from adaptive average");
        using var checker=new ConnectionHealthChecker(new Handler(Reply),
            (_,_,_,_)=>Task.FromResult(new ConnectionHealthChecker.ProbeAttempt(true,412,"test",GatewayRttMs:rtt)),
            resolve:(_,_)=>Task.FromResult<IPAddress[]>([IPAddress.Loopback]));
        var batch=await checker.CheckManualAsync(default);
        var now=DateTimeOffset.UtcNow;
        var snap=new AgentSnapshot("ready",true,true,"test",now,batch){
            Connectivity=new ConnectivityTracker().Observe(batch,AccessContext.Home,now)};
        var snapshot=JsonSerializer.Deserialize<AgentSnapshot>(JsonSerializer.Serialize(snap))!;
        var manual=ManualNetworkCheck.FromSnapshot(snapshot);
        Check(manual.Discord is {Ok:true,ElapsedMs:412,GatewayRttMs:42} && manual.YouTube.GatewayRttMs==null,
            "manual Agent snapshot round trip preserves distinct metrics and separate YouTube result");
        Check(ManualNetworkCheck.FromSnapshot(snapshot with{Probes=[new("gateway",true,412,"legacy")]}).Discord.GatewayRttMs==null,
            "old wire payload cannot be mistaken for heartbeat RTT");
    }
}
