using System.IO;
using System.Diagnostics;
using FOG.WebView2;
using FOG.Agent;
using Microsoft.Extensions.Options;

class Checks
{
    sealed class OfflineHandler : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }
    [STAThread]
    static int Main(string[] args)
    {
        DiagnosticLog.SuppressForTests = true;
        if(args[0]=="stand47") {Console.ReadLine(); return 0;}
        if(args[0]=="startup481") return Home47.NativeStartup().GetAwaiter().GetResult();
        if(args[0]=="home47") return Home47.RunAsync().GetAwaiter().GetResult();
        if(args[0]=="isolated-ui") return DockReview.Review(args[1],args[2]);
        if(args[0] is "dock" or "desktop-home" or "desktop-deep") return DockReview.Run(args[0],args[1]);
        if(args[0]=="home") return HomeTests.RunSuite([args[1]]);
        if(args[0]=="deep") return DeepChecks.RunSuite();
        int count=0;
        void Require(bool ok,string label) {
            if(!ok) throw new Exception(label);
            Console.WriteLine("PASS "+label);
            count++;
        }
        AdaptiveTests.Run(Require).GetAwaiter().GetResult();
        if(args[0]=="adaptive"){ Console.WriteLine($"TOTAL pass={count} fail=0"); return 0; }
        var retry=new RetryWindow();
        Require(retry.TrySchedule(0) && !retry.TrySchedule(4999),"initial cooldown");
        Require(retry.TrySchedule(5000) && !retry.TrySchedule(14999),"second cooldown");
        Require(retry.TrySchedule(15000) && !retry.TrySchedule(90000),"bounded retries");
        retry.Reset();
        Require(retry.TrySchedule(90001),"new session");
        var history = new EndpointHistory();
        var events = new List<string>();
        history.Observe([new("gateway",false,0,"private"),new("www.youtube.com",true,1,"")],0,events.Add);
        history.Observe([new("gateway",false,0,"private")],70,events.Add);
        history.Observe([new("gateway",false,0,"private")],130,events.Add);
        history.Observe([new("gateway",true,0,"private")],151,events.Add);
        Require(events.SequenceEqual(["FOG41: gateway down 0s","FOG41: gateway still-down 130s","FOG41: gateway restored 151s"]),"independent bounded history");
        history.Observe([new("www.youtube.com",false,0,"")],160,events.Add);
        history.Reset();
        history.Observe([new("www.youtube.com",true,0,"")],180,events.Add);
        Require(events.Count==4,"no stale recovery");
        using var checker = new FOG.Agent.ConnectionHealthChecker(new OfflineHandler(),
            (_,_,_,_)=>Task.FromResult(new FOG.Agent.ConnectionHealthChecker.ProbeAttempt(false,2,"fixture")));
        events.Clear();
        history.Observe(checker.CheckStartupAsync(default).GetAwaiter().GetResult(),200,events.Add);
        Require(events.Count==4 && new[]{"discord","cdn","gateway","youtube"}.All(k=>events.Contains($"FOG41: {k} down 0s")),"startup checker event names");
        string app=Path.GetFullPath(args[1]);
        var options=Options.Create(new AgentOptions());
        using var verifier = new RuntimeIntegrityVerifier(options);
        verifier.VerifyAsync(default).GetAwaiter().GetResult();
        Require(true,"runtime and manifest verified");
        var catalog=new ProfileCatalog(options);
        Require(catalog.All.Count==4,"embedded profiles verified");
        var runtime=Path.Combine(app,"runtime");
        foreach(var profile in catalog.All)
        foreach(bool game in new[]{false,true}){
            string label=profile.Id+" games="+game;
            var arguments=GameFilterPolicy.Apply(profile,game).Arguments;
            Require(arguments.Contains("--filter-tcp=80,443,5222") &&
                arguments.Any(a=>a.StartsWith("--hostlist-domains=telegram.org,")) &&
                arguments.Any(a=>a.StartsWith("--ipset-ip=") && a.Split(',').Length==14) &&
                arguments.Contains("--filter-tcp=1024-65535")==game,"scoping "+label);
            var items=arguments.ToList();
            int web=items.IndexOf("--hostlist-domains=web.telegram.org");
            int udp=items.IndexOf("--filter-udp=443");
            Require(web>0 && items[web-1]=="--filter-tcp=443" &&
                items[web+1]=="--dpi-desync=fake,hostfakesplit" &&
                web<items.FindIndex(item=>item.StartsWith("--hostlist-domains=telegram.org,")) &&
                web<items.FindIndex(item=>item.StartsWith("--ipset-ip=")) &&
                udp>=0 && items[udp+1].Split(',').Contains("web.telegram.org"),"web precedence and QUIC "+label);
            var psi = new ProcessStartInfo(Path.Combine(runtime,"FOG.Engine.exe")) {
                WorkingDirectory=runtime, UseShellExecute=false,CreateNoWindow=true
            };
            psi.ArgumentList.Add("--dry-run");
            foreach(string arg in arguments) psi.ArgumentList.Add(arg.Replace("${runtime}",runtime));
            using var child=Process.Start(psi)!;
            if(!child.WaitForExit(6000)){child.Kill(); throw new TimeoutException(label);}
            Require(child.ExitCode==0,"dry-run "+label);
        }
        Console.WriteLine("TOTAL pass="+count+" fail=0");
        return 0;
    }
}
