using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FOG.WebView2;

public sealed class TrafficChart : FrameworkElement
{
	private double WindowSeconds = 60.0;

	private bool _receiveVisible = true;

	private bool _sendVisible = true;

	private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

	private static readonly Brush GridLine = Ink("#33404A");

	private static readonly Brush Muted = Ink("#AAB5BF");

	private static readonly Brush Bright = Ink("#E8F0E9");

	private static readonly Brush Receive = Ink("#C7FA3D");

	private static readonly Brush Send = Ink("#69E0DC");

	private static readonly Brush Tip = Ink("#26343D");

	private static readonly Brush ReceiveFill = Gradient("#34C7FA3D", "#00C7FA3D");

	private static readonly Brush SendFill = Gradient("#2969E0DC", "#0069E0DC");

	private readonly List<TrafficReading> _samples = new List<TrafficReading>();

	private DateTimeOffset _end;

	private Point? _pointer;

	private DateTimeOffset? _selectedTime;

	private bool _followLatest = true;

	internal double CeilingMbps { get; private set; } = NiceCeiling(0.0);

	internal void SetWindow(int seconds)
	{
		if ((seconds != 60 && seconds != 300) || 1 == 0)
		{
			throw new ArgumentOutOfRangeException("seconds");
		}
		WindowSeconds = seconds;
		UpdateCeiling(reset: true);
		ResolveKeyboardSample(ValidSamples());
		InvalidateVisual();
	}

	internal void SetLines(bool receive, bool send)
	{
		_receiveVisible = receive;
		_sendVisible = send;
		UpdateCeiling(reset: true);
		InvalidateVisual();
	}

	protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
	{
		base.OnGotKeyboardFocus(e);
		_followLatest = true;
		_selectedTime = null;
		_pointer = null;
		InvalidateVisual();
	}

	protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
	{
		base.OnLostKeyboardFocus(e);
		InvalidateVisual();
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		TrafficReading[] array = ValidSamples();
		if (array.Length != 0)
		{
			TrafficReading value = ResolveKeyboardSample(array);
			int num = Array.IndexOf(array, value);
			switch (e.Key)
			{
			default:
				return;
			case Key.Left:
				num = Math.Max(0, num - 1);
				break;
			case Key.Right:
				num = Math.Min(array.Length - 1, num + 1);
				break;
			case Key.Home:
				num = 0;
				break;
			case Key.End:
				num = array.Length - 1;
				break;
			case Key.Up:
				return;
			}
			_followLatest = e.Key == Key.End;
			_selectedTime = (_followLatest ? ((DateTimeOffset?)null) : array[num].MeasuredAt);
			_pointer = null;
			e.Handled = true;
			InvalidateVisual();
		}
	}

	internal void Present(TrafficReading reading, DateTimeOffset now)
	{
		if (now < _end)
		{
			_samples.Clear();
			_selectedTime = null;
			_followLatest = true;
			CeilingMbps = NiceCeiling(0.0);
		}
		_end = now;
		_samples.RemoveAll((TrafficReading x) => x.MeasuredAt < now.AddSeconds(-300.0));
		List<TrafficReading> samples = _samples;
		DateTimeOffset? measuredAt = reading.MeasuredAt;
		TrafficReading item;
		if (measuredAt.HasValue)
		{
			DateTimeOffset valueOrDefault = measuredAt.GetValueOrDefault();
			if (valueOrDefault <= now)
			{
				item = reading;
				goto IL_00c9;
			}
		}
		item = new TrafficReading(null, null, null, now);
		goto IL_00c9;
		IL_00c9:
		samples.Add(item);
		if (_samples.Count > 320)
		{
			_samples.RemoveAt(0);
		}
		UpdateCeiling();
		ResolveKeyboardSample(ValidSamples());
		InvalidateVisual();
	}

	private TrafficReading[] WindowSamples()
	{
		return (from x in _samples
			where x.MeasuredAt >= _end.AddSeconds(0.0 - WindowSeconds) && x.MeasuredAt <= _end
			orderby x.MeasuredAt
			select x).ToArray();
	}

	private TrafficReading[] ValidSamples()
	{
		return WindowSamples().Where(HasValues).ToArray();
	}

	private void UpdateCeiling(bool reset = false)
	{
		TrafficReading[] array = ValidSamples();
		double num = ((array.Length == 0) ? 0.0 : array.Max((TrafficReading x) => Math.Max(_receiveVisible ? x.DownloadMbps.Value : 0.0, _sendVisible ? x.UploadMbps.Value : 0.0)));
		double num2 = NiceCeiling(num);
		if (reset || num2 >= CeilingMbps || num <= num2 / 1.25)
		{
			CeilingMbps = num2;
		}
	}

	private TrafficReading? ResolveKeyboardSample(TrafficReading[] valid)
	{
		if (valid.Length == 0)
		{
			return null;
		}
		if (_followLatest)
		{
			return valid[^1];
		}
		TrafficReading trafficReading = valid.MinBy((TrafficReading x) => Math.Abs((x.MeasuredAt.Value - _selectedTime.Value).Ticks));
		_selectedTime = trafficReading.MeasuredAt;
		return trafficReading;
	}

	private TrafficReading? ChooseSample(TrafficReading[] valid, DateTimeOffset? hoverTime)
	{
		if (!hoverTime.HasValue)
		{
			return ResolveKeyboardSample(valid);
		}
		return valid.MinBy((TrafficReading x) => Math.Abs((x.MeasuredAt.Value - hoverTime.Value).Ticks));
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
		_pointer = e.GetPosition(this);
		InvalidateVisual();
	}

	protected override void OnMouseLeave(MouseEventArgs e)
	{
		base.OnMouseLeave(e);
		_pointer = null;
		InvalidateVisual();
	}

	protected override void OnRender(DrawingContext dc)
	{
		TrafficChart trafficChart = this;
		DrawingContext dc2 = dc;
		base.OnRender(dc2);
		if (ActualWidth < 145.0 || ActualHeight < 70.0)
		{
			return;
		}
		dc2.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
		TrafficReading[] array = ValidSamples();
		double ceiling = CeilingMbps;
		(double Divisor, string Unit) tuple = TrafficFormat.Scale(ceiling);
		double item = tuple.Divisor;
		string item2 = tuple.Unit;
		int decimals = Math.Clamp(-(int)Math.Floor(Math.Log10(ceiling / item / 3.0)), 0, 3);
		double num = Math.Max(43.0, Label(TrafficFormat.Tick(ceiling, item, decimals), Muted, 12.0).Width + 9.0);
		Rect plot = new Rect(num, 18.0, ActualWidth - num - 16.0, ActualHeight - 46.0);
		if (plot.Width <= 0.0)
		{
			return;
		}
		dc2.DrawText(Label(item2, Muted, 11.0), new Point(plot.Left, 0.0));
		for (int i = 0; i <= 3; i++)
		{
			double num2 = plot.Bottom - plot.Height * (double)i / 3.0;
			FormattedText formattedText = Label(TrafficFormat.Tick(ceiling / 3.0 * (double)i, item, decimals), Muted, 12.0);
			dc2.DrawText(formattedText, new Point(plot.Left - formattedText.Width - 7.0, num2 - formattedText.Height / 2.0));
			dc2.DrawLine(new Pen(GridLine, 1.0), new Point(plot.Left, num2), new Point(plot.Right, num2));
			double num3 = plot.Left + plot.Width * (double)i / 3.0;
			int num4 = (int)WindowSeconds * (3 - i) / 3;
			TrafficChart trafficChart2 = this;
			string value;
			if (i == 3)
			{
				value = "сейчас";
			}
			else
			{
				value = ((WindowSeconds == 60.0) ? ("−" + num4 + " с") : $"−{num4 / 60}:{num4 % 60:00}");
			}
			FormattedText formattedText2 = trafficChart2.Label(value, Muted, 12.0);
			dc2.DrawLine(new Pen(GridLine, 1.0), new Point(num3, plot.Top), new Point(num3, plot.Bottom));
			dc2.DrawText(formattedText2, new Point(Math.Clamp(num3 - formattedText2.Width / 2.0, 0.0, ActualWidth - formattedText2.Width), plot.Bottom + 6.0));
		}
		dc2.PushClip(new RectangleGeometry(plot));
		if (_sendVisible)
		{
			DrawSeries(Send, SendFill, (TrafficReading x) => x.UploadMbps.Value, dashed: true);
		}
		if (_receiveVisible)
		{
			DrawSeries(Receive, ReceiveFill, (TrafficReading x) => x.DownloadMbps.Value, dashed: false);
		}
		dc2.Pop();
		Point? pointer;
		if (array.Length == 0 || (!_receiveVisible && !_sendVisible))
		{
			FormattedText formattedText3 = Label((_receiveVisible || _sendVisible) ? "Ждём данные от Windows" : "Линии скрыты", Bright, 13.0);
			dc2.DrawText(formattedText3, new Point(plot.Left + (plot.Width - formattedText3.Width) / 2.0, plot.Top + (plot.Height - formattedText3.Height) / 2.0));
		}
		else
		{
			if (IsKeyboardFocused)
			{
				goto IL_055f;
			}
			pointer = _pointer;
			if (pointer.HasValue)
			{
				Point valueOrDefault = pointer.GetValueOrDefault();
				if (plot.Contains(valueOrDefault))
				{
					goto IL_055f;
				}
			}
		}
		goto IL_0a0f;
		IL_055f:
		pointer = _pointer;
		int num5;
		DateTimeOffset? dateTimeOffset;
		if (pointer.HasValue)
		{
			Point valueOrDefault2 = pointer.GetValueOrDefault();
			num5 = (plot.Contains(valueOrDefault2) ? 1 : 0);
			if (num5 != 0)
			{
				dateTimeOffset = _end.AddSeconds((_pointer.Value.X - plot.Right) / plot.Width * WindowSeconds);
				goto IL_05de;
			}
		}
		else
		{
			num5 = 0;
		}
		dateTimeOffset = null;
		goto IL_05de;
		IL_0a0f:
		if (IsKeyboardFocused)
		{
			dc2.DrawRoundedRectangle(null, new Pen(Bright, 1.0)
			{
				DashStyle = DashStyles.Dash
			}, new Rect(1.0, 1.0, ActualWidth - 2.0, ActualHeight - 2.0), 4.0, 4.0);
		}
		return;
		IL_05de:
		DateTimeOffset? hoverTime = dateTimeOffset;
		TrafficReading trafficReading = ChooseSample(array, hoverTime);
		double num6 = X(trafficReading.MeasuredAt.Value);
		if (num5 == 0 || Math.Abs(num6 - _pointer.Value.X) <= Math.Max(7.0, plot.Width * 0.035))
		{
			dc2.DrawLine(new Pen(Muted, 1.0), new Point(num6, plot.Top), new Point(num6, plot.Bottom));
			if (_receiveVisible)
			{
				dc2.DrawEllipse(Receive, null, new Point(num6, Y(trafficReading.DownloadMbps.Value)), 3.5, 3.5);
			}
			if (_sendVisible)
			{
				dc2.DrawEllipse(Send, null, new Point(num6, Y(trafficReading.UploadMbps.Value)), 2.0, 2.0);
			}
			FormattedText formattedText4 = Label(trafficReading.MeasuredAt.Value.ToLocalTime().ToString("HH:mm:ss"), Bright, 11.0);
			FormattedText formattedText5 = Label("↓ " + TrafficFormat.Present(trafficReading.DownloadMbps).Tip, Receive, 12.0);
			FormattedText formattedText6 = Label("↑ " + TrafficFormat.Present(trafficReading.UploadMbps).Tip, Send, 12.0);
			FormattedText[] array2 = new FormattedText[3] { formattedText4, formattedText5, formattedText6 };
			foreach (FormattedText obj in array2)
			{
				obj.MaxTextWidth = Math.Max(30.0, ActualWidth - 24.0);
				obj.Trimming = TextTrimming.None;
			}
			double num8 = Math.Min(ActualWidth - 2.0, Math.Max(formattedText4.Width, Math.Max(formattedText5.Width, formattedText6.Width)) + 18.0);
			double value2 = ((num6 + num8 + 10.0 <= ActualWidth) ? (num6 + 8.0) : (num6 - num8 - 8.0));
			value2 = Math.Clamp(value2, 1.0, Math.Max(1.0, ActualWidth - num8 - 1.0));
			double height = formattedText4.Height + (_receiveVisible ? formattedText5.Height : 0.0) + (_sendVisible ? formattedText6.Height : 0.0) + 20.0;
			dc2.DrawRoundedRectangle(Tip, new Pen(GridLine, 1.0), new Rect(value2, 6.0, num8, height), 6.0, 6.0);
			dc2.DrawText(formattedText4, new Point(value2 + 9.0, 12.0));
			if (_receiveVisible)
			{
				dc2.DrawText(formattedText5, new Point(value2 + 9.0, 15.0 + formattedText4.Height));
			}
			if (_sendVisible)
			{
				dc2.DrawText(formattedText6, new Point(value2 + 9.0, 18.0 + formattedText4.Height + (_receiveVisible ? formattedText5.Height : 0.0)));
			}
		}
		goto IL_0a0f;
		void DrawSeries(Brush line, Brush fill, Func<TrafficReading, double> read, bool dashed)
		{
			List<Point> points = new List<Point>();
			TrafficReading trafficReading2 = null;
			TrafficReading[] array3 = WindowSamples();
			foreach (TrafficReading trafficReading3 in array3)
			{
				if (!HasValues(trafficReading3))
				{
					Flush();
					trafficReading2 = null;
				}
				else
				{
					bool flag = (object)trafficReading2 != null;
					if (flag)
					{
						bool flag2 = trafficReading2.InterfaceName != trafficReading3.InterfaceName || trafficReading2.NetworkKey != trafficReading3.NetworkKey;
						if (!flag2)
						{
							double totalSeconds = (trafficReading3.MeasuredAt.Value - trafficReading2.MeasuredAt.Value).TotalSeconds;
							bool flag3 = ((totalSeconds <= 0.0 || totalSeconds > 5.0) ? true : false);
							flag2 = flag3;
						}
						flag = flag2;
					}
					if (flag)
					{
						Flush();
					}
					points.Add(new Point(X(trafficReading3.MeasuredAt.Value), Y(read(trafficReading3))));
					trafficReading2 = trafficReading3;
				}
			}
			Flush();
			void Flush()
			{
				if (points.Count != 0)
				{
					if (points.Count > 1)
					{
						StreamGeometry streamGeometry = new StreamGeometry();
						using (StreamGeometryContext streamGeometryContext = streamGeometry.Open())
						{
							streamGeometryContext.BeginFigure(new Point(points[0].X, plot.Bottom), isFilled: true, isClosed: true);
							streamGeometryContext.PolyLineTo(points, isStroked: true, isSmoothJoin: false);
							List<Point> list = points;
							streamGeometryContext.LineTo(new Point(list[list.Count - 1].X, plot.Bottom), isStroked: true, isSmoothJoin: false);
						}
						dc2.DrawGeometry(fill, null, streamGeometry);
						StreamGeometry streamGeometry2 = new StreamGeometry();
						using (StreamGeometryContext streamGeometryContext2 = streamGeometry2.Open())
						{
							streamGeometryContext2.BeginFigure(points[0], isFilled: false, isClosed: false);
							streamGeometryContext2.PolyLineTo(points.Skip(1).ToArray(), isStroked: true, isSmoothJoin: true);
						}
						Pen pen = new Pen(line, 1.8)
						{
							LineJoin = PenLineJoin.Round,
							DashStyle = (dashed ? DashStyles.Dash : DashStyles.Solid)
						};
						dc2.DrawGeometry(null, pen, streamGeometry2);
					}
					DrawingContext drawingContext = dc2;
					Brush brush = line;
					List<Point> list2 = points;
					drawingContext.DrawEllipse(brush, null, list2[list2.Count - 1], dashed ? 2.0 : 2.8, dashed ? 2.0 : 2.8);
					points.Clear();
				}
			}
		}
		double X(DateTimeOffset t)
		{
			return plot.Right + plot.Width * (t - _end).TotalSeconds / WindowSeconds;
		}
		double Y(double num9)
		{
			return plot.Bottom - plot.Height * (num9 / ceiling);
		}
	}

	private FormattedText Label(string value, Brush color, double size)
	{
		return new FormattedText(value, Russian, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, color, VisualTreeHelper.GetDpi(this).PixelsPerDip);
	}

	private static bool HasValues(TrafficReading reading)
	{
		if (reading.MeasuredAt.HasValue)
		{
			double? downloadMbps = reading.DownloadMbps;
			if (downloadMbps.HasValue)
			{
				double valueOrDefault = downloadMbps.GetValueOrDefault();
				if (valueOrDefault >= 0.0 && valueOrDefault < double.PositiveInfinity)
				{
					downloadMbps = reading.UploadMbps;
					if (downloadMbps.HasValue)
					{
						valueOrDefault = downloadMbps.GetValueOrDefault();
						if (valueOrDefault >= 0.0)
						{
							return valueOrDefault < double.PositiveInfinity;
						}
					}
					return false;
				}
			}
		}
		return false;
	}

	private static double NiceCeiling(double peak)
	{
		double num = ((peak <= 1.6342664862384688E+308) ? Math.Max(0.1, peak * 1.1) : peak);
		double num2 = Math.Pow(10.0, Math.Floor(Math.Log10(num / 3.0)));
		double num3 = num / (3.0 * num2);
		double num4 = (double)((num3 <= 1.0) ? 1 : ((num3 <= 2.0) ? 2 : ((num3 <= 5.0) ? 5 : 10))) * num2 * 3.0;
		if (!double.IsFinite(num4))
		{
			return peak;
		}
		return num4;
	}

	private static Brush Ink(string color)
	{
		SolidColorBrush solidColorBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
		solidColorBrush.Freeze();
		return solidColorBrush;
	}

	private static Brush Gradient(string start, string end)
	{
		LinearGradientBrush linearGradientBrush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(start), (Color)ColorConverter.ConvertFromString(end), 90.0);
		linearGradientBrush.Freeze();
		return linearGradientBrush;
	}
}

