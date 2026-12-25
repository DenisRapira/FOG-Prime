using FOG.Agent;
using FOG.Protocol;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;

internal static class AdaptiveTests
{
    private sealed class FailHandler(Exception error) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            => Task.FromException<HttpResponseMessage>(error);
    }

    internal static async Task Run(Action<bool,string> check)
    {
        foreach(var (error,stage) in new (Exception,string)[] {
            (new HttpRequestException(HttpRequestError.NameResolutionError),"dns"),
            (new SocketException((int)SocketError.ConnectionRefused),"tcp"),
            (new AuthenticationException(),"tls-rejected"),
            (new HttpRequestException(HttpRequestError.InvalidResponse),"http"),
            (new TimeoutException(),"unknown") })
        {
            using var checker=new ConnectionHealthChecker(new FailHandler(error));
            var probe=await checker.CheckHttpAttemptAsync("https://example.invalid/",default);
            check(!probe.Ok && probe.FailureStage==stage,"classify "+stage);
        }

        // A loopback socket accepts a connection but never answers the TLS ClientHello.
        using (var local = new TcpListener(IPAddress.Loopback,0))
        using (var checker=new ConnectionHealthChecker())
        {
            local.Start();
            int port=((IPEndPoint)local.LocalEndpoint).Port;
            using var stop=new CancellationTokenSource(5000);
            var pending=checker.CheckHttpAttemptAsync($"https://127.0.0.1:{port}/",stop.Token,TimeSpan.FromSeconds(1));
            using var client=await local.AcceptTcpClientAsync(stop.Token);
            var result=await pending;
            check(!result.Ok && result.FailureStage=="tls","loopback TLS stall: "+result.FailureStage);
        }

        var retried=await ConnectionHealthChecker.CheckStableAsync("gateway",n =>
            Task.FromResult(new ConnectionHealthChecker.ProbeAttempt(n==1,100,"private",n==0?"tcp":null)));
        check(retried.Ok && retried.Attempts==2 && retried.FailureStage=="tcp","retry retains original failure");
        check(!JsonSerializer.Serialize(retried).Contains("Attempts"),"wire contract unchanged");
        var ok=new[]{"gateway","www.youtube.com","discord.com","cdn.discordapp.com"}
            .Select(name=>new ProbeResult(name,true,100,"secret.example")).ToArray();
        ProbeResult fail=new("gateway",false,5000,"private") {FailureStage="tcp"};
        check(ProfileSearch.PreserveConnectedClient([ok[0],ok[1],new("dns",false,1,"")]),"independent DNS");
        check(ProfileSearch.PreserveConnectedClient([ok[0],ok[1],ok[3] with {Ok=false}]),"independent CDN");
        check(ProfileSearch.PreserveConnectedClient([new("discord-voice",true,1,""),fail]),"preserve observed voice");
        check(ProfileSearch.PreserveConnectedClient([new("discord-client",true,1,""),fail]),"preserve observed desktop");
        check(!ProfileSearch.PreserveConnectedClient([fail,ok[1]]),"unconfirmed startup still eligible");

        var dir=Directory.CreateTempSubdirectory("FOG43-");
        string file=Path.Combine(dir.FullName,"adaptive-quality.json");
        try
        {
            string key=new('A',64), second=new('B',64);
            const long now=1800000000;
            var core=new AdaptiveCore(dir.FullName);
            void Interval(int seconds,string state="ready") =>
                check(core.Interval("engine",state).TotalSeconds==seconds,$"{state} interval {seconds}");
            for(int i=0;i<6;i++) core.Observe(second,[ok[0],ok[1],ok[2],new("dns",true,1,"")],now-8*86400);
            Interval(60);
            for(int i=0;i<4;i++) core.Observe(key,ok,now);
            Interval(60);
            core.Observe(key,ok,now); Interval(90);
            for(int i=0;i<5;i++) core.Observe(key,ok,now);
            Interval(120);
            Interval(3,"recovering");
            check(core.Interval("direct","ready").TotalSeconds==15,"VPN cadence unchanged");
            core.Observe(key,[ok[0] with {LatencyMs=1000},..ok.Skip(1)],now);
            Interval(60);
            core.Observe(key,[retried],now);
            core.Flush();
            string json=File.ReadAllText(file);
            check(!json.Contains("private") && !json.Contains("secret") && !json.Contains("youtube.com"),"no host or payload retention");
            var list=JsonSerializer.Deserialize<List<AdaptiveCore.Series>>(json)!;
            var gateway=list.Single(s=>s.Service=="gateway");
            check(list.Count==4 && gateway.VariationMs>0 && gateway.MeanMs==175,"independent latency variation");
            check(gateway.FailedAttemptPercent==7.7 && gateway.Available,"failed attempts not packet loss");
            core=new AdaptiveCore(dir.FullName);
            core.Observe(second,[fail],now);
            Interval(10,"degraded");
            for(int i=0;i<3;i++) core.Observe(second,[fail],now);
            Interval(20,"degraded");
            for(int i=0;i<4;i++) core.Observe(second,[fail],now);
            Interval(40,"degraded");
            core.Observe(key,ok,now);
            Interval(60);
            core.Flush();
            list=JsonSerializer.Deserialize<List<AdaptiveCore.Series>>(File.ReadAllText(file))!;
            check(list.Count==5 && list.Single(s=>s.Key==second).FailedAttemptPercent==100 &&
                list.Single(s=>s.Key==key && s.Service=="gateway").Samples.Count==13,"reload and separate networks");
            for(int n=0;n<11;n++)
                for(int i=0;i<23;i++) core.Observe(n.ToString("X64"),ok,now+1+n);
            core.Flush();
            list=JsonSerializer.Deserialize<List<AdaptiveCore.Series>>(File.ReadAllText(file))!;
            check(list.Count==32 && list.All(s=>s.Samples.Count==20),"bounded history");
            core.Observe(key,ok,now+8*86400);
            core.Flush();
            check(JsonSerializer.Deserialize<List<AdaptiveCore.Series>>(File.ReadAllText(file))!.Count==4,"stale networks expire");
            File.WriteAllText(file,"{");
            core=new AdaptiveCore(dir.FullName);
            core.Observe(key,ok,now);
            check(JsonSerializer.Deserialize<List<AdaptiveCore.Series>>(File.ReadAllText(file))!.Count==4,"corrupt cache recovery");
            var unwritable=new AdaptiveCore(file);
            unwritable.Observe(key,ok,now);
            check(File.Exists(file),"unwritable history nonfatal");
        }
        finally
        {
            File.Delete(file);
            dir.Delete();
        }
    }
}
