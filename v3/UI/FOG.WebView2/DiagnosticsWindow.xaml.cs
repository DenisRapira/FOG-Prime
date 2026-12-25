using System;
using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using FOG.Protocol;

namespace FOG.WebView2;

public partial class DiagnosticsWindow : Window, IComponentConnector
{
	private readonly Func<CancellationToken, Task<ManualNetworkResult>> _check;

	private CancellationTokenSource? _manualCancellation;

	private ManualNetworkResult? _manualResult;
    private DateTimeOffset? _manualFailure;

	private DateTimeOffset? _trafficAt;

	private DateTimeOffset? _gatewayAt;

	private bool _ownerClosing;

	private string? _gatewayStatus;

	private bool _gatewayStale;

	private RecoveryReport? _serviceReport;

	private AgentSnapshot? _serviceSnapshot;

	private readonly Func<string?> _networkIdentity;

	private string? _networkKey;

	private bool _networkObserved;

	private long _networkGeneration;

	private bool _compact;

	internal DiagnosticsWindow(Func<CancellationToken, Task<ManualNetworkResult>>? check = null, Func<string?>? networkIdentity = null)
	{
		InitializeComponent();
        GlassMotion.Attach(this,Check);
		SizeChanged += (object _, SizeChangedEventArgs e) =>
		{
			ApplyCompactLayout(e.NewSize.Height < 550.0);
			double inset = e.NewSize.Width < 416 ? 16 : 22;
			PulseBody.Margin = new Thickness(inset, _compact ? 6 : 16, inset, _compact ? 8 : 18);
		};
		_check = check ?? new Func<CancellationToken, Task<ManualNetworkResult>>(ManualNetworkCheck.RunAsync);
		_networkIdentity = networkIdentity ?? new Func<string>(PassiveTrafficMonitor.ReadNetworkKey);
		Check.MouseEnter += (object _, MouseEventArgs _) =>
		{
			MoveArrow(2.0);
		};
		Check.MouseLeave += (object _, MouseEventArgs _) =>
		{
			MoveArrow(0.0);
		};
		IsVisibleChanged += (object _, DependencyPropertyChangedEventArgs _) =>
		{
			AnimateCheck(IsVisible && _manualCancellation != null);
		};
		Closing += (object? _, CancelEventArgs e) =>
		{
			if (!_ownerClosing)
			{
				e.Cancel = true;
				Hide();
			}
		};
	}

	private void ApplyCompactLayout(bool compact)
	{
		if (_compact != compact)
		{
			_compact = compact;
			PulseHeader.Margin = new Thickness(0.0, 0.0, 0.0, compact ? 8 : 12);
			PulseRates.Margin = new Thickness(0.0, 0.0, 0.0, compact ? 7 : 10);
			PulseGraph.Margin = new Thickness(0.0, (!compact) ? 3 : 0, 0.0, compact ? 3 : 10);
			PulseServices.Margin = new Thickness(0.0, 0.0, 0.0, compact ? 4 : 12);
			PulseTitle.FontSize = (compact ? 22 : 24);
			ServicesTitle.Margin = new Thickness(0.0, 0.0, 0.0, compact ? 4 : 10);
			TextBlock latencyLabel = LatencyLabel;
			Thickness margin = (LatencyRow.Margin = new Thickness(0.0, compact ? 2 : 4, 0.0, compact ? 4 : 10));
			latencyLabel.Margin = margin;
			GameMeasurement.Margin = new Thickness(0.0, 0.0, 0.0, compact ? 4 : 10);
			PulseFootnote.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            PulseFootnote.Margin = new Thickness(0.0, compact ? 3 : 9, 0.0, 0.0);
			Chart.MinHeight = (compact ? 50 : 100);
		}
	}

	private void OnMinimizeClick(object sender, RoutedEventArgs e)
	{
		WindowState = WindowState.Minimized;
	}

	private void OnCloseClick(object sender, RoutedEventArgs e)
	{
		Close();
	}

	internal void CloseForOwner()
	{
		AnimateCheck(active: false);
		_ownerClosing = true;
		_manualCancellation?.Cancel();
		Close();
	}

	private async void CheckClick(object sender, RoutedEventArgs e)
	{
		if (_manualCancellation != null || _ownerClosing)
		{
			return;
		}
		using CancellationTokenSource run = new CancellationTokenSource();
		_manualCancellation = run;
		long generation = _networkGeneration;
		string network = _networkIdentity();
		_manualResult = null;
        _manualFailure = null;
		_serviceReport = null;
		_gatewayStatus = null;
		_gatewayAt = null;
		_gatewayStale = false;
		BatchDetails.Visibility = Visibility.Collapsed;
        ShowGatewayRtt(null);
		Check.IsEnabled = false;
		Check.Content = "Проверяем сеть…";
		AnimateCheck(active: true);
		Evidence.Text = "Проверяем Discord и YouTube отдельно. Настройки сети не меняются.";
		RefreshServices();
		try
		{
			ManualNetworkResult manualResult = await _check(run.Token);
			if (!_ownerClosing)
			{
				if (generation != _networkGeneration || run.IsCancellationRequested || network == null || _networkIdentity() != network)
				{
					Evidence.Text = "Сеть изменилась или не определена. Результат проверки отброшен.";
					return;
				}
				_manualResult = manualResult;
				ManualEndpointResult discord = _manualResult.Discord;
                ShowGatewayRtt(discord.Ok ? discord.GatewayRttMs : null);
				Evidence.Text = _manualResult.Report is {} report
                    ? (report.Status=="healthy" ? "" : ServiceText.Summary(report)+" ") + ServiceText.Client(report)
                    : "HELLO и ACK не подтверждают вход клиента или голос.";
			}
		}
		catch (OperationCanceledException) when (_ownerClosing || run.IsCancellationRequested)
		{
		}
		catch (Exception exception)
		{
			DiagnosticLog.Write("UI", "Manual network check failed", exception);
			if (!_ownerClosing)
			{
                _manualFailure = DateTimeOffset.UtcNow;
				Evidence.Text = "Не удалось завершить проверку.";
			}
		}
		finally
		{
			_manualCancellation = null;
			AnimateCheck(active: false);
			if (!_ownerClosing)
			{
				Check.IsEnabled = true;
				Check.Content = "Проверить сеть";
				RefreshServices();
			}
		}
	}

	private void AnimateCheck(bool active)
	{
		Check.BeginAnimation(UIElement.OpacityProperty, (active && SystemParameters.ClientAreaAnimation) ? new DoubleAnimation(1.0, 0.7, TimeSpan.FromMilliseconds(700L))
		{
			AutoReverse = true,
			RepeatBehavior = RepeatBehavior.Forever
		} : null);
	}

	private void MoveArrow(double x)
	{
		Check.ApplyTemplate();
		if (!(Check.Template.FindName("ActionArrow", Check) is Path path))
		{
			return;
		}
		TranslateTransform translateTransform = path.RenderTransform as TranslateTransform;
		if (translateTransform != null)
		{
			if (translateTransform.IsFrozen)
			{
				translateTransform = (TranslateTransform)(path.RenderTransform = translateTransform.CloneCurrentValue());
			}
			bool clientAreaAnimation = SystemParameters.ClientAreaAnimation;
			translateTransform.BeginAnimation(TranslateTransform.XProperty, clientAreaAnimation ? new DoubleAnimation(x, TimeSpan.FromMilliseconds(180L)) : null);
			if (!clientAreaAnimation)
			{
				translateTransform.X = 0.0;
			}
		}
	}

	internal void DisplayTraffic(TrafficReading reading)
	{
		string text = reading.NetworkKey ?? reading.InterfaceName;
		if (_networkObserved && _networkKey != text)
		{
			_networkGeneration++;
			_manualCancellation?.Cancel();
			_manualResult = null;
			_serviceReport = null;
			_serviceSnapshot = null;
			_gatewayAt = null;
			_gatewayStatus = null;
			_gatewayStale = false;
			Latency.Text = "Не измерено";
			LatencyUnit.Text = "";
			Evidence.Text = "Сеть изменилась. Прежние результаты сброшены.";
			BatchDetails.Visibility = Visibility.Collapsed;
			Chart.Present(new TrafficReading(null, null, reading.InterfaceName, null, text), DateTimeOffset.UtcNow);
		}
		_networkObserved = true;
		_networkKey = text;
		RouteStatus.Text = ((reading.NetworkKey != null) ? "Маршрут есть · не подтверждает интернет" : "Маршрут не определён");
		DateTimeOffset? measuredAt = reading.MeasuredAt;
		int num;
		if (measuredAt.HasValue)
		{
			DateTimeOffset valueOrDefault = measuredAt.GetValueOrDefault();
			num = ((valueOrDefault <= DateTimeOffset.UtcNow) ? 1 : 0);
		}
		else
		{
			num = 0;
		}
		bool flag = (byte)num != 0;
		TrafficValue trafficValue = TrafficFormat.Present(flag ? reading.DownloadMbps : ((double?)null));
		TrafficValue trafficValue2 = TrafficFormat.Present(flag ? reading.UploadMbps : ((double?)null));
		Download.Text = trafficValue.Value;
		Upload.Text = trafficValue2.Value;
		DownloadUnit.Text = trafficValue.Unit;
		UploadUnit.Text = trafficValue2.Unit;
		Download.ToolTip = trafficValue.Full;
		Upload.ToolTip = trafficValue2.Full;
		Download.FontSize = ((trafficValue.Value == "Не измерено") ? 13 : ((trafficValue.Value.Length > 6) ? 20 : 28));
		Upload.FontSize = ((trafficValue2.Value == "Не измерено") ? 13 : ((trafficValue2.Value.Length > 6) ? 20 : 28));
		TextBlock trafficSource = TrafficSource;
		string interfaceName = reading.InterfaceName;
		trafficSource.Text = ((interfaceName != null) ? ("Адаптер: " + interfaceName + " · счётчики Windows") : "Счётчики Windows · интерфейс не определён");
		_trafficAt = (flag ? reading.MeasuredAt : ((DateTimeOffset?)null));
		Chart.Present(reading, DateTimeOffset.UtcNow);
		RefreshAge();
	}

	private void HistoryChanged(object sender, RoutedEventArgs e)
	{
		if (Chart != null)
		{
			TrafficChart chart = Chart;
			RadioButton fiveMinutes = FiveMinutes;
			chart.SetWindow((fiveMinutes != null && fiveMinutes.IsChecked == true) ? 300 : 60);
		}
	}

	private void LinesChanged(object sender, RoutedEventArgs e)
	{
		Chart.SetLines(ReceiveLine.IsChecked == true, SendLine.IsChecked == true);
	}

	internal void DisplayRecovery(RecoveryReport? report, string? state = null)
	{
		if (_manualCancellation != null || (object)_manualResult != null)
		{
			return;
		}
		LatencyLabel.Text = "Время проверки";
        LatencyLabel.ToolTip = LatencyRow.ToolTip = "Медиана полной проверки, включая открытие соединения.";
		_serviceReport = report;
		string text = state ?? report?.Status ?? "failed";
		if (text is "gateway-confirmed" or "client-ready" && ((object)report == null || !report.Applied || !report.Committed))
		{
			text = "failed";
		}
		_gatewayStatus = text;
		_gatewayStale = false;
		Check.IsEnabled = text != "checking";
		Check.Content = (Check.IsEnabled ? "Проверить сеть" : "Проверяем…");
		GatewayState.Foreground = new SolidColorBrush(Color.FromRgb(232, 240, 233));
		(GatewayState.Text, Evidence.Text) = text switch
		{
			"reachable" => ("Доступен", "Восстановление не выполнялось: правила не менялись. Голос не проверялся."), 
			"client-ready" => ("Клиент подключён", "Клиент подключился после проверки. Голос не измерялся."),
            "gateway-confirmed" => ("Отвечает", "Подтверждён только ответ Gateway."),
            "revoked" => ("Правило отменено", "Новые подключения используют прежний режим."), 
			"checking" => ("Проверка в процессе", "Ожидаем ответы новых соединений и контрольного HTTPS-адреса."), 
			"rolled-back" => ("Пробное правило отменено", "Проба не дала подтверждения восстановления и отменена для новых подключений."), 
			"rollback-unconfirmed" => ("Откат не подтверждён", "Engine не подтвердил отмену. Восстановление не подтверждено; подробности в журнале FOG."), 
			"unsupported" => ("Недоступен", "Точечное применение правила недоступно в текущем сеансе. Engine не перезапускался."), 
			"network-changed" => ("Сеть изменилась", "Прежние результаты отброшены. Восстановление не подтверждено."), 
			"cancelled" => ("Проверка отменена", "Проверка отменена или истекло время. Успех не сохранён."), 
			"busy" => ("FOG занят", "Дождитесь завершения текущего подключения FOG."), 
			"inconclusive" => ("Причина не определена", "Не хватает подтверждений отдельного сбоя Discord. Правила не менялись."), 
			_ => ("Проверка не завершена", "Восстановление не подтверждено."), 
		};
		if (text is "reachable" or "gateway-confirmed" or "client-ready")
		{
			GatewayState.Foreground = new SolidColorBrush(Color.FromRgb(167, 239, 133));
		}
		else
		{
			bool flag;
			switch (text)
			{
			case "rolled-back":
			case "unsupported":
			case "rollback-unconfirmed":
			case "inconclusive":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				GatewayState.Foreground = new SolidColorBrush(Color.FromRgb(241, 196, 130));
			}
		}
		RecoveryMetrics recoveryMetrics = (((object)report != null && report.AfterGateway.Count > 0) ? report.AfterGateway : report?.BeforeGateway);
		_gatewayAt = ((recoveryMetrics?.LastMeasuredAt <= DateTimeOffset.UtcNow) ? recoveryMetrics.LastMeasuredAt : ((DateTimeOffset?)null));
		TextBlock latency = Latency;
		double? num = recoveryMetrics?.MedianMs;
		latency.Text = ((num.HasValue && num.GetValueOrDefault() >= 0.0 && double.IsFinite(recoveryMetrics.MedianMs.Value) && _gatewayAt.HasValue) ? recoveryMetrics.MedianMs.Value.ToString("0.#", CultureInfo.GetCultureInfo("ru-RU")) : "Не измерено");
		LatencyUnit.Text = ((Latency.Text == "Не измерено") ? "" : "мс");
		BatchDetails.Text = (((object)report == null) ? "" : string.Join("\n", from x in new (string, RecoveryMetrics)[2]
			{
				("До", report.BeforeGateway),
				("После", report.AfterGateway)
			}
			where x.Item2.Count > 0
			select $"{x.Item1}: неудачные проверки {x.Item2.Failures}/{x.Item2.Count}"));
		BatchDetails.Visibility = ((BatchDetails.Text.Length == 0) ? Visibility.Collapsed : Visibility.Visible);
		RefreshAge();
	}

	internal void DisplaySnapshot(AgentSnapshot? snapshot)
	{
        if (snapshot?.Connectivity==null && _serviceSnapshot?.Connectivity!=null && _manualCancellation==null)
        {
            _manualResult=null;
            _serviceReport=null;
            _gatewayStatus=null;
            _gatewayAt=null;
            Latency.Text="Не измерено";
            LatencyUnit.Text="";
            Evidence.Text="Нет свежих данных. Нажмите «Проверить сеть».";
            BatchDetails.Text="";
            BatchDetails.Visibility=Visibility.Collapsed;
        }
        _serviceSnapshot = snapshot;
        if (snapshot?.Connectivity is not {} next || next.MeasuredAt > _manualFailure && next.Fresh(DateTimeOffset.UtcNow))
            _manualFailure = null;
        if (_manualResult is {} result && snapshot?.Connectivity is {} report &&
            (report.Fresh(DateTimeOffset.UtcNow) && report.MeasuredAt>result.Discord.MeasuredAt &&
             report.MeasuredAt>result.YouTube.MeasuredAt || snapshot.LastRecovery!=null &&
             snapshot.LastRecoveryAt>result.Discord.MeasuredAt && snapshot.LastRecoveryAt<=DateTimeOffset.UtcNow ||
             DateTimeOffset.UtcNow-result.Discord.MeasuredAt>TimeSpan.FromMinutes(1)))
            _manualResult=null;
        if (snapshot?.Connectivity != null && _manualCancellation==null && _manualResult==null)
        {
            _serviceReport = null;
            _gatewayStatus = null;
            _gatewayAt = null;
        }
        RefreshServices();
	}

	private static void SetServiceState(TextBlock item, bool? success)
    {
        // Reuse the .46 manual status colors; never carry a previous result into another batch.
        var color = success switch
        {
            true=>Color.FromRgb(167,239,133),
            false=>Color.FromRgb(241,196,130),
            _=>Color.FromRgb(156,175,159)
        };
        if (item.Foreground is not SolidColorBrush current || current.Color!=color)
            item.Foreground=new SolidColorBrush(color);
    }

    private void ShowGatewayRtt(int? rtt)
    {
        LatencyLabel.Text = "Пинг Gateway";
        LatencyLabel.ToolTip = LatencyRow.ToolTip =
            "От отправки Heartbeat до ответа Discord Gateway. Это не задержка голосового канала.";
        Latency.Text = rtt switch
        {
            0 => "<1",
            > 0 => rtt.Value.ToString("N0", CultureInfo.GetCultureInfo("ru-RU")),
            _ => "Не измерено"
        };
        LatencyUnit.Text = rtt is >= 0 ? "мс" : "";
    }

    private void RefreshServices()
	{
        var now = DateTimeOffset.UtcNow;
        if (_manualFailure != null && _manualCancellation == null)
        {
            GatewayState.Text = YouTubeState.Text = "Нет свежих данных";
            SetServiceState(GatewayState, null);
            SetServiceState(YouTubeState, null);
            GatewayAge.Text = "Gateway · HELLO/ACK";
            YouTubeEvidence.Text = "YouTube · HTTPS 204";
            Evidence.Text = "Не удалось завершить проверку.";
            return;
        }
        if (_manualCancellation == null && _manualResult == null && _serviceReport == null &&
            _gatewayStatus != "checking" && _serviceSnapshot is { Connectivity: {} health } snapshot)
        {
            bool fresh = health.Fresh(now);
            var gateway = health.Components.FirstOrDefault(x=>x.Service=="gateway");
            var youtube = health.Components.FirstOrDefault(x=>x.Service=="youtube");
            GatewayState.Text = fresh ? ServiceText.Label(gateway) : "Данные устарели";
            YouTubeState.Text = fresh ? ServiceText.Label(youtube) : "Данные устарели";
            SetServiceState(GatewayState, !fresh || gateway?.Status is null or "unknown" ? null : gateway.Status is "ok" or "retry-ok");
            SetServiceState(YouTubeState, !fresh || youtube?.Status is null or "unknown" ? null : youtube.Status is "ok" or "retry-ok");
            GatewayAge.Text = "Gateway · HELLO/ACK · " + Age(health.MeasuredAt);
            YouTubeEvidence.Text = "YouTube · HTTPS 204 · " + Age(health.MeasuredAt);
            string reason = health.Status=="healthy" ? "" : ServiceText.Summary(health) + " ";
            Evidence.Text = fresh ? reason + ServiceText.Client(health) : "Нажмите «Проверить сеть».";
            BatchDetails.Visibility = Visibility.Collapsed;
            var probe = snapshot.Probes.FirstOrDefault(p=>p.Name=="gateway");
            ShowGatewayRtt(fresh && probe is { Ok:true } && gateway?.Status is "ok" or "retry-ok"
                ? probe.GatewayRttMs : null);
            if (snapshot.LastRecovery is {} action && snapshot.LastRecoveryAt is {} at && at<=now &&
                (now-at<=TimeSpan.FromSeconds(150) || action.Status=="rollback-unconfirmed"))
            {
                string? outcome = action.Status switch
                {
                    "client-ready" when action.Applied && action.Committed => "Клиент подключился после проверки.",
                    "rollback-unconfirmed" => "Откат не подтверждён. Новые пробы приостановлены.",
                    "rolled-back" or "revoked" => "Пробное правило отменено.",
                    "reachable" => "Gateway уже отвечал. Правило не включалось.",
                    "inconclusive" => "Не хватило контрольных ответов.",
                    "cancelled" => "Проба отменена.",
                    "failed" => "Проба не завершилась.",
                    _ => null
                };
                if (outcome != null)
                {
                    BatchDetails.Text = outcome + " " + Age(at);
                    BatchDetails.Visibility = Visibility.Visible;
                    if (at>=health.MeasuredAt && action.Status=="client-ready" && action.Applied && action.Committed)
                    {
                        GatewayState.Text = "Клиент подключён";
                        SetServiceState(GatewayState,true);
                        Evidence.Text = outcome;
                        GatewayAge.Text = "Новый READY · " + Age(at);
                    }
                }
            }
            return;
        }
        Present(GatewayState, GatewayAge, "gateway.discord.gg", "gateway", "gateway.discord.gg · TLS/WSS, HELLO/ACK");
		Present(YouTubeState, YouTubeEvidence, "www.youtube.com/generate_204", "www.youtube.com", "www.youtube.com/generate_204 · HTTPS");
		void Present(TextBlock state, TextBlock caption, string endpoint, string probeName, string check)
		{
			SetServiceState(state,null);
			if (_manualCancellation != null)
			{
				state.Text = "Проверяем…";
				caption.Text = check + " · ожидаем результат";
			}
			else
			{
				ManualNetworkResult manualResult = _manualResult;
				if ((object)manualResult != null)
				{
					bool flag = probeName == "gateway";
					ManualEndpointResult manualEndpointResult = (flag ? manualResult.Discord : manualResult.YouTube);
					var age = DateTimeOffset.UtcNow - manualEndpointResult.MeasuredAt;
                    bool flag2 = age >= TimeSpan.Zero && age <= TimeSpan.FromMinutes(1);
					TextBlock textBlock = state;
					string text;
					if (flag2)
					{
						text = manualResult.Report is {} current
                        ? ServiceText.Label(current.Components.FirstOrDefault(x=>x.Service==(flag?"gateway":"youtube")))
                        : manualEndpointResult.Ok ? "Отвечает" : "Проверка не прошла";
					}
					else
					{
						text = "Данные устарели";
					}
					textBlock.Text = text;
					if (flag2)
					{
						SetServiceState(state,manualEndpointResult.Ok);
					}
					caption.Text = (flag ? "gateway.discord.gg · HELLO/ACK" : "www.youtube.com/generate_204 · HTTPS 204") + " · " + Age(manualEndpointResult.MeasuredAt);
					if (flag)
					{
                        ShowGatewayRtt(flag2 && manualEndpointResult.Ok ? manualEndpointResult.GatewayRttMs : null);
					}
				}
				else if (_gatewayStatus == "checking")
				{
					state.Text = "Проверка в процессе";
					caption.Text = check + " · нового результата пока нет";
				}
				else
				{
					RecoveryReport? serviceReport = _serviceReport;
					RecoverySample[] array = (((object)serviceReport != null && serviceReport.After.Any((RecoverySample x) => x.Endpoint == endpoint)) ? _serviceReport.After : (_serviceReport?.Before ?? Array.Empty<RecoverySample>())).Where((RecoverySample x) => x.Endpoint == endpoint && x.MeasuredAt <= DateTimeOffset.UtcNow).ToArray();
					if (array.Length != 0)
					{
						DateTimeOffset dateTimeOffset = array.Max((RecoverySample x) => x.MeasuredAt);
						bool flag3 = DateTimeOffset.UtcNow - dateTimeOffset <= TimeSpan.FromMinutes(1L);
						int num = array.Count((RecoverySample x) => x.Ok);
						TextBlock textBlock2 = state;
						string text2;
						if (flag3)
						{
							if (num == array.Length)
							{
								text2 = "Отвечает";
							}
							else
							{
								text2 = ((num == 0) ? "Не ответил" : "Нестабильно");
							}
						}
						else
						{
							text2 = "Данные устарели";
						}
						textBlock2.Text = text2;
						if (flag3)
						{
							state.Foreground = new SolidColorBrush((num == array.Length) ? Color.FromRgb(167, 239, 133) : Color.FromRgb(241, 196, 130));
						}
						if (flag3 && num == array.Length && probeName == "gateway")
						{
							RecoveryReport serviceReport2 = _serviceReport;
							if ((object)serviceReport2 != null && serviceReport2.Status == "gateway-confirmed" && serviceReport2.Applied && serviceReport2.Committed)
							{
								state.Text = "Отвечает";
							}
						}
						caption.Text = check + " · " + Age(dateTimeOffset) + $" · ответов {num}/{array.Length}";
					}
					else
					{
						ProbeResult probeResult = _serviceSnapshot?.Probes.FirstOrDefault((ProbeResult x) => x.Name == probeName);
						state.Text = (((object)probeResult == null) ? "Не измерено" : "Нет свежих данных");
						caption.Text = check + (((object)probeResult == null) ? " · не измерено" : (" · время замера неизвестно · последний результат: " + (probeResult.Ok ? "ответ получен" : "ответ не получен")));
					}
				}
			}
		}
	}

	private static string Age(DateTimeOffset value)
	{
		double num = Math.Max(0.0, (DateTimeOffset.UtcNow - value).TotalSeconds);
		string value2;
		if (num < 60.0)
		{
			value2 = $"{num:0} с";
		}
		else
		{
			value2 = ((num < 3600.0) ? $"{Math.Floor(num / 60.0):0} мин" : $"{Math.Floor(num / 3600.0):0} ч");
		}
		return $"{value2} назад ({value.ToLocalTime():HH:mm:ss})";
	}

	private void RefreshAge()
	{
		bool flag = _trafficAt.HasValue && DateTimeOffset.UtcNow - _trafficAt.Value > TimeSpan.FromSeconds(10L);
		TextBlock trafficAge = TrafficAge;
		DateTimeOffset? trafficAt = _trafficAt;
		trafficAge.Text = ((!trafficAt.HasValue) ? "Трафик · не измерено" : ((flag ? "Данные устарели · " : "Обновлено · ") + Age(_trafficAt.Value)));
		TextBlock download = Download;
		double opacity = (Upload.Opacity = (flag ? 0.65 : 1.0));
		download.Opacity = opacity;
		TextBlock gatewayAge = GatewayAge;
		trafficAt = _gatewayAt;
		gatewayAge.Text = "gateway.discord.gg · TLS/WSS, HELLO/ACK · " + ((!trafficAt.HasValue) ? "не измерено" : Age(_gatewayAt.Value));
		bool flag2 = !_gatewayStale && _gatewayAt.HasValue && DateTimeOffset.UtcNow - _gatewayAt.Value > TimeSpan.FromMinutes(1L);
		if (flag2)
		{
			string gatewayStatus = _gatewayStatus;
			bool flag3 = ((gatewayStatus == "reachable" || gatewayStatus == "gateway-confirmed") ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			Evidence.Text = "Последний результат: " + GatewayState.Text.ToLowerInvariant() + ". Нового подтверждения пока нет.";
			GatewayState.Text = "Данные устарели";
			GatewayState.Foreground = new SolidColorBrush(Color.FromRgb(156, 175, 159));
			_gatewayStale = true;
		}
		RefreshServices();
	}

}

