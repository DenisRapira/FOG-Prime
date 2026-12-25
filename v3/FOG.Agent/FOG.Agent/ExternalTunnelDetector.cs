using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;

namespace FOG.Agent;

public sealed class ExternalTunnelDetector(INetworkAdapterSource adapterSource)
{
	private static readonly string[] BuiltInTunnelMarkers = new string[3] { "teredo", "isatap", "6to4 adapter" };

	private static readonly string[] TunnelMarkers = new string[27]
	{
		"vpn", "wireguard", "wintun", "openvpn", "tailscale", "zerotier", "tap-windows", "spacevpn", "amnezia", "cloudflare warp",
		"protonvpn", "nordlynx", "mullvad", "surfshark", "adguard vpn", "outline", "tun2socks", "sing-tun", "sing-box", "virtual private network",
		"vpn adapter", "virtual tunnel", "tunnel adapter", "tunnel", "fortinet ssl vpn", "cisco anyconnect", "openconnect"
	};

	internal void Invalidate()
	{
		if (adapterSource is SystemNetworkAdapterSource systemNetworkAdapterSource)
		{
			systemNetworkAdapterSource.Invalidate();
		}
	}

    internal AdapterCounters? ReadCounters() => adapterSource is ICounterSource counters
        ? counters.ReadCounters() : AdapterCounters.Read(adapterSource);

    internal AccessContext Context() => Classify(adapterSource is SystemNetworkAdapterSource
        ? FOG.Protocol.LocalNetworkPolicy.Read : static () => "direct");

    internal AccessContext Classify(Func<string> readPolicy)
    {
        try
        {
            if (FindActiveTunnel()!=null) return AccessContext.Tunnel;
            var adapters = adapterSource.GetAdapters().Where(a => a.Status == OperationalStatus.Up &&
                a.Type != NetworkInterfaceType.Loopback).ToArray();
            if (adapters.Length == 0) return AccessContext.NoLink;
            if (adapters.Any(a => a.HasGateway == null)) return AccessContext.Unknown;
            var routes = adapters.Count(a=>a.HasGateway == true);
            if (routes == 0) return AccessContext.NoRoute;
            if (routes > 1) return AccessContext.Ambiguous;
            return readPolicy() switch
            {
                "managed" => AccessContext.Managed,
                "proxy" => AccessContext.Proxy,
                "direct" => AccessContext.Home,
                _ => AccessContext.Unknown
            };
        }
        catch (NetworkInformationException) { return AccessContext.Unknown; }
    }

	public string GetNetworkIdentity()
	{
		string s = string.Join('\n', from adapter in (from adapter in adapterSource.GetAdapters()
				where adapter.Status == OperationalStatus.Up && adapter.Type != NetworkInterfaceType.Loopback
				select adapter).OrderBy((NetworkAdapterInfo adapter) => adapter.Id, StringComparer.Ordinal).ThenBy((NetworkAdapterInfo adapter) => adapter.Name, StringComparer.Ordinal)
			select $"{adapter.Id}|{adapter.Type}|{adapter.ConnectionSignature}");
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
	}

	public NetworkAdapterInfo? FindActiveTunnel()
	{
		return adapterSource.GetAdapters().FirstOrDefault((NetworkAdapterInfo adapter) =>
		{
			bool flag = adapter.Status == OperationalStatus.Up && !BuiltInTunnelMarkers.Any((string marker) => adapter.Name.Contains(marker, StringComparison.OrdinalIgnoreCase) || adapter.Description.Contains(marker, StringComparison.OrdinalIgnoreCase));
			if (flag)
			{
				NetworkInterfaceType type = adapter.Type;
				bool flag2 = ((type == NetworkInterfaceType.Ppp || type == NetworkInterfaceType.Tunnel) ? true : false);
				flag = flag2 || TunnelMarkers.Any((string marker) => adapter.Name.Contains(marker, StringComparison.OrdinalIgnoreCase) || adapter.Description.Contains(marker, StringComparison.OrdinalIgnoreCase));
			}
			return flag;
		});
	}
}
