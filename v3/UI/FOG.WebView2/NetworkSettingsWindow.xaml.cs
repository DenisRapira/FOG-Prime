using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace FOG.WebView2;

public partial class NetworkSettingsWindow : Window, IComponentConnector
{
	private readonly Func<IReadOnlyList<AdapterView>> _read;

	private readonly Action<string> _copy;

	private readonly Action<string> _open;

	private bool _ownerClosing;

	private IReadOnlyList<AdapterView> _adapters = Array.Empty<AdapterView>();

	private int _adapterPage;

	private bool _compact;

	private readonly IRecoveryPlatform _recoveryPlatform;

	private readonly ConnectionRecovery _recovery;

	private readonly Func<string, bool> _confirm;

	private CancellationTokenSource? _recoveryRun;

	private readonly List<(string Label, string Value)> _rows = new List<(string, string)>();

	internal NetworkSettingsWindow(Func<IReadOnlyList<AdapterView>>? read = null, Action<string>? copy = null, Action<string>? open = null, IRecoveryPlatform? recovery = null, Func<string, bool>? confirm = null)
	{
		InitializeComponent();
        GlassMotion.Attach(this,RecoverConnection,ClearDns,SummaryAction);
		SizeChanged += (object _, SizeChangedEventArgs e) =>
		{
			ApplyCompactLayout(e.NewSize.Height < 596);
			bool narrow = e.NewSize.Width < 416;
			double inset = narrow ? 16 : 22;
			SettingsBody.Margin = new Thickness(inset, _compact ? 8 : 16, inset, _compact ? 6 : 16);
			SettingsTitle.FontSize = narrow ? 21 : 24;

			SummaryAction.FontSize = WindowsAction.FontSize = narrow ? 12 : 13;
			SummaryAction.Padding = new Thickness(narrow ? 7 : 10, 8, narrow ? 7 : 10, 8);
		};
		_read = read ?? new Func<IReadOnlyList<AdapterView>>(WindowsAdapterView.Read);
		_copy = copy ?? new Action<string>(Clipboard.SetText);
		_open = open ?? ((Action<string>)((string uri) =>
		{
			Process.Start(new ProcessStartInfo(uri)
			{
				UseShellExecute = true
			});
		}));
		_recoveryPlatform = recovery ?? new WindowsRecoveryPlatform();
		_recovery = new ConnectionRecovery(_recoveryPlatform);
		_confirm = confirm ?? ((Func<string, bool>)((string message) => MessageBox.Show(this, message, "FOG Prime · Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Exclamation, MessageBoxResult.No) == MessageBoxResult.Yes));
		Closing += (object? _, CancelEventArgs e) =>
		{
			_recoveryRun?.Cancel();
			if (!_ownerClosing)
			{
				e.Cancel = true;
				Hide();
			}
		};
	}

	private void ApplyCompactLayout(bool compact)
	{
		if (_compact == compact)
		{
			return;
		}
		_compact = compact;
		SettingsHeader.Margin = new Thickness(0.0, 0.0, 0.0, compact ? 6 : 14);
		TextBlock settingsSubtitle = SettingsSubtitle;
		TextBlock statusCaption = StatusCaption;
		Visibility visibility = (LinkCaption.Visibility = (compact ? Visibility.Collapsed : Visibility.Visible));
		Visibility visibility3 = (statusCaption.Visibility = visibility);
		settingsSubtitle.Visibility = visibility3;
		AdapterStatus.Margin = (compact ? new Thickness(0.0, 0.0, 12.0, 0.0) : new Thickness(0.0, 4.0, 12.0, 0.0));
		LinkSpeed.Margin = (compact ? new Thickness(0.0) : new Thickness(0.0, 4.0, 0.0, 0.0));
		LinkRow.Margin = (compact ? new Thickness(0.0, 6.0, 0.0, 6.0) : new Thickness(0.0, 14.0, 0.0, 12.0));
		foreach (Grid item in Values.Children.OfType<Grid>())
		{
			item.Height = (compact ? 40 : 44);
			foreach (Button item2 in from x in item.Children.OfType<Button>()
				where object.Equals(x.Tag, "copy")
				select x)
			{
				item2.Padding = (compact ? new Thickness(6.0, 4.0, 6.0, 4.0) : new Thickness(10.0, 8.0, 10.0, 8.0));
				item2.MinHeight = (compact ? 30 : 32);
			}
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
		_ownerClosing = true;
		Close();
	}

	internal void RefreshAdapters()
	{
		string old = (Adapters.SelectedItem as AdapterView)?.Id;
		_adapters = _read();
		AdapterView selected = _adapters.FirstOrDefault((AdapterView x) => x.Id == old) ?? _adapters.FirstOrDefault((AdapterView x) => x.Primary) ?? _adapters.FirstOrDefault();
		_adapterPage = (((object)selected != null) ? (Array.FindIndex(_adapters.ToArray(), (AdapterView x) => x.Id == selected.Id) / 3) : 0);
		ShowAdapterPage(selected);
	}

	private void ShowAdapterPage(AdapterView? selected = null)
	{
		AdapterView[] array = _adapters.Skip(_adapterPage * 3).Take(3).ToArray();
		Adapters.ItemsSource = array;
		Adapters.SelectedItem = selected ?? array.FirstOrDefault();
		Adapters.IsEnabled = array.Length != 0;
		Button previousAdapters = PreviousAdapters;
		Visibility visibility = (NextAdapters.Visibility = ((_adapters.Count <= 3) ? Visibility.Collapsed : Visibility.Visible));
		previousAdapters.Visibility = visibility;
		PreviousAdapters.IsEnabled = _adapterPage > 0;
		NextAdapters.IsEnabled = (_adapterPage + 1) * 3 < _adapters.Count;
		Render();
	}

	private void PreviousAdapterPage(object sender, RoutedEventArgs e)
	{
		if (_adapterPage > 0)
		{
			_adapterPage--;
			ShowAdapterPage();
		}
	}

	private void NextAdapterPage(object sender, RoutedEventArgs e)
	{
		if ((_adapterPage + 1) * 3 < _adapters.Count)
		{
			_adapterPage++;
			ShowAdapterPage();
		}
	}

	private void AdapterChanged(object sender, SelectionChangedEventArgs e)
	{
		Render();
	}

	private void Render()
	{
		if (Values == null)
		{
			return;
		}
		AdapterView adapterView = Adapters.SelectedItem as AdapterView;
		_rows.Clear();
		_rows.AddRange(new (string, string)[7]
		{
			("Состояние", adapterView?.Status ?? "Нет данных"),
			("Скорость линка · не скорость интернета", adapterView?.Link ?? "Нет данных"),
			("IPv4", AdapterView.Addresses(adapterView?.IPv4)),
			("IPv6", AdapterView.Addresses(adapterView?.IPv6)),
			("Назначение IPv4", adapterView?.Assignment ?? "Нет данных"),
			("Шлюз", AdapterView.Addresses(adapterView?.Gateway)),
			("DNS", AdapterView.Addresses(adapterView?.Dns))
		});
		Values.Children.Clear();
		AdapterStatus.Text = adapterView?.Status ?? "Нет данных";
		LinkSpeed.Text = adapterView?.Link ?? "Нет данных";
		foreach (var item2 in _rows.Skip(2))
		{
			string item = item2.Label;
			string value = item2.Value;
			Grid grid = new Grid
			{
				Height = (_compact ? 40 : 44)
			};
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = GridLength.Auto
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition());
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = GridLength.Auto
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = GridLength.Auto
			});
			TextBlock element = new TextBlock
			{
				Text = item,
				Foreground = new SolidColorBrush(Color.FromRgb(174, 179, 180)),
				FontSize = 13.0,
				VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0,0,12,0),
				TextWrapping = TextWrapping.Wrap
			};
			string[] entries = value.Split(new string[1] { Environment.NewLine }, StringSplitOptions.None);
			int index = 0;
			TextBlock text = new TextBlock
			{
				Text = entries[0],
				ToolTip = value,
				TextWrapping = TextWrapping.Wrap,
				TextTrimming = TextTrimming.CharacterEllipsis,
				Foreground = Foreground,
				VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right,
                Padding = new Thickness(0,0,12,0),
				FontSize = 13.0,
				MaxHeight = 40.0
			};
			AutomationProperties.SetName(text, item);
			Button next = new Button
			{
				Content = ((entries.Length > 1) ? ("1/" + entries.Length) : ""),
				FontSize = 11.0,
				Visibility = ((entries.Length <= 1) ? Visibility.Collapsed : Visibility.Visible),
				Padding = new Thickness(5.0),
				ToolTip = "Следующий адрес: " + item,
				VerticalAlignment = VerticalAlignment.Center,
				MinHeight = 30.0
			};
			AutomationProperties.SetName(next, "Следующий адрес: " + item);
			next.Click += (object _, RoutedEventArgs _) =>
			{
				index = (index + 1) % entries.Length;
				text.Text = entries[index];
				next.Content = index + 1 + "/" + entries.Length;
			};
			Button button = new Button
			{
				Content = "\ue8c8",
				FontFamily = new FontFamily("Segoe MDL2 Assets"),
				ToolTip = "Скопировать: " + item,
				VerticalAlignment = VerticalAlignment.Center,
				MinWidth = 34.0,
                Margin = new Thickness(4,0,0,0),
				MinHeight = (_compact ? 30 : 32),
				Padding = (_compact ? new Thickness(6.0, 4.0, 6.0, 4.0) : new Thickness(10.0, 8.0, 10.0, 8.0)),
				Tag = "copy"
			};
			AutomationProperties.SetName(button, "Скопировать: " + item);
			button.Click += (object _, RoutedEventArgs _) =>
			{
				Copy(value);
			};
			Grid.SetColumn(text, 1);
			Grid.SetColumn(next, 2);
			Grid.SetColumn(button, 3);
			grid.Children.Add(element);
			grid.Children.Add(text);
			grid.Children.Add(next);
			grid.Children.Add(button);
			Values.Children.Add(grid);
		}
	}

    private async void RecoverConnectionClick(object sender, RoutedEventArgs e) =>
        await RunRecovery(async (adapter,token) => RecoveryStatus.Text=await _recovery.RunAsync(adapter,false,_confirm,token));

    private async void ClearDnsClick(object sender, RoutedEventArgs e) =>
        await RunRecovery(async (adapter,token) => RecoveryStatus.Text=await _recovery.RunAsync(adapter,true,_confirm,token));

    private async Task RunRecovery(Func<AdapterView,CancellationToken,Task> action)
    {
        if (_ownerClosing || _recoveryRun!=null) return;
        using var run=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        _recoveryRun=run;
        RecoverConnection.IsEnabled=ClearDns.IsEnabled=RecoveryMore.IsEnabled=false;
        RecoveryStatus.Text="Проверяем подключение…";
        try
        {
            await Task.Yield();
            run.Token.ThrowIfCancellationRequested();
            var active=_read().Where(a=>a.Primary && a.Status=="Подключён").ToArray();
            if (active.Length!=1) { RecoveryStatus.Text="Активная сеть не определена."; return; }
            await action(active[0],run.Token);
        }
        catch(OperationCanceledException) { RecoveryStatus.Text="Операция отменена или истекло время."; }
        catch(UnauthorizedAccessException) { RecoveryStatus.Text="Недостаточно прав."; }
        catch(Exception ex)
        {
            DiagnosticLog.Write("UI","Network tool failed",ex);
            RecoveryStatus.Text="Операция не завершена.";
        }
        finally
        {
            _recoveryRun=null;
            RecoverConnection.IsEnabled=ClearDns.IsEnabled=RecoveryMore.IsEnabled=true;
            if(IsVisible) GlassMotion.Pulse(RecoveryStatus);
        }
    }

    private async void ProxyDetailsClick(object sender, RoutedEventArgs e)
	{
		await RunRecovery(async (AdapterView _, CancellationToken token) =>
		{
			if (!(_recoveryPlatform is WindowsRecoveryPlatform windowsRecoveryPlatform))
			{
				RecoveryStatus.Text = "Прокси на этом стенде не измеряется.";
			}
			else
			{
				MessageBox.Show(this, await windowsRecoveryPlatform.ReadProxySummaryAsync(token), "FOG Prime · Прокси Windows", MessageBoxButton.OK, MessageBoxImage.Asterisk);
				RecoveryStatus.Text = "Настройки прокси прочитаны; ничего не менялось.";
			}
		});
	}

	internal string SummaryText()
	{
		return "FOG Prime · " + (Adapters.SelectedItem?.ToString() ?? "Адаптер не определён") + Environment.NewLine + string.Join(Environment.NewLine, _rows.Select(((string Label, string Value) x) => x.Label + ": " + x.Value));
	}

	private void Copy(string value)
	{
		try
		{
			_copy(value);
			Notice.Text = "Скопировано в буфер обмена";
		}
		catch (ExternalException)
		{
			Notice.Text = "Буфер обмена занят. Повторите копирование.";
		}
	}

	private void CopySummary(object sender, RoutedEventArgs e)
	{
		Copy(SummaryText());
	}

	private void OpenWindows(object sender, RoutedEventArgs e)
	{
		string text = (Adapters.SelectedItem as AdapterView)?.Kind;
		try
		{
			Action<string> open = _open;
			string obj;
			if (text == "Wireless80211")
			{
				obj = "ms-settings:network-wifi";
			}
			else
			{
				obj = ((text == "Ethernet") ? "ms-settings:network-ethernet" : "ms-settings:network-status");
			}
			open(obj);
		}
		catch (Exception ex) when ((ex is Win32Exception || ex is InvalidOperationException) ? true : false)
		{
			Notice.Text = "Не удалось открыть настройки Windows.";
		}
	}
}
