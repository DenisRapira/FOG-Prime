#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using FOG.Protocol;

namespace FOG.Agent;

internal interface ICounterSource
{
    AdapterCounters? ReadCounters();
}

internal sealed record AdapterCounters(string Id, long Rx, long Tx, long RxDrop, long TxDrop,
    long RxErrors, long TxErrors, long? Tcp4, long? Tcp6,
    long? BytesIn=null, long? BytesOut=null, long? LinkBps=null)
{
    internal static AdapterCounters? Read(INetworkAdapterSource source)
    {
        if (source is not SystemNetworkAdapterSource) return null;
        try
        {
            var routes = source.GetAdapters().Where(a => a.Status == OperationalStatus.Up &&
                a.HasGateway == true && a.Type != NetworkInterfaceType.Loopback).Take(2).ToArray();
            if (routes.Length != 1) return null;
            var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                n.Id == routes[0].Id && n.OperationalStatus == OperationalStatus.Up);
            if (adapter == null) return null;
            var s = adapter.GetIPStatistics();
            return new(adapter.Id, s.UnicastPacketsReceived, s.UnicastPacketsSent,
                s.IncomingPacketsDiscarded, s.OutgoingPacketsDiscarded,
                s.IncomingPacketsWithErrors, s.OutgoingPacketsWithErrors, Retransmits(false), Retransmits(true),
                s.BytesReceived,s.BytesSent,adapter.Speed);
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    private static long? Retransmits(bool ipv6)
    {
        try
        {
            var ip = IPGlobalProperties.GetIPGlobalProperties();
            return (ipv6 ? ip.GetTcpIPv6Statistics() : ip.GetTcpIPv4Statistics()).SegmentsResent;
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    private static bool Unavailable(Exception e) => e is NetworkInformationException or
        NotSupportedException or UnauthorizedAccessException or InvalidOperationException;
}

internal sealed class StabilityMonitor
{
    private AdapterCounters? _previous;
    private readonly NetworkBoost _boost=new();
    private long _at;
    private int? _gateway, _youtube;
    private int _noisy, _clean;
    private bool _guarded;
    internal StabilitySample? Current { get; private set; }

    internal void Reset()
    {
        _at = 0;
        _previous = null;
        _boost.Reset();
        _gateway = _youtube = null;
        _noisy = _clean = 0;
        _guarded = false;
        Current = null;
    }

    private static int? Delta(long? before, long? after) =>
        before >= 0 && after - before is >= 0 and <= int.MaxValue ? (int?)(after - before) : null;

    // A conservative noise gate, not a path loss ratio. Do not penalize a busy adapter
    // for a handful of discards among hundreds of thousands of delivered packets.
    private static bool Burst(int? drops, long? delivered) =>
        drops >= 5 && delivered >= 0 && drops * 1000L >= delivered;

    private static int? Variation(ref int? prior, ProbeResult? probe)
    {
        var old = prior;
        prior = probe is { Ok:true, Attempts:1, LatencyMs: >=0 and <=120000 } ? probe.LatencyMs : null;
        return prior != null && old != null ? Math.Abs(prior.Value-old.Value) : null;
    }

    internal StabilitySample Observe(AdapterCounters? now, IReadOnlyList<ProbeResult> batch, long tick)
    {
        if (Current != null && (tick <= _at || tick - _at > 330000 ||
            now?.Id != _previous?.Id || now?.LinkBps!=_previous?.LinkBps ||
            now?.BytesIn<_previous?.BytesIn || now?.BytesOut<_previous?.BytesOut ||
            now?.Rx < _previous?.Rx || now?.Tx < _previous?.Tx ||
            now?.RxDrop < _previous?.RxDrop || now?.TxDrop < _previous?.TxDrop ||
            now?.RxErrors < _previous?.RxErrors || now?.TxErrors < _previous?.TxErrors)) Reset();
        var last = _previous;
        int? window = Current == null ? null : (int)(tick-_at);
        _at = tick;
        _previous = now;
        int? rx = Delta(last?.RxDrop, now?.RxDrop), tx = Delta(last?.TxDrop, now?.TxDrop);
        int? re = Delta(last?.RxErrors, now?.RxErrors), te = Delta(last?.TxErrors, now?.TxErrors);
        var gateway = Variation(ref _gateway, batch.FirstOrDefault(p=>p.Name=="gateway"));
        var youtube = Variation(ref _youtube, batch.FirstOrDefault(p=>p.Name=="www.youtube.com"));
        // TCP retransmits cover unrelated applications too and are diagnostic only.
        bool noisy = re > 0 || te > 0 || Burst(rx,now?.Rx-last?.Rx) ||
            Burst(tx,now?.Tx-last?.Tx) || gateway >= 250 && youtube >= 250;
        _noisy = noisy ? Math.Min(2,_noisy+1) : 0;
        _clean = noisy ? 0 : Math.Min(2,_clean+1);
        if (_noisy == 2) _guarded = true;
        if (_clean == 2) _guarded = false;
        var boost=_boost.Observe(last,now,window,batch,tick);
        return Current = new(window,rx,tx,re,te,Delta(last?.Tcp4,now?.Tcp4),
            Delta(last?.Tcp6,now?.Tcp6),gateway,youtube,_guarded || boost?.State=="pressure") { Boost=boost };
    }
}
