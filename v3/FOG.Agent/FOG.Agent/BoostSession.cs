#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

internal sealed record BoostRequest(string Game,string Background,int UploadMbps)
{
    internal static BoostRequest? Parse(string[] args)
    {
        if(args is not ["--network-boost","session",var game,var app,var rate,"--confirm"] ||
            !int.TryParse(rate,NumberStyles.None,CultureInfo.InvariantCulture,out int mbps) ||
            mbps is <1 or >10000) return null;
        string? foreground=game switch {
            "discord"=>"Discord", "warframe"=>"Warframe.x64", "robrun"=>"RobRun", "cs2"=>"cs2", "dota2"=>"dota2", _=>null };
        string? background=app switch {
            "onedrive"=>"OneDrive","steam"=>"steam","qbittorrent"=>"qbittorrent", _=>null };
        return foreground!=null && background!=null ? new(foreground,background,mbps) : null;
    }
}

internal interface IBoostPolicies
{
    Task SetAsync(string id,BoostRequest request,bool enabled);
}

internal sealed class BoostSession(BoostRequest request, IBoostPolicies policies)
{
    private readonly string _id="FOG48-"+Guid.NewGuid().ToString("N");
    internal string Id=>_id;
    private bool _owned;
    internal async Task RunAsync(Func<CancellationToken,Task<bool?>> next,CancellationToken token)
    {
        try
        {
            while(!token.IsCancellationRequested)
            {
                bool? active=await next(token);
                if(active==null || token.IsCancellationRequested) break;
                if(active.Value==_owned) continue;
                // Even a partial failure creating the pair must enter cleanup.
                if (active.Value) _owned=true;
                await policies.SetAsync(_id,request,active.Value);
                _owned=active.Value;
            }
        }
        finally
        {
            if (_owned)
            {
                await policies.SetAsync(_id,request,false);
                _owned=false;
            }
        }
    }

    internal static bool? Pressure(JsonElement report,int uploadMbps)
    {
        if(!report.TryGetProperty("context",out var context) || context.GetString()!="home" ||
            !report.TryGetProperty("fresh",out var fresh) || fresh.ValueKind!=JsonValueKind.True ||
            !report.TryGetProperty("history",out var points) || points.GetArrayLength()==0) return null;
        var point=points[points.GetArrayLength()-1];
        if(!point.TryGetProperty("stability",out var stability) || stability.ValueKind!=JsonValueKind.Object ||
            !stability.TryGetProperty("boost",out var boost) || boost.ValueKind!=JsonValueKind.Object) return null;
        return boost.GetProperty("state").GetString()=="pressure" &&
            boost.GetProperty("upKbps").GetInt32() >= uploadMbps*750;
    }

    private static bool Running(string name)
    {
        var list=Process.GetProcessesByName(name);
        try { return list.Length>0; }
        finally { foreach(var proc in list) proc.Dispose(); }
    }

    private static Process? CurrentOwner()
    {
        string expected=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","FOG Prime.exe"));
        var candidates=Process.GetProcessesByName("FOG Prime");
        Process? owner=null;
        try
        {
            foreach(var candidate in candidates)
            {
                try
                {
                    if(string.Equals(candidate.MainModule?.FileName,expected,StringComparison.OrdinalIgnoreCase))
                    {
                        owner=candidate;
                        break;
                    }
                }
                catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            return owner;
        }
        finally { foreach(var proc in candidates) if(proc!=owner) proc.Dispose(); }
    }

    internal static async Task<int> CommandAsync(string[] args,TextWriter output)
    {
        if(args is ["--network-boost","inspect"])
        {
            var data=await ApplicationTraffic.InspectAsync(CancellationToken.None);
            await output.WriteLineAsync(JsonSerializer.Serialize(data));
            return 0;
        }
        if(BoostRequest.Parse(args) is not {} request) return 2;
        using var identity=WindowsIdentity.GetCurrent();
        if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 4;
        var detector=new ExternalTunnelDetector(new SystemNetworkAdapterSource());
        using var owner=CurrentOwner();
        if(owner==null || detector.Context()!=AccessContext.Home || !Running(request.Game)) return 5;
        string network=detector.GetNetworkIdentity();
        string path=Path.Combine(new AgentOptions().ResolveDataDirectory(),"state.json");
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(15));
        void Cancel(object? sender,ConsoleCancelEventArgs e) { e.Cancel=true; stop.Cancel(); }
        Console.CancelKeyPress+=Cancel;
        var session=new BoostSession(request,new WindowsBoostPolicies());
        bool first=true;
        try
        {
            await output.WriteLineAsync("Temporary policy prefix: "+session.Id);
            await session.RunAsync(async token=>
            {
                if(!first)
                {
                    using var poll=CancellationTokenSource.CreateLinkedTokenSource(token);
                    poll.CancelAfter(TimeSpan.FromSeconds(10));
                    try { await owner.WaitForExitAsync(poll.Token); return null; }
                    catch(OperationCanceledException) when(!token.IsCancellationRequested) { }
                }
                first=false;
                detector.Invalidate();
                if(detector.Context()!=AccessContext.Home || detector.GetNetworkIdentity()!=network ||
                    !Running(request.Game) || owner.HasExited) return null;
                using var buffer=new StringWriter();
                if(await HomeReport.RunAsync(["--home-report"],path,buffer)!=0) return null;
                using var doc=JsonDocument.Parse(buffer.ToString());
                var pressure=Pressure(doc.RootElement,request.UploadMbps);
                return pressure==true ? Running(request.Background) : pressure;
            },stop.Token);
            return 0;
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { return 0; }
        catch(Exception ex) when(ex is IOException or InvalidOperationException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or TimeoutException or JsonException)
        {
            await output.WriteLineAsync("QoS session failed. Verify ActiveStore for "+session.Id);
            return 6;
        }
        finally { Console.CancelKeyPress-=Cancel; }
    }
}

// Invoked only by the explicitly confirmed foreground command, never by the normal Agent.
internal sealed class WindowsBoostPolicies : IBoostPolicies
{
    internal const string Script="""
        $ErrorActionPreference='Stop'
        Import-Module NetQos
        $fg=$env:FOG48_ID+'-game'
        $bg=$env:FOG48_ID+'-background'
        $current=@(Get-NetQosPolicy -PolicyStore ActiveStore)
        if($env:FOG48_ON -eq '1'){
            if($current.Count -gt 0){throw 'Existing policies'}
            New-NetQosPolicy -Name $fg -AppPathNameMatchCondition $env:FOG48_FG -DSCPAction 34 -PolicyStore ActiveStore | Out-Null
            New-NetQosPolicy -Name $bg -AppPathNameMatchCondition $env:FOG48_BG -ThrottleRateActionBitsPerSecond ([uint64]$env:FOG48_RATE) -PolicyStore ActiveStore | Out-Null
            $installed=@(Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object Name -In @($fg,$bg))
            if($installed.Count -ne 2){throw 'Incomplete session'}
        }else{
            foreach($name in @($bg,$fg)){
                if($name -in $current.Name){
                    Remove-NetQosPolicy -Name $name -PolicyStore ActiveStore -Confirm:$false -ErrorAction Continue
                }
            }
            if(Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object Name -In @($fg,$bg)){throw 'Cleanup incomplete'}
        }
        """;

    public async Task SetAsync(string id,BoostRequest request,bool enabled)
    {
        string system=Environment.SystemDirectory;
        string ps=Path.Combine(system,"WindowsPowerShell","v1.0");
        var info=new ProcessStartInfo(Path.Combine(ps,"powershell.exe"))
        {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=system
        };
        info.Environment["PSModulePath"]=Path.Combine(ps,"Modules");
        info.Environment["FOG48_ID"]=id;
        info.Environment["FOG48_ON"]=enabled?"1":"0";
        info.Environment["FOG48_FG"]=request.Game+".exe";
        info.Environment["FOG48_BG"]=request.Background+".exe";
        info.Environment["FOG48_RATE"]=(request.UploadMbps*600000L).ToString(CultureInfo.InvariantCulture);
        foreach(var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",Script}) info.ArgumentList.Add(arg);
        using var child=Process.Start(info) ?? throw new IOException("QoS process unavailable");
        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
        catch(TimeoutException) { if(!child.HasExited) child.Kill(); throw; }
        if(child.ExitCode!=0) throw new IOException("QoS change was not confirmed");
    }
}
