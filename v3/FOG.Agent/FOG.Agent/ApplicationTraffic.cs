#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

// On-demand only. Query existing ESTATS, never enable collection or persist endpoints.
internal static class ApplicationTraffic
{
    internal sealed record Totals(string App, int Connections, int Measured, long? OutKbps, long? InKbps);
    internal sealed record Flow(string Key, string App, long? Sent, long? Received);

    internal static IReadOnlyList<Totals> Compare(IEnumerable<Flow> before, IEnumerable<Flow> after,long ms)
    {
        if(ms<=0) return Array.Empty<Totals>();
        var old=before.ToDictionary(x=>x.Key,StringComparer.Ordinal);
        var results=new List<Totals>();
        foreach(var group in after.GroupBy(x=>x.App))
        {
            long tx=0,rx=0;
            int samples=0;
            foreach(var x in group)
            {
                if(!old.TryGetValue(x.Key,out var a) || a.App!=x.App ||
                    a.Sent is not >=0 || a.Received is not >=0 || x.Sent==null || x.Received==null ||
                    x.Sent<a.Sent || x.Received<a.Received) continue;
                samples++;
                tx+=x.Sent.Value-a.Sent.Value;
                rx+=x.Received.Value-a.Received.Value;
            }
            results.Add(new(group.Key,group.Count(),samples,samples==0?null:tx*8/ms,samples==0?null:rx*8/ms));
        }
        return results.OrderByDescending(x=>x.OutKbps+x.InKbps).ToArray();
    }

    internal static async Task<IReadOnlyList<Totals>> InspectAsync(CancellationToken token)
    {
        var before=Read();
        var clock=Stopwatch.StartNew();
        await Task.Delay(1500,token);
        var after=Read();
        return Compare(before,after,clock.ElapsedMilliseconds);
    }

    private static List<Flow> Read()
    {
        var rows=new List<Flow>();
        var names=new Dictionary<int,string>();
        foreach(bool v6 in new[]{false,true})
        {
            int length=0, family=v6?23:2;
            if(GetExtendedTcpTable(null,ref length,false,family,4,0)!=122 || length is <4 or >4194304) continue;
            var bytes=new byte[length];
            if(GetExtendedTcpTable(bytes,ref length,false,family,4,0)!=0) continue;
            // OWNER_PID adds one DWORD after MIB_TCPROW / MIB_TCP6ROW.
            int stride=v6?56:24;
            int count=Math.Min(BitConverter.ToInt32(bytes,0),(bytes.Length-4)/stride);
            for(int i=0;i<count && rows.Count<1024;i++)
            {
                int pos=4+i*stride;
                if(BitConverter.ToInt32(bytes,pos+(v6?48:0))!=5) continue;
                int pid=BitConverter.ToInt32(bytes,pos+stride-4);
                if(!names.TryGetValue(pid,out var name))
                {
                    try { using var proc=Process.GetProcessById(pid); name=proc.ProcessName; }
                    catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                    { continue; }
                    names[pid]=name;
                }
                var row=bytes.AsSpan(pos,stride-4).ToArray();
                var enabled=new byte[1];
                var data=new byte[96];
                uint code=v6 ? GetPerTcp6ConnectionEStats(row,1,enabled,0,1,0,0,0,data,0,data.Length) :
                    GetPerTcpConnectionEStats(row,1,enabled,0,1,0,0,0,data,0,data.Length);
                bool ok=code==0 && enabled[0]==1;
                rows.Add(new(pid+":"+Convert.ToHexString(row),name,
                    ok?BitConverter.ToInt64(data,0):null,ok?BitConverter.ToInt64(data,16):null));
            }
        }
        return rows;
    }

    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    private static extern uint GetExtendedTcpTable([Out] byte[]? table,ref int length,bool sort,int family,int type,int reserved);
    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    private static extern uint GetPerTcpConnectionEStats(byte[] row,int type,[Out] byte[] rw,int version,int length,
        nint ros,int rosVersion,int rosLength,[Out] byte[] data,int dataVersion,int dataLength);
    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    private static extern uint GetPerTcp6ConnectionEStats(byte[] row,int type,[Out] byte[] rw,int version,int length,
        nint ros,int rosVersion,int rosLength,[Out] byte[] data,int dataVersion,int dataLength);
}
