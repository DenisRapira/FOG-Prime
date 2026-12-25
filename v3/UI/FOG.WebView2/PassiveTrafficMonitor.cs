using System;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace FOG.WebView2;

internal sealed class PassiveTrafficMonitor(Func<InterfaceCounters?> read, TimeProvider? clock = null)
{
	private readonly TimeProvider _clock = clock ?? TimeProvider.System;

	private InterfaceCounters? _previous;

	private long _timestamp;

	private bool _paused;

	internal void SetPaused(bool paused)
	{
		_paused = paused;
		_previous = null;
	}

	internal TrafficReading Sample()
	{
		if (_paused)
		{
			return new TrafficReading(null, null, null, null);
		}
		InterfaceCounters interfaceCounters;
		try
		{
			interfaceCounters = read();
		}
		catch (Exception ex) when ((ex is NetworkInformationException || ex is InvalidOperationException || ex is SocketException || ex is Win32Exception) ? true : false)
		{
			interfaceCounters = null;
		}
		return SampleCounters(interfaceCounters);
	}

	internal TrafficReading SampleCounters(InterfaceCounters? interfaceCounters)
	{
		if (_paused) return new TrafficReading(null, null, null, null);
		long timestamp = _clock.GetTimestamp();
		InterfaceCounters previous = _previous;
		double totalSeconds = _clock.GetElapsedTime(_timestamp, timestamp).TotalSeconds;
		_previous = (((object)interfaceCounters != null && interfaceCounters.Received >= 0 && interfaceCounters.Sent >= 0) ? interfaceCounters : null);
		_timestamp = timestamp;
		if ((object)interfaceCounters == null || (object)previous == null || interfaceCounters.Id != previous.Id || totalSeconds <= 0.0 || totalSeconds > 10.0 || interfaceCounters.Received < previous.Received || interfaceCounters.Sent < previous.Sent || interfaceCounters.Received < 0 || interfaceCounters.Sent < 0)
		{
			return new TrafficReading(null, null, interfaceCounters?.Name, null, interfaceCounters?.Id);
		}
		return new TrafficReading((double)(interfaceCounters.Received - previous.Received) * 8.0 / totalSeconds / 1000000.0, (double)(interfaceCounters.Sent - previous.Sent) * 8.0 / totalSeconds / 1000000.0, interfaceCounters.Name, _clock.GetUtcNow(), interfaceCounters.Id);
	}

	internal static InterfaceCounters? ReadWindowsInterface()
	{
		uint? num = ActiveInterfaceIndex();
		if (num.HasValue)
		{
			uint valueOrDefault = num.GetValueOrDefault();
			NetworkInterface[] allNetworkInterfaces = NetworkInterface.GetAllNetworkInterfaces();
			foreach (NetworkInterface networkInterface in allNetworkInterfaces)
			{
				if (networkInterface.OperationalStatus != OperationalStatus.Up || networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
				{
					continue;
				}
				IPInterfaceProperties iPProperties = networkInterface.GetIPProperties();
				IPv4InterfaceProperties iPv4Properties = iPProperties.GetIPv4Properties();
				if (iPv4Properties != null && iPv4Properties.Index == valueOrDefault)
				{
					IPInterfaceStatistics iPStatistics = networkInterface.GetIPStatistics();
					if (GetBestInterface(16843009u, out var index) != 0 || index != valueOrDefault)
					{
						return null;
					}
					string s = string.Join('|', iPProperties.UnicastAddresses.Select((UnicastIPAddressInformation x) => x.Address.ToString()).Order().Concat(iPProperties.GatewayAddresses.Select((GatewayIPAddressInformation x) => x.Address.ToString()).Order())
						.Concat(iPProperties.DnsAddresses.Select((IPAddress x) => x.ToString()).Order()));
					string text = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
					return new InterfaceCounters(networkInterface.Id + ":" + valueOrDefault + ":" + text, networkInterface.Name, iPStatistics.BytesReceived, iPStatistics.BytesSent);
				}
			}
			return null;
		}
		return null;
	}

	internal static uint? ActiveInterfaceIndex()
	{
		if (!OperatingSystem.IsWindows() || GetBestInterface(16843009u, out var index) != 0)
		{
			return null;
		}
		return index;
	}

	internal static string? ReadNetworkKey()
	{
		try
		{
			return ReadWindowsInterface()?.Id;
		}
		catch (Exception ex) when ((ex is NetworkInformationException || ex is InvalidOperationException || ex is SocketException) ? true : false)
		{
			return null;
		}
	}

	[DllImport("iphlpapi.dll", ExactSpelling = true)]
	private static extern uint GetBestInterface(uint destination, out uint index);
}
