#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using FOG.Protocol;

namespace FOG.Agent;

internal enum AccessContext { Home, NoLink, NoRoute, Tunnel, Proxy, Managed, Ambiguous, Unknown }

internal sealed class ConnectivityTracker
{
    private static readonly (string Probe, string Service)[] Known = {
        ("gateway","gateway"), ("discord.com","api"), ("cdn.discordapp.com","cdn"),
        ("www.youtube.com","youtube"), ("dns","dns"), ("discord-client","client"), ("discord-voice","voice")
    };
    private readonly Dictionary<string,(int Count,DateTimeOffset First,DateTimeOffset Last)> _failures = new();
    private AccessContext? _context;
    private int _outages;
    public ConnectivityReport? Current { get; private set; }

    internal static string Stage(string? code) => code switch
    {
        "dns" or "dns-missing" or "dns-timeout" or "dns-refused" or "tcp" or "tls" or "tls-rejected" or "certificate" or
        "http" or "response" or "gateway" or "timeout" or "redirect" or "forbidden" or "method" or
        "rate-limit" or "server" or "auth" or "retry-later" or "offline" or "ok" => code,
        _ => "unknown"
    };

    internal static bool IsPathFailure(ProbeResult result) =>
        !result.Ok && result.FailureStage is "gateway" or "tcp" or "timeout" or "tls";

    internal void ResetDelay() => _outages=0;

    internal void Reset()
    {
        Current = null;
        _context = null;
        _outages = 0;
        _failures.Clear();
    }

    private int Series(string name, bool success, DateTimeOffset now)
    {
        if (success) { _failures.Remove(name); return 0; }
        if (!_failures.TryGetValue(name,out var streak) || now < streak.Last ||
            now-streak.Last > TimeSpan.FromMinutes(5))
            streak = (1,now,now);
        else if (now-streak.Last >= TimeSpan.FromSeconds(5))
            streak = (Math.Min(61,streak.Count+1),streak.First,now);
        _failures[name] = streak;
        return streak.Count;
    }

    internal ConnectivityReport Observe(IReadOnlyList<ProbeResult> batch, AccessContext context, DateTimeOffset now)
    {
        if (_context != context || Current?.MeasuredAt > now) Reset();
        _context = context;
        var rows = new List<ServiceHealth>(Known.Length);
        foreach (var (probe,service) in Known)
        {
            var value = batch.FirstOrDefault(x=>x.Name==probe);
            bool client = service is "client" or "voice";
            if (value is null)
            {
                _failures.Remove(probe);
                if (client || service=="dns") continue;
                rows.Add(new(service,"unknown","unknown",0,0,"probe"));
                continue;
            }
            int series = value.FailureStage=="retry-later" ? 0 : Series(probe,value.Ok,now);
            string state = value.Ok ? (value.Attempts>1 ? "retry-ok" : "ok")
                                    : series>=3 ? "persistent" : "failed";
            rows.Add(new(service,state,value.Ok && value.Attempts<=1 ? "ok" : Stage(value.FailureStage),
                Math.Clamp(value.Attempts,0,2),series,client ? "client" : "probe")
                { Family=value.Family is "ipv4" or "ipv6" ? value.Family : null });
        }
        bool Ok(ServiceHealth x) => x.Status is "ok" or "retry-ok";
        bool usable = rows.Any(r=>r.Service!="dns" && Ok(r));
        bool complete = rows.All(r=>r.Status!="unknown");
        bool responded = rows.Any(x=>x.Stage is "auth" or "forbidden" or "rate-limit" or "server" or
            "method" or "redirect" or "response" or "http" or "retry-later");
        string status = rows.All(Ok) ? "healthy" : usable ? "partial" :
            context is AccessContext.NoLink or AccessContext.NoRoute ? "offline" :
            !complete ? "unknown" : responded ? "partial" : "unreachable";
        string reason = status switch {
            "healthy"=>"ok",
            "offline"=>context==AccessContext.NoLink ? "no-link" : "no-route",
            "unreachable"=>"no-service-response",
            "unknown"=>"incomplete",
            _=>rows.First(x=>!Ok(x)).Service
        };
        _outages = status is "offline" or "unreachable" ? Math.Min(5,_outages+1) : 0;
        return Current = new(status,reason,now,rows.ToArray(),context.ToString().ToLowerInvariant());
    }

    internal TimeSpan Interval(TimeSpan normal, string state, double jitter)
    {
        if (state=="degraded" && Current is { Status:"partial", Context:"home" } partial)
        {
            int streak = partial.Components.Where(x=>x.Service is "gateway" or "youtube" or "api" or "cdn")
                .Select(x=>x.Series).DefaultIfEmpty().Max();
            var minimum = TimeSpan.FromSeconds(streak >= 6 ? 60 : streak >= 3 ? 30 : 0);
            return normal < minimum ? minimum : normal;
        }
        if (state!="degraded" || _outages==0) return normal;
        int seconds = _outages switch {1=>15, 2=>30, 3=>60, 4=>120, _=>300};
        return TimeSpan.FromSeconds(Math.Min(300,seconds*(1+Math.Clamp(jitter,-0.05,0.05))));
    }
}
