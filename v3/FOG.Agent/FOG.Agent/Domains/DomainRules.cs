#nullable enable
using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FOG.Agent;

internal static class DomainName
{
    internal static string Parse(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 254 ||
            value.Any(c => c != '.' && c != '-' && !char.IsLetterOrDigit(c)))
            throw new ArgumentException("Expected a single DNS name.");
        if (value.EndsWith('.')) value = value[..^1];
        var idn = new IdnMapping { UseStd3AsciiRules = true };
        string ascii = idn.GetAscii(value).ToLowerInvariant();
        string[] labels = ascii.Split('.');
        if (ascii.Length > 253 || labels.Length < 2 || labels[^1].All(char.IsDigit) ||
            labels.Any(s => s.Length is 0 or > 63 || s[0]=='-' || s[^1]=='-') ||
            IPAddress.TryParse(ascii, out _) ||
            labels[^1] is "localhost" or "local" or "internal" or "arpa" or "onion" ||
            idn.GetAscii(idn.GetUnicode(ascii)) != ascii)
            throw new ArgumentException("Invalid domain.");
        return ascii;
    }

    internal static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

internal enum RouteMode { Resolver, Trial, Preferred, Restore }
internal enum WatchKind { None, Response, Latency }
internal enum FirstChoice { Primary, Standby }
internal enum AttemptStatus { None, Connected, Timeout, Refused, Unreachable, Fault }

internal sealed record RouteState
{
    public string Scope { get; init; } = "";
    public RouteMode Mode { get; init; }
    public WatchKind Watch { get; init; }
    public bool PrimaryConfirmed { get; init; }
    public int Evidence { get; init; }
    public long FirstAt { get; init; }
    public long LastAt { get; init; }
    public long ExpiresAt { get; init; }
    public long CooldownUntil { get; init; }
    public int ReferenceMs { get; init; }
}

internal sealed record Decision(long At, FirstChoice First, string Reason,
    AttemptStatus FirstResult, int FirstMs, AttemptStatus FallbackResult, int FallbackMs,
    string Action, RouteMode Next, string Verification);

internal sealed record SavedRule(string Domain, Guid Id, long Revision, RouteState State, Decision[] Recent);

// A single atomic file per rule. Never keep its lock over DNS, a dial or TLS.
internal sealed class DomainRules(string directory)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues:false) }
    };

    private string PathFor(string host) =>
        Path.Combine(directory, DomainName.Hash(DomainName.Parse(host)) + ".json");

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Rule links are not allowed.");
    }

    private FileStream Lock()
    {
        Directory.CreateDirectory(directory);
        RejectLink(directory);
        string path = Path.Combine(directory, "writer.lock");
        if (File.Exists(path)) RejectLink(path);
        for (int i=0;;i++)
        {
            try { return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
            catch (IOException) when (i < 20) { System.Threading.Thread.Sleep(5); }
        }
    }

    internal SavedRule? Read(string name)
    {
        string host = DomainName.Parse(name);
        string file = PathFor(host);
        if (!Directory.Exists(directory)) return null;
        RejectLink(directory);
        if (!File.Exists(file)) return null;
        RejectLink(file);
        using var stream = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if (stream.Length is 0 or > 32768) throw new InvalidDataException("Invalid rule length.");
        SavedRule? rule = JsonSerializer.Deserialize<SavedRule>(stream,Json);
        if (rule == null || rule.Domain != host || rule.Id == Guid.Empty || rule.Revision is <0 or long.MaxValue ||
            !ValidState(rule.State) || rule.Recent.Length!=Math.Min(rule.Revision,16) ||
            rule.Recent.Any(e=>e == null || e.FirstMs is <0 or >60000 || e.FallbackMs is <0 or >60000 ||
                e.Reason.Length>64 || e.Action.Length>64 || e.Verification.Length>32))
            throw new InvalidDataException("Rule integrity check failed.");
        return rule;
    }

    private static bool ValidState(RouteState state)
    {
        if (!Enum.IsDefined(state.Mode) || !Enum.IsDefined(state.Watch) ||
            state.ReferenceMs is <0 or >60000 || state.FirstAt<0 || state.LastAt<state.FirstAt ||
            state.ExpiresAt<state.LastAt || state.CooldownUntil<0 || state.CooldownUntil>state.ExpiresAt)
            return false;
        if (state.Scope=="") return state==new RouteState();
        if (state.Scope.Length!=64 || !state.Scope.All(Uri.IsHexDigit) ||
            (state.Mode!=RouteMode.Resolver || state.Evidence>0) && state.ReferenceMs==0) return false;
        return state.Mode switch
        {
            RouteMode.Resolver => state.Watch==WatchKind.None && state.Evidence is >=0 and <=2,
            RouteMode.Trial => state.Watch==WatchKind.None && state.Evidence==3,
            RouteMode.Preferred => state.Evidence==(state.Watch==WatchKind.None ? 0 : 1),
            RouteMode.Restore => state.Watch==WatchKind.None && state.Evidence==0 && state.PrimaryConfirmed,
            _ => false
        };
    }

    internal SavedRule[] List()
    {
        if (!Directory.Exists(directory)) return [];
        RejectLink(directory);
        var items=new List<SavedRule>();
        foreach(var file in Directory.EnumerateFiles(directory,"*.json").Take(32))
        {
            RejectLink(file);
            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(stream.Length is 0 or >32768) continue;
            try
            {
                var value=JsonSerializer.Deserialize<SavedRule>(stream,Json);
                if(value!=null && PathFor(value.Domain)==file && Read(value.Domain) is {} rule) items.Add(rule);
            }
            catch(Exception ex) when(ex is JsonException or InvalidDataException or ArgumentException) { }
        }
        return items.OrderBy(x=>x.Domain,StringComparer.Ordinal).ToArray();
    }

    internal SavedRule Add(string name)
    {
        string host = DomainName.Parse(name);
        using var handle=Lock();
        var existing = Read(host);
        if (existing != null) return existing;
        if (Directory.EnumerateFiles(directory,"*.json").Take(32).Count() >= 32)
            throw new InvalidOperationException("Rule limit reached.");
        var rule = new SavedRule(host, Guid.NewGuid(),0,new RouteState(),[]);
        Save(rule);
        return rule;
    }

    internal bool Remove(string name)
    {
        string file = PathFor(name);
        using var handle=Lock();
        if (!File.Exists(file)) return false;
        File.Delete(file);
        return true;
    }

    internal bool Complete(SavedRule expected, RouteState next, Decision entry)
    {
        using var handle=Lock();
        var rule = Read(expected.Domain);
        if (rule==null || rule.Id!=expected.Id || rule.Revision!=expected.Revision) return false;
        Save(rule with { Revision = rule.Revision+1, State=next, Recent=[..rule.Recent.TakeLast(15),entry] });
        return true;
    }

    private void Save(SavedRule rule)
    {
        string path = PathFor(rule.Domain);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(stream,rule,Json);
                stream.Flush(true);
            }
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }
}
