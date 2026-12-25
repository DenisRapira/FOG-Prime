using FOG.Agent;
using FOG.Protocol;
using FOG.WebView2;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static partial class Home47
{
    private static void StartupChecks()
    {
        Check(LocalNetworkPolicy.IsDefaultValue("ProxySettingsPerUser",1) &&
            LocalNetworkPolicy.IsDefaultValue("CallLegacyWCMPolicies",0) &&
            LocalNetworkPolicy.IsEmptyCache("Cache",0,0),"default per-user proxy setting with empty cache is not management");
        foreach(var (key,value) in new (string,object)[]{("ProxySettingsPerUser",0),("CallLegacyWCMPolicies",1),
            ("ProxySettingsPerUser","1"),("OtherSetting",0),("ProxyEnable",1),("AutoConfigURL","fixture")})
            Check(!LocalNetworkPolicy.IsDefaultValue(key,value),"fail closed on non-default "+key);
        Check(!LocalNetworkPolicy.IsEmptyCache("Cache",1,0) && !LocalNetworkPolicy.IsEmptyCache("Cache",0,1)
            && !LocalNetworkPolicy.IsEmptyCache("Other",0,0),"unknown or nonempty policy key stays protected");
        Check(LocalNetworkPolicy.JoinPolicy(0,1)=="direct" && LocalNetworkPolicy.JoinPolicy(0,2)=="direct" &&
            LocalNetworkPolicy.JoinPolicy(0,3)=="managed" && LocalNetworkPolicy.JoinPolicy(0,0)=="unknown" &&
            LocalNetworkPolicy.JoinPolicy(5,2)=="unknown","domain or unreadable local membership is never home");
        var adapters=new Adapters();
        var detector=new ExternalTunnelDetector(adapters);
        foreach(var (policy,expected) in new[]{("direct",AccessContext.Home),("proxy",AccessContext.Proxy),
            ("managed",AccessContext.Managed),("unknown",AccessContext.Unknown),("unexpected",AccessContext.Unknown)})
            Check(detector.Classify(()=>policy)==expected,"one active gateway: "+policy);
        foreach(var access in new[]{AccessContext.Ambiguous,AccessContext.NoRoute,AccessContext.NoLink,AccessContext.Tunnel,AccessContext.Unknown})
        {
            adapters.Access=access;
            Check(detector.Classify(()=>throw new Exception("policy must not run"))==access,"adapter guard first: "+access);
        }
        var clock=new Clock();
        var presentation=new ConnectionPresentation(clock);
        var tracker=new ConnectivityTracker();
        var shot=new AgentSnapshot("degraded",false,false,"private",clock.GetUtcNow(),[],TransportMode:"stopped")
        { Connectivity=tracker.Observe([],AccessContext.Managed,clock.GetUtcNow()) };
        var view=presentation.Present(shot);
        Check(view.Status=="needsAttention" && view.Title=="Режим не запущен" && view.Message.Contains("организации"),
            "managed state immediately explains why mode did not start");
        var log=ConnectionPresentation.TransportSummary(shot);
        Check(log.Contains("context=managed") && log.Contains("reason=incomplete") && !log.Contains("private") &&
            !ConnectionPresentation.TransportSummary(shot with{Connectivity=shot.Connectivity with{Context="private",Reason="private"}}).Contains("private"),
            "startup diagnostics name the gate but never log untrusted strings");
        presentation.Reset();
        for(int i=0;i<62;i++)
        {
            clock.Seconds=i;
            view=presentation.Present(shot with { Connectivity=tracker.Observe([],AccessContext.Home,clock.GetUtcNow()) });
        }
        Check(view.Status=="needsAttention","repeated fresh inactive snapshots cannot loop on checking forever");
        clock.Seconds=230;
        Check(presentation.Present(shot).Status=="needsAttention","stale idle report offers retry");
        var ok=shot with{State="ready",TransportMode="engine",EngineRunning=true,ConnectionHealthy=true,
            Connectivity=tracker.Observe(Batch(),AccessContext.Home,clock.GetUtcNow())};
        Check(presentation.Present(ok).Status=="ready","working result clears inactive timeout");
        Check(!ConnectionPresentation.HasSnapshot(new(false,"degraded","private",null,ok)) &&
            !ConnectionPresentation.HasSnapshot(new(true,"ready","private",null)) &&
            ConnectionPresentation.HasSnapshot(new(true,"ready","ok",null,ok)),"negative and empty command replies cannot signal startup");
        Check(AgentClient.GetResponseTimeout("ping")<=TimeSpan.FromSeconds(1),"handshake response bounded");
        Check(ConnectionPresentation.PrerequisiteMessage("Privileges").Contains("администратора") &&
            ConnectionPresentation.PrerequisiteMessage("FOG Engine").Contains("FOG.Engine.exe") &&
            ConnectionPresentation.PrerequisiteMessage("FOG Agent").Contains("FOG.Agent.exe"),
            "privilege and missing runtime errors are distinguishable");
        var rejected=presentation.CommandFailed();
        Check(rejected.Status=="needsAttention" && presentation.Present(null)==rejected &&
            presentation.Present(shot with {Connectivity=null})==rejected,
            "an idle heartbeat or missing response cannot hide a rejected command");
        Check(presentation.Present(ok).Status=="ready","healthy response clears the error without a UI restart");
        presentation.CommandFailed();
        presentation.Reset();
        Check(presentation.Present(null).Status=="starting","explicit retry releases the previous command failure");
    }

    // Both endpoints are real. Only the transport and the health probes belong to the isolated fixture.
    private static async Task StartupChannel(EngineSupervisor supervisor, IOptions<AgentOptions> options,
        Process stand,CancellationToken cancel)
    {
        const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
        const string tokenKey="FOG_PRIME_SESSION_TOKEN",pipeKey="FOG_PRIME_PIPE_NAME";
        if (Environment.GetEnvironmentVariable(tokenKey)!=null || Environment.GetEnvironmentVariable(pipeKey)!=null
            || string.IsNullOrEmpty(options.Value.StandDirectory))
            throw new InvalidOperationException("Run the startup fixture outside a user session.");
        var client=new AgentClient();
        using var owner=Process.GetCurrentProcess();
        typeof(AgentClient).GetField("_spawnedAgent",fields)!.SetValue(client,owner);
        string Field(string name)=>(string)typeof(AgentClient).GetField(name,fields)!.GetValue(client)!;
        var store=new AgentStateStore(options);
        AgentPipeServer server;
        try
        {
            Environment.SetEnvironmentVariable(tokenKey,Field("_sessionToken"));
            Environment.SetEnvironmentVariable(pipeKey,Field("_pipeName"));
            server=new AgentPipeServer(supervisor,store,null!,NullLogger<AgentPipeServer>.Instance);
        }
        finally
        {
            Environment.SetEnvironmentVariable(tokenKey,null);
            Environment.SetEnvironmentVariable(pipeKey,null);
        }
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(6));
        var worker=server.RunAsync(limit.Token);
        try
        {
            int pid=stand.Id;
            var ping=await client.SendAsync("ping",limit.Token);
            Check(ping is {Ok:true,Message:"pong"},"session-specific local channel confirms Agent identity and ping");
            var start=await client.SendAsync("start",limit.Token);
            Check(ConnectionPresentation.HasSnapshot(start) && start.Snapshot is {EngineRunning:true,ConnectionHealthy:true}
                && new ConnectionPresentation().Present(start.Snapshot).Status=="ready",
                "start exits diagnostics after a healthy stand response");
            var status=await client.SendAsync("status",limit.Token);
            Check(status is {Ok:true,Snapshot.Connectivity.Context:"home",Snapshot.EngineRunning:true} &&
                File.Exists(Path.Combine(options.Value.StandDirectory,"state.json")) && !stand.HasExited && stand.Id==pid,
                "readback keeps same stand PID and writes only the isolated state");
        }
        finally
        {
            limit.Cancel();
            await worker.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    internal static async Task<int> NativeStartup()
    {
        // This fixture must never launch a driver or use the installed application directory.
        var root=Path.GetFullPath(AppContext.BaseDirectory);
        if(!root.EndsWith(@"\qa\startup-stand\",StringComparison.OrdinalIgnoreCase) ||
            ExperimentalEngineControl.OptedIn) throw new InvalidOperationException("Run in qa/startup-stand only");
        using var identity=WindowsIdentity.GetCurrent();
        if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Console.WriteLine("SKIP native host requires elevation (740); no engine or driver started.");
            return 77;
        }
        var folder=Directory.CreateTempSubdirectory("FOG-481-session-");
        var options=Options.Create(new AgentOptions { StandDirectory=folder.FullName });
        using var limit=new CancellationTokenSource(15000);
        var ct=limit.Token;
        using var verifier=new RuntimeIntegrityVerifier(options);
        await verifier.VerifyAsync(ct);
        var catalog=new ProfileCatalog(options);
        var signals=new Adapters { Access=AccessContext.NoLink };
        var detector=new ExternalTunnelDetector(signals);
        var lease=new EngineSessionLeaseStore(Path.Combine(folder.FullName,"lease"),RandomNumberGenerator.GetBytes(32),
            NullLogger<EngineSessionLeaseStore>.Instance);
        var http=new Handler(Reply);
        int gateways=0;
        using var checker=new ConnectionHealthChecker(http,(_,_,_,_)=>{
            ++gateways;
            return Task.FromResult(new ConnectionHealthChecker.ProbeAttempt(true,12,"stand"));
        },resolve:(_,_)=>Task.FromResult<IPAddress[]>([IPAddress.Loopback]));
        // A missing lease cannot reach profile startup: the driver manager is deliberately absent.
        var supervisor=new EngineSupervisor(options,verifier,catalog,checker,new CompatibilityGuard(signals),detector,
            new DriverConflictBackoff(),new ProfileRotation(),new PreferredProfileStore(options,NullLogger<PreferredProfileStore>.Instance),
            null!,lease,NullLogger<EngineSupervisor>.Instance);
        var path=Path.Combine(root,"runtime","FOG.Engine.exe");
        var child=new ProcessStartInfo(path){WorkingDirectory=Path.GetDirectoryName(path)!,UseShellExecute=false,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
        child.ArgumentList.Add("--fog-targeted-control-host-check");
        using var engine=Process.Start(child) ?? throw new IOException("Fixture missing");
        try
        {
            var id=engine.Id;
            var offline=await supervisor.StartBestAsync(ct);
            Check(!offline.EngineRunning && offline.Connectivity?.Status=="offline" && gateways==0,"offline start does not launch or probe");
            lease.Save(engine,catalog.All[0].Id,path);
            Check(lease.TryLoad()?.ProcessId==id,"isolated engine lease signed and verified");
            signals.Access=AccessContext.Home;
            supervisor.NotifyNetworkChanged();
            var adopted=await supervisor.ReconcileCompatibilityAsync(ct);
            Check(adopted.EngineRunning && adopted.ActiveProfile==catalog.All[0].Id && !engine.HasExited,
                "home selects trusted profile and adopts driver-free native fixture");
            var ready=await supervisor.RecoverIfNeededAsync(ct);
            Check(ready.EngineRunning && ready.ConnectionHealthy && ready.Connectivity?.Context=="home" &&
                new ConnectionPresentation().Present(ready).Status=="ready" && gateways==1 && http.Calls==3,
                "recovery changes UI to ready on four fixture successes");
            var store=new AgentStateStore(options);
            await store.SaveAsync(ready,ct);
            Check(File.Exists(Path.Combine(folder.FullName,"state.json")) && !engine.HasExited && engine.Id==id,
                "same native fixture PID after state publication");
            Console.WriteLine($"STARTUP481 pass={passed} fail=0");
            return 0;
        }
        finally
        {
            engine.StandardInput.Close();
            try { await engine.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
            catch(TimeoutException) { if(!engine.HasExited) engine.Kill(); await engine.WaitForExitAsync(); }
            foreach(var file in folder.GetFiles()) file.Delete();
            folder.Delete();
        }
    }
}
