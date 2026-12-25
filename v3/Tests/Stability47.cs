using FOG.Agent;
using FOG.Protocol;
using System.IO;

internal static partial class Home47
{
    private static void StabilityTests()
    {
        var monitor=new StabilityMonitor();
        var c=new AdapterCounters("fixture",1000,1000,200,30,0,0,500,null);
        var ok=Batch();
        Check(AdapterCounters.Read(new Adapters())==null,"stand adapters cannot read host counters");
        Check(monitor.Observe(c,ok,1000) is {WindowMs:null,RxDiscarded:null,HostTcp4Resent:null},
            "first observation has no inferred losses");
        c=c with { RxDrop=201,TxDrop=32,Tcp4=503,Tcp6=100 };
        var s=monitor.Observe(c,ok,11000);
        Check(s is {WindowMs:10000,RxDiscarded:1,TxDiscarded:2,HostTcp4Resent:3,HostTcp6Resent:null,
            GatewayVariationMs:0,Guarded:false},"independent deltas, no false IPv6 reading");
        c=c with {Tcp4=3, Tcp6=105};
        Check(monitor.Observe(c,ok,21000) is {HostTcp4Resent:null,HostTcp6Resent:5},"TCP reset isolated by family");
        c=c with {RxDrop=0};
        Check(monitor.Observe(c,ok,31000).WindowMs==null,"counter reset discards interval");
        c=c with {Id="new"};
        Check(monitor.Observe(c,ok,41000).RxDiscarded==null,"adapter replacement discards interval");
        Check(monitor.Observe(c,ok,401000).WindowMs==null,"sleep gap resets baseline");
        Check(monitor.Observe(c,ok,390000).WindowMs==null,"nonmonotonic clock resets baseline");
        c=c with {RxErrors=1};
        Check(!monitor.Observe(c,ok,400000).Guarded,"one adapter error cannot change policy");
        c=c with {RxErrors=2};
        var guard=monitor.Observe(c,ok,410000);
        Check(guard.Guarded,"consecutive errors suspend learning");
        Check(monitor.Observe(c,ok,420000).Guarded && !monitor.Observe(c,ok,430000).Guarded,
            "two clean intervals release guard");
        var slow=ok.Select(x=>x with {LatencyMs=700}).ToArray();
        Check(monitor.Observe(c,slow,440000) is {GatewayVariationMs:658,YoutubeVariationMs:658,Guarded:false},
            "variation is absolute difference, not packet jitter");
        Check(monitor.Observe(c,ok,450000).Guarded,"repeated shared latency spikes guard sessions");
        monitor.Reset();
        monitor.Observe(null,ok,1);
        Check(monitor.Observe(null,Batch("gateway"),10001) is {GatewayVariationMs:null,YoutubeVariationMs:0},
            "failed probe cannot become latency");
        var retried=ok.Select(p=>p with {Attempts=2}).ToArray();
        Check(monitor.Observe(null,retried,20001).YoutubeVariationMs==null,"do not mix retry averages with first attempts");
        monitor.Reset();
        for(int i=1;i<=30;i++) monitor.Observe(c with {Tcp4=i*10000},ok,10000*i);
        Check(monitor.Current is {Guarded:false,HostTcp4Resent:10000},"other processes' TCP cannot trigger recovery");
        monitor.Reset();
        for(int i=0;i<4;i++) monitor.Observe(c with {Rx=i*1000000,RxDrop=5*i},ok,10000*i);
        Check(monitor.Current is {Guarded:false,RxDiscarded:5},"small discard count on a busy adapter stays diagnostic");
        for(int i=1;i<=2;i++) monitor.Observe(c with {Rx=3000000+i*100,RxDrop=15+5*i},ok,30000+10000*i);
        Check(monitor.Current?.Guarded==true,"repeated discard bursts on quiet link pause learning");
        var tracker=new ConnectivityTracker();
        var at=DateTimeOffset.UnixEpoch;
        for(int i=0;i<6;i++)
        {
            tracker.Observe(Batch("gateway"),AccessContext.Home,at.AddSeconds(i*30));
            Check(tracker.Interval(TimeSpan.FromSeconds(10),"degraded",0).TotalSeconds==(i<2?10:i<5?30:60),
                "partial service cooldown series "+(i+1));
        }
        for(int i=1;i<=80;i++) tracker.Observe(Batch("gateway"),AccessContext.Home,at.AddSeconds(150+60*i));
        Check(tracker.Interval(TimeSpan.FromSeconds(10),"degraded",0).TotalSeconds==60 &&
            tracker.Current!.Components.First(c=>c.Service=="gateway").Series==61,"long outage stays bounded without retry bursts");
        tracker.Observe(Batch("gateway"),AccessContext.Home,at.AddSeconds(5400));
        Check(tracker.Interval(TimeSpan.FromSeconds(10),"degraded",0).TotalSeconds==10,"observation gap releases cooldown");
        tracker.Observe(ok,AccessContext.Home,at.AddSeconds(5410));
        Check(tracker.Interval(TimeSpan.FromSeconds(10),"degraded",0).TotalSeconds==10,"healthy clears service cooldown");
        Check(new[]{1,2,3,4}.Select(EngineSupervisor.TrialDelayMs).SequenceEqual(new long[]{300000,600000,1200000,1200000}),
            "trial cooldown capped at 20 minutes");

        var folder=Directory.CreateTempSubdirectory("FOG-47-rating-");
        try
        {
            var rank=new ProfileStability(folder.FullName);
            long tick=80;
            void Feed(string profile,ProbeResult[] probes,StabilitySample? sample=null)
            {
                for(int i=0;i<3;i++) rank.Record("home",profile,probes,tick+=10,sample);
            }
            Feed("best",ok);
            Feed("bad",Batch("gateway"));
            Feed("shared",Batch("gateway","www.youtube.com"));
            Feed("guarded",ok,guard);
            Feed("dns",Batch("dns"));
            var loaded=new ProfileStability(folder.FullName);
            int Score(string id)=>loaded.Score("home",id,"gateway",tick);
            Check(Score("best")==100 && Score("bad")==25,"trusted profile ordering persists per service");
            Check(Score("shared")==70 && Score("guarded")==70 && Score("dns")==70,"inconclusive failures never penalize a profile");
            Check(loaded.Score("other","best","gateway",tick)==70,"profile scores scoped to a network");
            Check(loaded.Score("home","bad","youtube",tick)==75,"rating targets individual affected service");
            Check(new ProfileStability(folder.FullName).Score("home","best","gateway",70)==70,"future scores ignored on clock rollback");
            Check(loaded.Score("home","best","gateway",700000)==70,"profile history expires");
            var learning=new ServiceLearning(folder.FullName);
            EngineProfile P(string id)=>new(id,1,"fixture",["--filter-tcp=443","--hostlist-domains=discord.gg",id]);
            EngineProfile[] catalog=[P("current"),P("bad"),P("unknown"),P("best")];
            for(int i=0;i<3;i++) learning.Observe("home","current",3,Batch("gateway"),200+i*15);
            var order=learning.Next("home",catalog,235);
            Check(order[0].Id=="best" && order[1]==catalog[0] && order.Count==catalog.Length,
                "confirmed outage selects strongest trusted candidate with original fallback");
            learning.Reset();
            for(int i=0;i<3;i++) learning.Observe("home","current",3,Batch("gateway"),300+i*15);
            learning.Observe("home","current",3,Batch("gateway"),350,guard);
            Check(learning.Next("home",catalog,355)==catalog,"guard withdraws speculative selection");
            var file=Path.Combine(folder.FullName,"stability-v1.json");
            var text=File.ReadAllText(file);
            Check(!text.Contains("home") && !text.Contains("best") && !text.Contains("private"),"no raw identifiers in scores");
            File.WriteAllText(file,"[null,");
            Check(new ProfileStability(folder.FullName).Score("home","best","gateway",400)==70,"corrupt file is neutral");
        }
        finally
        {
            File.Delete(Path.Combine(folder.FullName,"stability-v1.json"));
            File.Delete(Path.Combine(folder.FullName,"next-service-v1.json"));
            folder.Delete();
        }
    }
}
