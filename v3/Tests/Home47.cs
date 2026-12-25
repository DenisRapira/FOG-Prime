using FOG.Agent;
using FOG.Protocol;
using FOG.WebView2;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static partial class Home47
{
    private static int passed;
    private static void Check(bool ok,string name)
    {
        if (!ok) throw new Exception(name);
        passed++;
        Console.WriteLine("PASS "+name);
    }

    private sealed class Clock : TimeProvider
    {
        internal long Seconds;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UnixEpoch.AddDays(20000).AddSeconds(Seconds);
        public override long GetTimestamp()=>Seconds*TimestampFrequency;
    }

    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel)
        {
            Interlocked.Increment(ref Calls);
            cancel.ThrowIfCancellationRequested();
            return Task.FromResult(respond(req));
        }
    }

    private static readonly string[] Names = ["gateway","www.youtube.com","discord.com","cdn.discordapp.com","dns"];
    private static ProbeResult[] Batch(params string[] failed) => Names.Select(name =>
        new ProbeResult(name,!failed.Contains(name),42,"private.example/secret") {
            FailureStage=failed.Contains(name) ? (name=="dns"?"dns-missing":"tcp") : null
        }).ToArray();

    internal static async Task<int> RunAsync()
    {
        using var deadline=new Timer(_=>Environment.Exit(124),null,TimeSpan.FromSeconds(45),Timeout.InfiniteTimeSpan);
        StartupChecks();
        await GatewayTiming();
        Scenarios();
        await Requests();
        await Supervisor();
        await Addresses();
        await RecoveryTests();
        await ReportTests();
        await HistoryTests();
        StabilityTests();
        await NetworkBoostTests();
        Console.WriteLine($"HOME48 pass={passed} fail=0");
        return 0;
    }

    private static void Scenarios()
    {
        var clock=new Clock();
        var tracker=new ConnectivityTracker();
        foreach(var (label,batch,expected,reason) in new (string,ProbeResult[],string,string)[]{
            ("all",Batch(),"healthy","ok"),
            ("cdn",Batch("cdn.discordapp.com"),"partial","cdn"),
            ("youtube",Batch("www.youtube.com"),"partial","youtube"),
            ("gateway",Batch("gateway"),"partial","gateway"),
            ("dns",Batch("dns"),"partial","dns"),
            ("api",Batch("discord.com"),"partial","api"),
            ("desktop",[..Batch("www.youtube.com"),new("discord-client",true,0,"private")],"partial","youtube"),
            ("two",Batch("gateway","www.youtube.com"),"partial","gateway"),
            ("outage",Batch(Names),"unreachable","no-service-response")
        })
        {
            tracker.Reset();
            var presentation=new ConnectionPresentation(clock);
            var report=tracker.Observe(batch, AccessContext.Home,clock.GetUtcNow());
            bool ready = expected=="healthy";
            var snapshot=new AgentSnapshot(ready?"ready":"degraded",true,ready,null,clock.GetUtcNow(),batch){ Connectivity=report };
            presentation.Present(snapshot);
            clock.Seconds+=61;
            var view=presentation.Present(snapshot);
            string title=expected switch {"healthy"=>"Активен","partial"=>"Частичный доступ",_=>"Проверяем сеть"};
            Check(report.Status==expected && report.Reason==reason && view.Title==title &&
                !TransportPolicy.ShouldRotatePendingProfile(true,2,1,4,batch) &&
                !JsonSerializer.Serialize(report).Contains("private"),"61s "+label+": "+title+"; live PID retained by policy");
            clock.Seconds+=100;
            Check(presentation.Present(snapshot) is {Title:"Проверяем сеть", Status:"recovering"},"expired not ready "+label);
            Check(presentation.Present(snapshot with {State="stopped",EngineRunning=false}).Status=="needsAttention",
                "stopped with diagnostics is not starting "+label);
        }
        Check(TransportPolicy.ShouldRotatePendingProfile(false,0,1,4,[]) &&
            !TransportPolicy.ShouldRotatePendingProfile(false,0,2,4,[]),"only one alternative after real process exit");
        tracker.Reset();
        var now=clock.GetUtcNow();
        Check(tracker.Observe([],AccessContext.Home,now).Status=="unknown","empty is not offline");
        foreach(var context in new[]{AccessContext.Managed,AccessContext.Proxy,AccessContext.Unknown,AccessContext.Ambiguous})
            Check(tracker.Observe([],context,now).Status=="unknown",context+" diagnostic only");
        Check(tracker.Observe([],AccessContext.NoLink,now).Reason=="no-link" &&
            tracker.Observe([],AccessContext.NoRoute,now).Reason=="no-route","link and route distinguished");
        Check(Worker.ClockGap(now,now.AddSeconds(150),TimeSpan.FromSeconds(15)) &&
            Worker.ClockGap(now,now.AddSeconds(-1),TimeSpan.FromSeconds(15)) &&
            !Worker.ClockGap(now,now.AddSeconds(16),TimeSpan.FromSeconds(15)),"resume and clock rewind invalidate pending state");
        var bad=Batch("gateway");
        foreach(int t in new[]{0,1,2,5,10}) tracker.Observe(bad,AccessContext.Home,now.AddSeconds(t));
        Check(tracker.Current!.Components[0] is {Series:3,Status:"persistent"},"independent series not packet counts");
        Check(tracker.Observe(bad,AccessContext.Tunnel,now.AddSeconds(16)).Components[0].Series==1,"VPN resets counter");
        Check(tracker.Observe(bad,AccessContext.Tunnel,now.AddSeconds(410)).Components[0].Series==1,"sleep expires series");
        tracker.Reset();
        foreach(int expected in new[]{15,30,60,120,300,300})
        {
            tracker.Observe(Batch(Names),AccessContext.Home,now);
            Check(tracker.Interval(TimeSpan.Zero,"degraded",0).TotalSeconds==expected,"outage delay "+expected);
        }
        tracker.Observe(Batch(),AccessContext.Home,now);
        Check(tracker.Interval(TimeSpan.FromSeconds(120),"ready",0).TotalSeconds==120,"normal cadence unchanged");
        Check(ServiceText.Client(tracker.Current!)=="Клиент не подтверждён.","missing journal not READY");
        var old=JsonSerializer.Deserialize<AgentSnapshot>("""{"State":"ready","ConnectionHealthy":true,"EngineRunning":true,"Probes":[]}""");
        Check(old?.Connectivity==null && new ConnectionPresentation().Present(old).Status=="ready","legacy snapshot");
    }
    private static HttpResponseMessage Reply(HttpRequestMessage req)
    {
        if(req.RequestUri!.Host=="www.youtube.com")return new(HttpStatusCode.NoContent);
        return new(HttpStatusCode.OK) {
            Content=req.RequestUri.Host=="discord.com"
                ? new StringContent("""{"url":"wss://gateway.discord.gg"}""")
                : new ByteArrayContent([137,80,78,71,13,10,26,10])
        };
    }

    private static async Task Requests()
    {
        const string url="https://www.youtube.com/generate_204";
        foreach(var (status,stage) in new (int,string)[]{(301,"redirect"),(401,"auth"),(403,"forbidden"),
            (405,"method"),(429,"rate-limit"),(503,"server"),(200,"response")})
        {
            var clock=new Clock();
            var handler=new Handler(req=>{
                if(req.RequestUri!.Host!="www.youtube.com")return Reply(req);
                var msg=new HttpResponseMessage((HttpStatusCode)status);
                msg.Headers.RetryAfter=new(TimeSpan.FromSeconds(110));
                return msg;
            });
            using var checker=new ConnectionHealthChecker(handler,clock:clock);
            var attempt=await ConnectionHealthChecker.CheckStableAsync("www.youtube.com",_=>checker.CheckHttpAttemptAsync(url,default));
            Check(attempt.FailureStage==stage && handler.Calls==1 && !ConnectivityTracker.IsPathFailure(attempt),
                stage+" no blind retry or path penalty");
            if(status is 429 or 503)
            {
                clock.Seconds+=108;
                var wait=await checker.CheckHttpAttemptAsync(url,default);
                var other=await checker.CheckHttpAttemptAsync("https://discord.com/api/v10/gateway",default);
                Check(wait is {FailureStage:"retry-later",RetryAfterSeconds:2} && other.Ok && handler.Calls==2,"per-host Retry-After "+status);
                clock.Seconds+=3;
                Check((await checker.CheckHttpAttemptAsync(url,default)).FailureStage==stage && handler.Calls==3,"deadline expires "+status);
            }
        }
        var original=new Handler(_=>throw new SocketException((int)SocketError.ConnectionRefused));
        var cold=new Handler(Reply);
        using (var checker=new ConnectionHealthChecker(original,newHandler:()=>cold))
        {
            var probe=await ConnectionHealthChecker.CheckStableAsync("www.youtube.com",i=>checker.RegularHttpAsync(url,default,i!=0));
            Check(probe is { Ok:true, Attempts:2, FailureStage:"tcp" } && original.Calls==1 && cold.Calls==1,
                "same endpoint, one new handler only on failure");
        }
        var hosts=new List<string>();
        int gateways=0;
        var direct=new Handler(Reply);
        using var auto=new ConnectionHealthChecker(direct,(_,_,_,_)=>{
            gateways++;
            return Task.FromResult(new ConnectionHealthChecker.ProbeAttempt(true,12,"fixture"));},
            newHandler:()=>throw new Exception("extra cold handler"),resolve:(name,token)=>{
                hosts.Add(name);
                if(hosts.Count<=2) throw new SocketException((int)SocketError.HostNotFound);
                return Task.FromResult<IPAddress[]>([IPAddress.Loopback]);
            });
        var start=await auto.CheckStartupAsync(default);
        Check(start.All(x=>x.Ok) && gateways==1 && direct.Calls==3 && hosts.Count==0,"healthy startup 4, no preflight");
        var first=await auto.CheckAsync(default);
        Check(hosts.SequenceEqual(["discord.com","discord.com"]) &&
            first.Single(p=>p.Name=="dns").FailureStage=="dns-missing","DNS retries same name");
        int before=direct.Calls;
        var healthy=await auto.CheckAsync(default);
        Check(healthy.Count==5 && healthy.All(x=>x.Ok) && gateways==3 && direct.Calls-before==3 && hosts.Count==3,
            "healthy batch 5, no additional requests");
        var failed = start.Select(p => p.Name == "gateway" ? p with { Ok=false, FailureStage="tcp" } : p).ToArray();
        before = direct.Calls;
        var retry = await auto.CheckStartupAsync(default,true,failed);
        Check(direct.Calls==before && gateways==4 && retry[0] is { Ok:true, Attempts:2, FailureStage:"tcp" },
            "startup confirmation retries only the failed Gateway");
        failed[0] = failed[0] with { FailureStage="tls-rejected" };
        var refused = await auto.CheckStartupAsync(default,true,failed);
        Check(direct.Calls==before && gateways==4 && !refused[0].Ok,"certificate rejection not retried");
    }
}
