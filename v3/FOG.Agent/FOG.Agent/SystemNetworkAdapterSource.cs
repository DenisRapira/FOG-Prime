using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;

namespace FOG.Agent;

public sealed class SystemNetworkAdapterSource : INetworkAdapterSource
{
	private readonly SnapshotCache<IReadOnlyCollection<NetworkAdapterInfo>> _cache = new SnapshotCache<IReadOnlyCollection<NetworkAdapterInfo>>(CollectAdapters, TimeSpan.FromSeconds(5L));

	public IReadOnlyCollection<NetworkAdapterInfo> GetAdapters()
	{
		return _cache.Read();
	}

	public void Invalidate()
	{
		_cache.Invalidate();
	}

	private static IReadOnlyCollection<NetworkAdapterInfo> CollectAdapters()
	{
		return NetworkInterface.GetAllNetworkInterfaces().Select(CreateAdapterInfo).ToArray();
	}

	private static NetworkAdapterInfo CreateAdapterInfo(NetworkInterface adapter)
	{
		var signature = GetConnectionSignature(adapter, out bool? gateway);
		return new NetworkAdapterInfo(adapter.Name, adapter.Description, adapter.NetworkInterfaceType,
			adapter.OperationalStatus, adapter.Id, signature, gateway);
	}

	private static string GetConnectionSignature(NetworkInterface adapter, out bool? hasGateway)
	{
        hasGateway = null;
		try
		{
			IPInterfaceProperties iPProperties = adapter.GetIPProperties();
			IOrderedEnumerable<string> first = iPProperties.UnicastAddresses.Select((UnicastIPAddressInformation address) => address.Address.ToString()).Order(StringComparer.OrdinalIgnoreCase);
			IOrderedEnumerable<string> second = iPProperties.GatewayAddresses.Select((GatewayIPAddressInformation gateway) => gateway.Address.ToString()).Order(StringComparer.OrdinalIgnoreCase);
			IOrderedEnumerable<string> second2 = iPProperties.DnsAddresses.Select((IPAddress address) => address.ToString()).Order(StringComparer.OrdinalIgnoreCase);
			hasGateway = iPProperties.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any));
			return string.Join('|', first.Concat(second).Concat(second2));
		}
		catch (NetworkInformationException)
		{
			return string.Empty;
		}
	}
}
