using System.Globalization;

namespace FOG.WebView2;

internal static class TrafficFormat
{
	private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

	private static readonly string[] Units = new string[5] { "Мбит/с", "Гбит/с", "Тбит/с", "Пбит/с", "Эбит/с" };

	internal static (double Divisor, string Unit) Scale(double value)
	{
		int num = 0;
		double num2 = 1.0;
		while (value / num2 >= 999.995 && num < Units.Length - 1)
		{
			num2 *= 1000.0;
			num++;
		}
		return (Divisor: num2, Unit: Units[num]);
	}

	internal static TrafficValue Present(double? value)
	{
		if (!value.HasValue || !(value.GetValueOrDefault() >= 0.0) || !double.IsFinite(value.Value))
		{
			return new TrafficValue("Не измерено", Units[0], "Не измерено");
		}
		(double Divisor, string Unit) tuple = Scale(value.Value);
		double item = tuple.Divisor;
		string item2 = tuple.Unit;
		double num = value.Value / item;
		string value2;
		if (value.HasValue)
		{
			double valueOrDefault = value.GetValueOrDefault();
			if (valueOrDefault > 0.0 && valueOrDefault < 0.01)
			{
				value2 = "<0,01";
				goto IL_00b7;
			}
		}
		value2 = num.ToString((num >= 1000.0) ? "0.#E+0" : "0.##", Russian);
		goto IL_00b7;
		IL_00b7:
		return new TrafficValue(value2, item2, value.Value.ToString("G", Russian) + " " + Units[0]);
	}

	internal static string Tick(double value, double divisor, int decimals)
	{
		double reference = value / divisor;
		string? text;
		if (value / divisor >= 1000.0)
		{
			text = "0.#E+0";
		}
		else
		{
			text = ((decimals == 0) ? "0" : ("0." + new string('#', decimals)));
		}
		return reference.ToString(text, Russian);
	}
}

