#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FOG.Protocol;

namespace FOG.Agent;

// A score can only rank candidates supplied by the trusted catalog. No profile text is read from disk.
internal sealed class ProfileStability(string directory)
{
    private sealed record Mark(string Key, long At, int Gateway, int Youtube);
    private readonly string _path = Path.Combine(directory,"stability-v1.json");
    private readonly List<Mark> _marks = new();
    private bool _loaded;
    private const int Lifetime = 7 * 86400;
    private static string Key(string scope,string id) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope+"\n"+id)));

    private void Load(long now)
    {
        if (!_loaded)
        {
            _loaded = true;
            try
            {
                if (File.Exists(_path) && !File.GetAttributes(_path).HasFlag(FileAttributes.ReparsePoint))
                {
                    using var stream=File.OpenRead(_path);
                    if (stream.Length <= 32768 && JsonSerializer.Deserialize<Mark[]>(stream) is {Length: <= 192} items)
                        _marks.AddRange(items.Where(m=>m is { Key.Length:64, Gateway:>=0 and <=100, Youtube:>=0 and <=100 }
                            && m.Key.All(Uri.IsHexDigit)));
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { }
        }
        _marks.RemoveAll(m=>m.At>now || m.At<now-Lifetime);
    }

    private static int Grade(ProbeResult result,int? variation) =>
        !result.Ok ? 0 : result.Attempts!=1 ? 50 : result.LatencyMs>=1500 || variation>=250 ? 75 : 100;

    internal void Record(string scope,string profile,IReadOnlyList<ProbeResult> batch,long now,
        StabilitySample? sample)
    {
        if (sample?.Guarded==true) return;
        ProbeResult? Get(string name)=>batch.FirstOrDefault(x=>x.Name==name);
        if (Get("dns") is not {Ok:true,Attempts:1} || Get("discord.com") is not {Ok:true,Attempts:1} ||
            Get("cdn.discordapp.com") is not {Ok:true,Attempts:1} ||
            Get("gateway") is not {} gateway || Get("www.youtube.com") is not {} youtube ||
            !gateway.Ok && (!youtube.Ok || Get("discord-client")?.Ok==true || !ConnectivityTracker.IsPathFailure(gateway)) ||
            !youtube.Ok && !ConnectivityTracker.IsPathFailure(youtube)) return;
        Load(now);
        var key=Key(scope,profile);
        var previous=_marks.Where(m=>m.Key==key).OrderBy(m=>m.At).ToArray();
        if (previous.Length>0 && now-previous[^1].At<10) return;
        var mark=new Mark(key,now,Grade(gateway,sample?.GatewayVariationMs),Grade(youtube,sample?.YoutubeVariationMs));
        if (previous.Length>=12 && now-previous[^1].At<3600 &&
            previous.All(m=>m.Gateway==mark.Gateway && m.Youtube==mark.Youtube)) return;
        foreach(var old in previous.Take(previous.Length-11)) _marks.Remove(old);
        if (_marks.Count>=192) _marks.Remove(_marks.MinBy(m=>m.At)!);
        _marks.Add(mark);
        var tmp=_path+"."+Path.GetRandomFileName();
        bool created=false;
        try
        {
            Directory.CreateDirectory(directory);
            using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                JsonSerializer.Serialize(file,_marks);
            }
            File.Move(tmp,_path,true);
            created=false;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        finally
        {
            if(created) try { File.Delete(tmp); } catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        }
    }

    internal int Score(string scope,string profile,string service,long now)
    {
        Load(now);
        var key=Key(scope,profile);
        var recent=_marks.Where(m=>m.Key==key).OrderByDescending(m=>m.At).Take(12).ToArray();
        if (recent.Length<3) return 70;
        return (int)recent.Average(m=>service=="gateway" ?
            (3*m.Gateway+m.Youtube)/4 : (3*m.Youtube+m.Gateway)/4);
    }
}
