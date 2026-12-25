#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FOG.Protocol;

namespace FOG.Agent;

internal sealed class AdaptiveCore(string directory)
{
    internal sealed record Point(long At, int Ms, int Attempts, int Failed, string Stage);
    internal sealed record Series(string Key, string Service, List<Point> Samples)
    {
        public int MeanMs => (int)Samples.Average(x => x.Ms);
        public int VariationMs => Samples.Count < 2 ? 0 :
            (int)Samples.Zip(Samples.Skip(1), (a,b) => Math.Abs(b.Ms-a.Ms)).Average();
        public double FailedAttemptPercent => Math.Round(100d * Samples.Sum(x=>x.Failed) / Samples.Sum(x=>x.Attempts),1);
        public bool Available => Samples[^1].Failed < Samples[^1].Attempts;
    }

    private const int Window = 20;
    private const int Networks = 8;
    private readonly string _file = Path.Combine(directory, "adaptive-quality.json");
    private readonly List<Series> _data = new();
    private string? _current;
    private int _stable, _down;
    private bool _loaded, _dirty;
    private long _nextWrite;
    private const long Lifetime = 7 * 86400;

    private static bool ValidKey(string key) => key is { Length: 64 } && key.All(Uri.IsHexDigit);
    private static string? Service(string name) => name switch
    {
        "gateway" => "gateway",
        "discord.com" => "discord",
        "cdn.discordapp.com" => "cdn",
        "www.youtube.com" => "youtube",
        "dns" => "dns",
        _ => null
    };
    private static string Stage(string? stage) => stage switch
    {
        "http" or "dns" or "tcp" or "tls" or "response" or "gateway" or "timeout" or "ok" => stage,
        _ => "unknown"
    };

    internal void Reset()
    {
        _current = null;
        _stable = _down = 0;
    }

    internal void Observe(string key, IReadOnlyList<ProbeResult> batch, long now)
    {
        if (!ValidKey(key) || batch.Count == 0) { Reset(); return; }
        if (!_loaded) Load(now);
        if (_current != key) { Reset(); _current = key; }
        bool stable = true, failed = false;
        int seen = 0;
        foreach (var result in batch)
        {
            var service = Service(result.Name);
            if (service == null) continue;
            if (!result.Ok && !HttpProbePolicy.Retryable(result.FailureStage))
            {
                stable = false;
                continue;
            }
            seen |= service switch { "gateway" => 1, "discord" => 2, "cdn" => 4, "youtube" => 8, _ => 0 };
            var series = _data.Find(s => s.Key == key && s.Service == service);
            if (series == null) { series = new Series(key,service,new()); _data.Add(series); }
            var points = series.Samples;
            points.RemoveAll(p=>p.At < now - Lifetime || p.At > now);
            int attempts = Math.Clamp(result.Attempts,1,2);
            int failures = attempts - (result.Ok ? 1 : 0);
            int ms = Math.Clamp(result.LatencyMs,0,120000);
            bool spike = points.Count >= 3 && ms > Math.Max(250,series.MeanMs * 2 + series.VariationMs);
            points.Add(new(now,ms,attempts,failures,failures == 0 ? "ok" : Stage(result.FailureStage)));
            if (points.Count > Window) points.RemoveAt(0);
            failed |= !result.Ok;
            stable &= failures == 0 && !spike && ms < 1500 && series.FailedAttemptPercent <= 10;
            _dirty = true;
        }

        // A partial sample cannot establish a healthy session.
        _stable = seen == 15 && stable ? Math.Min(10,_stable+1) : 0;
        _down = failed ? Math.Min(8,_down+1) : 0;
        _data.RemoveAll(s=>s.Samples[^1].At < now - Lifetime);
        while (_data.Select(s=>s.Key).Distinct().Count() > Networks)
        {
            var oldest = _data.Where(s=>s.Key!=key).GroupBy(s=>s.Key)
                .MinBy(g=>g.Max(s=>s.Samples[^1].At))!.Key;
            _data.RemoveAll(s=>s.Key==oldest);
        }
        if (_nextWrite == 0 || Environment.TickCount64 >= _nextWrite) Flush();
    }

    internal TimeSpan Interval(string mode,string state)
    {
        if (mode == "engine" && state == "ready" && _stable >= 5)
            return TimeSpan.FromSeconds(_stable >= 10 ? 120 : 90);
        if (mode == "engine" && state == "degraded" && _down >= 4)
            return TimeSpan.FromSeconds(_down >= 8 ? 40 : 20);
        return TransportPolicy.GetHealthInterval(mode,state);
    }

    private static bool StorageError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException;

    private void Load(long now)
    {
        _loaded = true;
        try
        {
            if (!File.Exists(_file)) return;
            using var stream = File.OpenRead(_file);
            if (stream.Length > 196608) return;
            var saved = JsonSerializer.Deserialize<List<Series>>(stream);
            if (saved == null || saved.Count > Networks * 5) return;
            foreach (var s in saved)
            {
                if (s == null || !ValidKey(s.Key) ||
                    s.Service is not ("gateway" or "discord" or "cdn" or "youtube" or "dns") ||
                    s.Samples is not {Count: >0 and <=Window} ||
                    s.Samples.Any(p=>p == null || p.At < now-Lifetime || p.At > now ||
                        p.Ms is <0 or >120000 || p.Attempts is <1 or >2 ||
                        p.Failed < 0 || p.Failed > p.Attempts || Stage(p.Stage)!=p.Stage) ||
                    _data.Any(v=>v.Key==s.Key && v.Service==s.Service)) continue;
                _data.Add(s);
            }
        }
        catch (Exception ex) when (StorageError(ex)) { /* History is optional. */ }
    }

    internal void Flush()
    {
        if (!_dirty) return;
        _nextWrite = Environment.TickCount64 + 120000;
        string temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(stream,_data);
            File.Move(temp,_file,true);
            _dirty = false;
        }
        catch (Exception ex) when (StorageError(ex))
        {
            try { File.Delete(temp); } catch (Exception cleanup) when (StorageError(cleanup)) { }
        }
    }
}
