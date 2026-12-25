using FOG.Agent;
using FOG.Protocol;
using FOG.WebView2;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static partial class Home47
{
    private sealed class Adapters : INetworkAdapterSource,ICompatibilitySignalSource,ICounterSource
    {
        internal int CounterReads;
        internal long Errors;
        public AdapterCounters ReadCounters()
        {
            CounterReads++;
            return new("fixture",100,200,0,0,Errors,0,7,null);
        }
        public AccessContext Access=AccessContext.Home;
        public IReadOnlyCollection<string> GetActiveSignals()=>[];
        public IReadOnlyCollection<NetworkAdapterInfo> GetAdapters()
        {
            var adapter=new NetworkAdapterInfo("stand-ethernet","stand",NetworkInterfaceType.Ethernet,
                OperationalStatus.Up,"id","signature",Access==AccessContext.Unknown ? null : Access!=AccessContext.NoRoute);
            return Access switch
            {
                AccessContext.NoLink => [],
                AccessContext.Tunnel => [adapter,adapter with {Name="vpn-private-test",Type=NetworkInterfaceType.Tunnel}],
                AccessContext.Ambiguous => [adapter,adapter with {Id="other"}],
                _ => [adapter]
            };
        }
    }

    private static async Task Supervisor()
    {
        var folder=Directory.CreateTempSubdirectory("FOG-47-stand-");
        var options=Options.Create(new AgentOptions {StandDirectory=folder.FullName});
        var signals=new Adapters();
        var detector=new ExternalTunnelDetector(signals);
        var backoff=new DriverConflictBackoff();
        var catalog=new ProfileCatalog(options);
        using var verifier=new RuntimeIntegrityVerifier(options);
        var http=new Handler(Reply);
        int requests=0;
        bool gateway=false;
        TaskCompletionSource? started=null,hold=null;
        using var checker=new ConnectionHealthChecker(http,async (host,port,token,timeout)=>{
            requests++;
            started?.TrySetResult();
            if (hold!=null) await hold.Task.WaitAsync(token);
            return new(gateway,30,"fixture.private",gateway?null:"tcp");
        },resolve:(_,_)=>Task.FromResult<IPAddress[]>([IPAddress.Loopback]));
        // No real process manager / driver in this fixture. A call to either is a test failure.
        var supervisor=new EngineSupervisor(options,verifier,catalog,checker,new CompatibilityGuard(signals),
            detector,backoff,new ProfileRotation(),new PreferredProfileStore(options,NullLogger<PreferredProfileStore>.Instance),
            null!,new EngineSessionLeaseStore(Path.Combine(folder.FullName,"lease"),null,NullLogger<EngineSessionLeaseStore>.Instance),
            NullLogger<EngineSupervisor>.Instance) { ProbeDeadline=TimeSpan.FromMilliseconds(600) };
        const BindingFlags privateFields=BindingFlags.Instance|BindingFlags.NonPublic;
        void Set(string name,object? value)=>typeof(EngineSupervisor).GetField(name,privateFields)!.SetValue(supervisor,value);
        object? Read(string name)=>typeof(EngineSupervisor).GetField(name,privateFields)!.GetValue(supervisor);
        var fingerprint=(Lazy<string>)Read("_catalogHash")!;
        Check(fingerprint.Value==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(catalog.All)))) &&
            ReferenceEquals(fingerprint.Value,fingerprint.Value),"cached profile fingerprint preserves .47 keys");
        using var timeout=new CancellationTokenSource(15000);
        var ct=timeout.Token;
        var start=new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("stand47");
        using var stand=Process.Start(start)!;
        try
        {
            signals.Access=AccessContext.NoLink;
            var offline=await supervisor.StartBestAsync(ct);
            Check(!offline.EngineRunning && offline.Connectivity?.Status=="offline" && requests==0,"no link waits without launch");
            signals.Access=AccessContext.Tunnel;
            supervisor.NotifyNetworkChanged();
            var vpn=await supervisor.RecoverIfNeededAsync(ct);
            Check(!vpn.EngineRunning && vpn.TransportMode=="direct" && vpn.Connectivity is {Status:"partial",Context:"tunnel"} &&
                !JsonSerializer.Serialize(vpn).Contains("private"),"failed VPN probes never start Engine; wire snapshot is redacted");
            gateway=true;
            var direct=await supervisor.RecoverIfNeededAsync(ct);
            Check(direct.ConnectionHealthy && new ConnectionPresentation().Present(direct).Status=="vpnReady" &&
                !folder.EnumerateFiles().Any(),"VPN result separate and no preference saved");
            signals.Access=AccessContext.Home;
            supervisor.NotifyNetworkChanged();
            var profile=catalog.All[0];
            var kind=typeof(EngineSupervisor).GetNestedType("EngineInstance",BindingFlags.NonPublic)!;
            Set("_engine",Activator.CreateInstance(kind,stand,profile.Id,DateTimeOffset.UtcNow));
            Set("_activeProfile",profile);
            Set("_startupQualificationPending",true);
            gateway=false;
            int pid=stand.Id;
            var first=await supervisor.RecoverIfNeededAsync(ct);
            var second=await supervisor.RecoverIfNeededAsync(ct);
            Check(first.Connectivity?.Status=="partial" && second.State=="degraded" &&
                stand.Id==pid && !stand.HasExited && second.EngineRunning && Read("_rememberedProfileId")==null,
                "two startup failures retain the fixture process without learning");
            gateway=true;
            started=new(TaskCreationOptions.RunContinuationsAsynchronously);
            hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
            int before=requests;
            var automatic=supervisor.RecoverIfNeededAsync(ct);
            await started.Task.WaitAsync(ct);
            var manual=supervisor.RefreshHealthAsync(ct);
            var manual2=supervisor.RefreshHealthAsync(ct);
            hold.SetResult();
            var group=await Task.WhenAll(automatic,manual,manual2);
            Check(group.All(s=>s.ConnectionHealthy) && requests==before+1 && group.Select(x=>x.Connectivity?.MeasuredAt).Distinct().Count()==1,
                "manual clicks join running automatic batch");
            var snapshot=ManualNetworkCheck.FromSnapshot(group[1]);
            Check(snapshot.Discord.Ok && snapshot.YouTube.Ok && snapshot.Report?.Status=="healthy","manual result reflects Agent, no parallel UI transport");
            Check((string?)Read("_rememberedProfileId")==profile.Id,"fresh clean result saved");
            var reads=signals.CounterReads;
            async Task<AgentSnapshot> Fault(long count)
            {
                signals.Errors=count;
                await Task.Delay(25,ct);
                return await supervisor.RecoverIfNeededAsync(ct);
            }
            var single=await Fault(1);
            var repeated=await Fault(2);
            Check(single.Stability is { Guarded:false, RxErrors:1 } &&
                repeated.Stability is { Guarded:true, RxErrors:1 } && repeated.ConnectionHealthy &&
                stand.Id==pid && !stand.HasExited && !await supervisor.RunPendingTrialAsync(ct),
                "repeated adapter errors pause changes without losing working PID or service");
            Check((await Fault(2)).Stability?.Guarded==true && (await Fault(2)).Stability?.Guarded==false &&
                signals.CounterReads==reads+4,"supervisor samples once per existing batch, resumes after two clean intervals");
            started=new(TaskCreationOptions.RunContinuationsAsynchronously);
            hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var stale=supervisor.RecoverIfNeededAsync(ct);
            await started.Task.WaitAsync(ct);
            supervisor.NotifyNetworkChanged();
            var outdated=await stale;
            Check(outdated.Connectivity==null && !outdated.ConnectionHealthy && outdated.Probes.Count==0,"interrupted batch cannot publish stale success");
            started=hold=null;
            signals.Access=AccessContext.Tunnel;
            supervisor.NotifyNetworkChanged();
            var onVpn=await supervisor.RecoverIfNeededAsync(ct);
            Check(onVpn.Stability==null && signals.CounterReads==reads+4,"no host sampling on tunnel or superseded check");
            hold=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var hung=await supervisor.RecoverIfNeededAsync(ct);
            Check(hung.EngineRunning && !hung.ConnectionHealthy && hung.Connectivity==null && stand.Id==pid && !stand.HasExited,
                "deadline rejects hung batch without restarting engine");
            hold=null;
            Check(onVpn.Connectivity?.Context=="tunnel" && onVpn.EngineRunning && stand.Id==pid && !stand.HasExited,
                "adding VPN preserves an existing process");
            before=requests;
            signals.Access=AccessContext.Ambiguous;
            supervisor.NotifyNetworkChanged();
            var multipath=await supervisor.RecoverIfNeededAsync(ct);
            Check(multipath.Connectivity?.Context=="ambiguous" && requests==before && !stand.HasExited,
                "multiple routes neither probe nor modify the running process");
            signals.Access=AccessContext.Home;
            supervisor.NotifyNetworkChanged();
            var fresh=await supervisor.RefreshHealthAsync(ct);
            var reuse=await supervisor.RecoverIfNeededAsync(ct);
            Check(requests==before+1 && fresh.ConnectionHealthy && reuse.ConnectionHealthy &&
                Read("_rememberedProfileId")==null && !await supervisor.RunPendingTrialAsync(ct),
                "manual recheck wakes scheduler, no learning or duplicate batch");
            await StartupChannel(supervisor,options,stand,ct);
            stand.StandardInput.Close();
            await stand.WaitForExitAsync(ct);
            backoff.RecordFailure(DateTimeOffset.UtcNow);
            var exited=await supervisor.RecoverIfNeededAsync(ct);
            Check(exited.State=="recovering" && !exited.EngineRunning && !exited.ConnectionHealthy &&
                exited.Connectivity==null,"real fixture exit enters process recovery despite recent manual check");
        }
        finally
        {
            hold?.TrySetResult();
            if (!stand.HasExited)
            {
                stand.StandardInput.Close();
                await stand.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
            foreach(var file in folder.GetFiles()) file.Delete();
            folder.Delete();
        }
    }
}
