using System;

namespace FOG.WebView2;

internal sealed record AdapterView(string Id, string Name, string Kind, string Status, string Link, string? Assignment, string[]? IPv4, string[]? IPv6, string[]? Gateway, string[]? Dns, bool Primary)
{
	public override string ToString()
	{
		return Name;
	}

	internal static string Addresses(string[]? values)
	{
		if (values != null)
		{
			if (values.Length != 0)
			{
				return string.Join(Environment.NewLine, values);
			}
			return "Не назначен";
		}
		return "Нет данных";
	}
}
