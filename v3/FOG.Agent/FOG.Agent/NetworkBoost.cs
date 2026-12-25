#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using FOG.Protocol;

namespace FOG.Agent;

// One window per existing health check. No traffic is generated to estimate line capacity.
internal sealed class NetworkBoost
{
    private readonly Queue<(int Gateway,int Youtube)> _idle=new();
    private int _loaded;
    private long _lastIdle;

    internal void Reset()
    {
        _idle.Clear();
        _loaded=0;
        _lastIdle=0;
    }

    private static int? Rate(long? start,long? end,int ms)
    {
        if (start is not >=0 || end is not >=0 || end<start) return null;
        double kbps=8d*(end.Value-start.Value)/ms;
        return kbps>int.MaxValue ? null : (int)kbps;
    }

    internal BoostSample? Observe(AdapterCounters? a,AdapterCounters? b,int? elapsed,
        IReadOnlyList<ProbeResult> batch,long tick)
    {
        if(a==null || b==null || a.Id!=b.Id || elapsed is not (>=1000 and <=330000) ||
            Rate(a.BytesIn,b.BytesIn,elapsed.Value) is not int down ||
            Rate(a.BytesOut,b.BytesOut,elapsed.Value) is not int up)
        {
            Reset();
            return null;
        }
        if(_idle.Count>0 && (tick<_lastIdle || tick-_lastIdle>1800000)) Reset();
        int? Latency(string name)=>batch.FirstOrDefault(p=>p.Name==name) is
            {Ok:true,Attempts:1,LatencyMs:>=0 and <=120000} p ? p.LatencyMs : null;
        int? g=Latency("gateway"),y=Latency("www.youtube.com");
        bool quiet=down<512 && up<128;
        bool busy=down>=2000 || up>=512;
        if (quiet && g.HasValue && y.HasValue)
        {
            if (_idle.Count>=12) _idle.Dequeue();
            _idle.Enqueue((g.Value,y.Value));
            _lastIdle=tick;
        }
        int? over=null;
        if(_idle.Count>=3 && g.HasValue && y.HasValue)
        {
            var mid=(_idle.Count-1)/2;
            int dg=g.Value-_idle.Select(x=>x.Gateway).Order().ElementAt(mid);
            int dy=y.Value-_idle.Select(x=>x.Youtube).Order().ElementAt(mid);
            over=Math.Max(0,Math.Min(dg,dy));
        }
        // Both independently timed services must slow down, in two successive busy windows.
        _loaded=busy && over>=60 ? Math.Min(2,_loaded+1) : 0;
        var state=over==null ? "insufficient" : _loaded>=2 ? "pressure" :
            _loaded==1 ? "watch" : busy ? "busy" : quiet ? "idle" : "normal";
        int? link=b.LinkBps is >0 and <=1000000000000 ? (int)(b.LinkBps/1000000) : null;
        return new(down,up,link,over,state);
    }
}
