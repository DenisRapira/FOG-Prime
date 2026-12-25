using FOG.Agent;
using FOG.Protocol;
using System.IO;
using System.Text.Json;

internal static partial class Home47
{
    private sealed class PolicyStand : IBoostPolicies
    {
        public readonly List<bool> Changes=[];
        public bool Break;
        public Task SetAsync(string id,BoostRequest request,bool enabled)
        {
            Changes.Add(enabled);
            if(enabled && Break) throw new IOException("test partial apply");
            return Task.CompletedTask;
        }
    }

    private static async Task NetworkBoostTests()
    {
        var monitor=new StabilityMonitor();
        long tick=0,rx=0,tx=0;
        var adapter=new AdapterCounters("stand",100,100,0,0,0,0,1,null,0,0,1000000000);
        monitor.Observe(adapter,Batch(),tick);
        StabilitySample Read(int down=200,int up=50,int gateway=30,int youtube=60)
        {
            tick+=10000;
            rx+=down*1250L;
            tx+=up*1250L;
            var results=Batch();
            results[0]=results[0] with { LatencyMs=gateway };
            results[1]=results[1] with { LatencyMs=youtube };
            return monitor.Observe(adapter with{BytesIn=rx,BytesOut=tx},results,tick);
        }
        Check(Read().Boost is {DownKbps:200,UpKbps:50,LinkMbps:1000,State:"insufficient"},
            "boost rates are interval kilobits, not link capacity");
        Read();
        Check(Read().Boost is {State:"idle",SharedDelayMs:0},"three idle readings establish independent medians");
        Check(Read(20000,6000).Boost?.State=="busy","throughput alone does not establish queuing");
        Check(Read(500,9000,200,60).Boost?.State=="busy","isolated slow service is not shared pressure");
        Check(Read(500,9000,200,150).Boost is {State:"watch",SharedDelayMs:90},"one paired spike remains provisional");
        Check(Read(500,9000,200,150) is {Guarded:true, Boost.State:"pressure"},"two busy windows pause profile learning");
        Check(Read().Boost?.State=="idle" && !Read().Guarded,"normal load releases pressure");
        adapter=adapter with {LinkBps=100000000};
        Check(Read().Boost==null && Read().Boost is {LinkMbps:100,State:"insufficient"},"speed renegotiation invalidates baseline");
        rx=tx=0;
        Check(Read().Boost==null,"decreasing byte counter resets estimator");
        var data=ApplicationTraffic.Compare(
            [new("1","app",20,10),new("2","app",500,600),new("3","old",11,12)],
            [new("1","app",1020,5010),new("2","app",1,2),new("3","new",111,222),new("4","new",null,null)],1000);
        Check(data[0] is {App:"app",Connections:2,Measured:1,OutKbps:8,InKbps:40},"flow deltas exclude counter rollback");
        Check(data[1] is {Measured:0,OutKbps:null,InKbps:null},"missing ESTATS and reused process never report zero traffic");
        var command=new[]{"--network-boost","session","discord","onedrive","10","--confirm"};
        var request=BoostRequest.Parse(command)!;
        Check(request is {Game:"Discord",Background:"OneDrive",UploadMbps:10},"fixed application pair and explicit capacity");
        Check(BoostRequest.Parse(command[..^1])==null && BoostRequest.Parse([..command[..3],"x.exe","10","--confirm"])==null &&
            BoostRequest.Parse([..command[..4],"0","--confirm"])==null,"no implicit or arbitrary system policy");
        foreach(var context in new[]{"managed","proxy","tunnel","unknown","ambiguous","nolink"})
            Check(BoostSession.Pressure(JsonSerializer.SerializeToElement(new{context}),10)==null,"no QoS for "+context);
        Check(BoostSession.Pressure(JsonSerializer.SerializeToElement(new{context="home",fresh=false}),10)==null,"stale report releases QoS");
        var stand=new PolicyStand();
        var session=new BoostSession(request,stand);
        var frames=new Queue<bool?>([false,true,true,false,false,true,null]);
        await session.RunAsync(_=>Task.FromResult(frames.Dequeue()),default);
        Check(stand.Changes.SequenceEqual([true,false,true,false]),"one operation per transition and cleanup on network change");
        stand.Changes.Clear();
        stand.Break=true;
        bool failed=false;
        int polls=0;
        try { await session.RunAsync(_=>Task.FromResult<bool?>(++polls==1 ? true : null),default); }
        catch(IOException) { failed=true; }
        Check(failed && stand.Changes.SequenceEqual([true,false]),"cleanup after partial policy creation");
        stand.Changes.Clear();
        stand.Break=false;
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await session.RunAsync(_=>{
            if(stand.Changes.Count>0) cts.Cancel();
            return Task.FromResult<bool?>(true);
        },cts.Token);
        Check(stand.Changes.SequenceEqual([true,false]),"session cancellation releases owned rules");
    }
}
