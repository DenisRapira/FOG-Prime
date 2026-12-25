#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FOG.Protocol;

namespace FOG.Agent;

internal sealed class ServiceLearning(string directory)
{
    internal sealed record Hint(string Scope,string Profile,string Service,long At);
    private readonly ProfileStability _quality = new(directory);
    private string FileName => Path.Combine(directory,"next-service-v1.json");
    private string? _key;
    private int _count;
    private long _first, _last;
    internal void Reset(){ _key=null; _count=0; }

    internal string? Observe(string scope,string profile,int pid,IReadOnlyList<ProbeResult> results,long now,
        StabilitySample? sample = null)
    {
        if (sample?.Guarded == true)
        {
            Reset();
            Clear(scope,profile);
            return null;
        }
        _quality.Record(scope,profile,results,now,sample);
        bool? Ok(string name)=>results.FirstOrDefault(x=>x.Name==name)?.Ok;
        var gateway=Ok("gateway");
        var youtube=Ok("www.youtube.com");
        if (Ok("dns")!=true || Ok("discord.com")!=true || Ok("cdn.discordapp.com")!=true ||
            gateway==null || youtube==null || gateway==youtube || gateway==false && Ok("discord-client")==true)
        {
            Reset();
            if(gateway==true && youtube==true) Clear(scope,profile);
            return null;
        }
        string service=gateway.Value ? "youtube" : "gateway";
        var failed = results.First(x => x.Name == (gateway.Value ? "www.youtube.com" : "gateway"));
        if (!ConnectivityTracker.IsPathFailure(failed) || results.Any(p => p.Ok && p.Attempts > 1))
        {
            Reset();
            return null;
        }
        var key=$"{scope}|{profile}|{pid}|{service}";
        if(_key!=key || now-_first>300 || now<_last)
        {
            _key=key; _count=0; _first=now;
        }
        if(_count>0 && now-_last<5) return null;
        _last=now;
        if(++_count!=3) return null;
        TrySave(new(scope,profile,service,now));
        return service;
    }

    private void TrySave(Hint hint)
    {
        var temp=FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            try {
                using(var writer=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    JsonSerializer.Serialize(writer,hint);
                File.Move(temp,FileName,true);
            } finally { File.Delete(temp); }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
    }

    private Hint? Read()
    {
        try {
            if(!File.Exists(FileName) || File.GetAttributes(FileName).HasFlag(FileAttributes.ReparsePoint)) return null;
            using var stream=File.OpenRead(FileName);
            return stream.Length<=2048 ? JsonSerializer.Deserialize<Hint>(stream) : null;
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){ return null; }
    }

    internal void Clear(string scope,string profile)
    {
        if(Read() is not {} item || item.Scope!=scope || item.Profile!=profile) return;
        try { File.Delete(FileName); } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
    }

    // Only reorder whole trusted profiles before a fresh start. Never accept native arguments from disk.
    internal IReadOnlyList<EngineProfile> Next(string scope,IReadOnlyList<EngineProfile> ordered,long now)
    {
        if(ordered.Count<2 || Read() is not {} hint || hint.Scope!=scope || hint.At<now-1800 ||
           hint.At>now || hint.Profile!=ordered[0].Id || hint.Service is not ("gateway" or "youtube")) return ordered;
        Clear(scope,hint.Profile);
        static string Block(EngineProfile p,string name)
        {
            var block=new List<string>();
            foreach(var arg in p.Arguments.Append("--new"))
            {
                if(arg!="--new"){block.Add(arg);continue;}
                if(block.Any(x=>x.StartsWith("--filter-tcp=",StringComparison.Ordinal) && x[13..].Split(',').Contains("443")) &&
                   block.Any(x=>x.StartsWith("--hostlist-domains=",StringComparison.Ordinal) &&
                       x[19..].Split(',').Any(domain => domain.Length>0 &&
                           (name.Equals(domain,StringComparison.OrdinalIgnoreCase) ||
                            name.EndsWith("."+domain,StringComparison.OrdinalIgnoreCase)))))
                    return string.Join('\n',block.Where(x=>!x.StartsWith("--hostlist-domains=",StringComparison.Ordinal)));
                block.Clear();
            }
            return "";
        }
        const string youtube="www.youtube.com", gateway="gateway.discord.gg";
        string target=hint.Service=="youtube"?youtube:gateway;
        string control=hint.Service=="youtube"?gateway:youtube;
        var original=Block(ordered[0],target);
        if(original=="")return ordered;
        var keep=Block(ordered[0],control);
        var alternate=ordered.Skip(1)
            .Where(p=>Block(p,target) is {Length:>0} block && block!=original)
            .Select(p=>(Profile:p,Score:_quality.Score(scope,p.Id,hint.Service,now)))
            .Where(x=>x.Score>=60)
            .OrderByDescending(x=>keep.Length>0 && Block(x.Profile,control)==keep)
            .ThenByDescending(x=>x.Score)
            .Select(x=>x.Profile)
            .FirstOrDefault();
        return alternate==null ? ordered : new[]{alternate}.Concat(ordered.Where(p=>p.Id!=alternate.Id)).ToArray();
    }
}
