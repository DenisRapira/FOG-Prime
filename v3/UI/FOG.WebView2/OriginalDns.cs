using System;

namespace FOG.WebView2;

internal sealed record OriginalDns(DnsMode IPv4Mode, string[] IPv4, DnsMode IPv6Mode, string[] IPv6)
{
	internal bool Restorable
	{
		get
		{
			if (IPv4Mode != DnsMode.Unknown)
			{
				return IPv6Mode != DnsMode.Unknown;
			}
			return false;
		}
	}

	internal bool Matches(OriginalDns other)
	{
		if (IPv4Mode == other.IPv4Mode && IPv6Mode == other.IPv6Mode && IPv4.SequenceEqual(other.IPv4))
		{
			return IPv6.SequenceEqual(other.IPv6);
		}
		return false;
	}
}
