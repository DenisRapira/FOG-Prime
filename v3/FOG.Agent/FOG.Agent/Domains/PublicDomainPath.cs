#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

// Outbound Agent requests only. Neither commands nor rule files can specify
// destination addresses, ports or DNS servers.
internal sealed class PublicDomainPath : IDomainPath
{
    private readonly SystemNetworkAdapterSource _source = new();
    private readonly ExternalTunnelDetector _detector;

    internal PublicDomainPath() => _detector = new ExternalTunnelDetector(_source);

    public string Context()
    {
        _source.Invalidate();
        if (_detector.Context()!=AccessContext.Home ||
            !_source.GetAdapters().Any(x => x.Status==OperationalStatus.Up &&
                x.Type!=NetworkInterfaceType.Loopback && x.ConnectionSignature.Length>0))
            throw new IOException("Tunnel or missing network identity.");
        return _detector.GetNetworkIdentity();
    }

    private static readonly IPNetwork[] Excluded = new[]
    {
        "0.0.0.0/8","10.0.0.0/8","100.64.0.0/10","127.0.0.0/8","169.254.0.0/16","172.16.0.0/12",
        "192.0.0.0/24","192.0.2.0/24","192.31.196.0/24","192.52.193.0/24","192.88.99.0/24",
        "192.168.0.0/16","192.175.48.0/24","198.18.0.0/15","198.51.100.0/24","203.0.113.0/24",
        "224.0.0.0/3","2001::/23","2001:db8::/32","2002::/16","3fff::/20","2620:4f:8000::/48"
    }.Select(IPNetwork.Parse).ToArray();
    private static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");

    internal static bool IsPublic(IPAddress ip) =>
        (ip.AddressFamily==AddressFamily.InterNetwork || GlobalV6.Contains(ip) && ip.ScopeId==0)
        && !Excluded.Any(net=>net.Contains(ip));

    public async Task<IPAddress[]> ResolveAsync(string host,CancellationToken token)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        var ips=await Dns.GetHostAddressesAsync(host,limit.Token);
        var local=NetworkInterface.GetAllNetworkInterfaces().Where(i=>i.OperationalStatus==OperationalStatus.Up)
            .SelectMany(i=>i.GetIPProperties().UnicastAddresses).Select(a=>a.Address).ToHashSet();
        if (ips.Length==0 || ips.Any(ip=>!IsPublic(ip) || local.Contains(ip)))
            throw new IOException("Non-public or empty DNS answer.");
        return ips;
    }

    public async Task<Dial> DialAsync(IPAddress address,CancellationToken token)
    {
        if (!IsPublic(address)) throw new IOException("Destination outside scope.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(1800));
        long start=Stopwatch.GetTimestamp();
        Attempt Elapsed(AttemptStatus status) => new(status,(int)Math.Min(60000,Stopwatch.GetElapsedTime(start).TotalMilliseconds));
        Socket? socket=new(address.AddressFamily,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(address,443,timeout.Token);
            var connection=new NetworkStream(socket,ownsSocket:true);
            socket=null;
            return new Dial(Elapsed(AttemptStatus.Connected),connection);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new Dial(Elapsed(AttemptStatus.Timeout),null);
        }
        catch (SocketException error)
        {
            token.ThrowIfCancellationRequested();
            var status=error.SocketErrorCode switch
            {
                SocketError.TimedOut => AttemptStatus.Timeout,
                SocketError.ConnectionRefused => AttemptStatus.Refused,
                SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.AddressFamilyNotSupported
                    => AttemptStatus.Unreachable,
                _ => AttemptStatus.Fault
            };
            return new Dial(Elapsed(status),null);
        }
        finally { socket?.Dispose(); }
    }
}
