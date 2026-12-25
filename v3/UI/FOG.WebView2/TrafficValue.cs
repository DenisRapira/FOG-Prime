namespace FOG.WebView2;

internal readonly record struct TrafficValue(string Value, string Unit, string Full)
{
	internal string Tip
	{
		get
		{
			if (!(Value + " " + Unit == Full))
			{
				return Value + " " + Unit + " · " + Full;
			}
			return Full;
		}
	}
}
