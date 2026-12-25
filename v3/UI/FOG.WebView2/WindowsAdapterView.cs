using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace FOG.WebView2;

internal static class WindowsAdapterView
{
	internal static IReadOnlyList<AdapterView> Read()
	{
		List<AdapterView> list = new List<AdapterView>();
		uint? num = PassiveTrafficMonitor.ActiveInterfaceIndex();
		try
		{
			NetworkInterface[] allNetworkInterfaces = NetworkInterface.GetAllNetworkInterfaces();
			foreach (NetworkInterface networkInterface in allNetworkInterfaces)
			{
				if (networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
				{
					continue;
				}
				string[] iPv = null;
				string[] iPv2 = null;
				string[] gateway = null;
				string[] dns = null;
				string assignment = null;
				bool primary = false;
				try
				{
					IPInterfaceProperties iPProperties = networkInterface.GetIPProperties();
					iPv = (from x in iPProperties.UnicastAddresses
						where x.Address.AddressFamily == AddressFamily.InterNetwork
						select x.Address.ToString()).ToArray();
					iPv2 = (from x in iPProperties.UnicastAddresses
						where x.Address.AddressFamily == AddressFamily.InterNetworkV6
						select x.Address.ToString()).ToArray();
					gateway = iPProperties.GatewayAddresses.Select((GatewayIPAddressInformation x) => x.Address.ToString()).ToArray();
					dns = iPProperties.DnsAddresses.Select((IPAddress x) => x.ToString()).ToArray();
					IPv4InterfaceProperties iPv4Properties = iPProperties.GetIPv4Properties();
					if (iPv4Properties == null)
					{
						assignment = null;
					}
					else
					{
						assignment = (iPv4Properties.IsDhcpEnabled ? "DHCP" : "Вручную");
					}
					primary = iPv4Properties != null && num == iPv4Properties.Index;
				}
				catch (NetworkInformationException)
				{
				}
				string link = "Нет данных";
				try
				{
					if (networkInterface.OperationalStatus == OperationalStatus.Up && networkInterface.Speed > 0)
					{
						TrafficValue trafficValue = TrafficFormat.Present((double)networkInterface.Speed / 1000000.0);
						link = trafficValue.Value + " " + trafficValue.Unit;
					}
				}
				catch (NetworkInformationException)
				{
				}
				List<AdapterView> list2 = list;
				string id = networkInterface.Id;
				string name = networkInterface.Name;
				string kind = networkInterface.NetworkInterfaceType.ToString();
				string status;
				if (networkInterface.OperationalStatus == OperationalStatus.Up)
				{
					status = "Подключён";
				}
				else
				{
					status = ((networkInterface.OperationalStatus == OperationalStatus.Down) ? "Отключён" : networkInterface.OperationalStatus.ToString());
				}
				list2.Add(new AdapterView(id, name, kind, status, link, assignment, iPv, iPv2, gateway, dns, primary));
			}
		}
		catch (NetworkInformationException)
		{
		}
		return list;
	}
}
