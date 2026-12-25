using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using FOG.Protocol;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace FOG.WebView2;

public partial class MainWindow : Window, IComponentConnector
{
	private readonly JsonSerializerOptions _json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
	{
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};

	private readonly AgentClient _agentClient = new AgentClient();

	private readonly UpdateChecker _updateChecker = new UpdateChecker();

	private readonly ConnectionPresentation _presentation = new ConnectionPresentation();

	private readonly PassiveTrafficMonitor _traffic = new PassiveTrafficMonitor(PassiveTrafficMonitor.ReadWindowsInterface);

	private DiagnosticsWindow? _diagnostics;

	private NetworkSettingsWindow? _networkSettings;

	private AgentSnapshot? _diagnosticSnapshot;

	private readonly DispatcherTimer _trafficTimer = new DispatcherTimer
	{
		Interval = TimeSpan.FromSeconds(2L)
	};

	private readonly SemaphoreSlim _primeGate = new SemaphoreSlim(1, 1);

	private readonly SemaphoreSlim _monitorWake = new SemaphoreSlim(0, 1);

	private string _monitorStatus = "checking";

	private string? _lastPrimeEnvelope;

	private string? _lastVpnEnvelope;

	private bool _gameFilterEnabled;

	private bool _gameFilterBusy;

	private readonly CancellationTokenSource _monitorCancellation = new CancellationTokenSource();

	private bool _primeStarted;

	private bool _monitorStarted;

	private bool _shutdownComplete;

	private bool _shutdownInProgress;

	private bool _autoStartRequested;
	private bool _modePaused;
	private string? _lastTransportLog;
	private readonly RetryWindow _restart = new();
	private int _statusFailures;
	private long _nextStatus;
	private int _trafficGeneration;
	private bool _sampling;
	private PrimePayload? _cachedPrime;
	private VpnPayload? _cachedVpn;
	private string? _primeJson, _vpnJson;
	private int _modeGeneration;

	private Uri? _pendingUpdatePage;

	private CoreWebView2? _webView;

	private bool _recoveringBrowser;

	private int _browserRecoveryAttempts;

	private BrowserSleepController? _browserSleep;

	private bool _browserDocumentReady;

	private readonly Dictionary<string, string> _pendingBrowserMessages = new Dictionary<string, string>(StringComparer.Ordinal);

	private bool _recoveryCheckBusy;

	internal SideDock Panels { get; }

	public MainWindow()
	{
		InitializeComponent();
		Panels = new SideDock(this);
		Title = "FOG Prime " + ApplicationVersion.Short;
		Loaded += OnLoaded;
		Closing += OnClosing;
		StateChanged += OnWindowStateChanged;
		_trafficTimer.Tick += (object? _, EventArgs _) =>
		{
			PublishTraffic();
		};
	}

	private void OnMaximizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

	private void OnMinimizeClick(object sender, RoutedEventArgs e)
	{
		WindowState = WindowState.Minimized;
	}

	private void OnCloseClick(object sender, RoutedEventArgs e)
	{
		Close();
	}

	private async void OnWindowStateChanged(object? sender, EventArgs e)
	{
		UpdateTrafficActivity();
		WakeMonitor();
		await UpdateBrowserSleepAsync();
	}

	private void OpenDiagnostics()
	{
		if (_shutdownInProgress)
		{
			return;
		}
		if (_diagnostics == null)
		{
			_diagnostics = new DiagnosticsWindow(_agentClient.CheckServicesAsync)
			{
				Owner = this
			};
			_diagnostics.IsVisibleChanged += (object _, DependencyPropertyChangedEventArgs _) =>
			{
				UpdateTrafficActivity();
			};
			_diagnostics.StateChanged += (object? _, EventArgs _) =>
			{
				UpdateTrafficActivity();
			};
		}
		if (_diagnostics.WindowState == WindowState.Minimized)
		{
			_diagnostics.WindowState = WindowState.Normal;
		}
		Panels.Open(_diagnostics, left: true);
		_diagnostics.DisplaySnapshot(_diagnosticSnapshot);
		_diagnostics.Activate();
		UpdateTrafficActivity();
	}

	private void OpenNetworkSettings()
	{
		if (!_shutdownInProgress)
		{
			if (_networkSettings == null)
			{
				_networkSettings = new NetworkSettingsWindow
				{
					Owner = this
				};
			}
			_networkSettings.RefreshAdapters();
			if (_networkSettings.WindowState == WindowState.Minimized)
			{
				_networkSettings.WindowState = WindowState.Normal;
			}
			Panels.Open(_networkSettings, left: false);
			_networkSettings.Activate();
		}
	}

	private void UpdateTrafficActivity()
	{
		int num;
		if (!_shutdownInProgress && WindowState != WindowState.Minimized)
		{
			DiagnosticsWindow diagnostics = _diagnostics;
			num = ((diagnostics != null && diagnostics.IsVisible && diagnostics.WindowState != WindowState.Minimized) ? 1 : 0);
		}
		else
		{
			num = 0;
		}
		bool flag = (byte)num != 0;
		if (_trafficTimer.IsEnabled != flag)
		{
			_trafficGeneration++;
			_traffic.SetPaused(!flag);
			_trafficTimer.IsEnabled = flag;
			if (flag)
			{
				PublishTraffic();
			}
		}
	}

	private async void PublishTraffic()
	{
		if (_sampling || !_trafficTimer.IsEnabled || _shutdownInProgress || WindowState == WindowState.Minimized) return;
		int generation = _trafficGeneration;
		_sampling = true;
		try
		{
			var counters = await Task.Run(PassiveTrafficMonitor.ReadWindowsInterface);
			if (!_shutdownInProgress && generation == _trafficGeneration && _trafficTimer.IsEnabled)
				_diagnostics?.DisplayTraffic(_traffic.SampleCounters(counters));
		}
		catch (Exception ex) { DiagnosticLog.Write("UI", "Traffic sample unavailable", ex); }
		finally { _sampling = false; }
	}

	private async Task UpdateBrowserSleepAsync()
	{
		if (_shutdownInProgress || !_browserDocumentReady || _webView == null || _browserSleep == null)
		{
			return;
		}
		bool flag = WindowState == WindowState.Minimized;
		BrowserSleepController browserSleep = _browserSleep;
		try
		{
			Browser.Visibility = (flag ? Visibility.Hidden : Visibility.Visible);
			Task task = browserSleep.SetMinimizedAsync(flag);
			if (!flag)
			{
				FlushBrowserMessages();
			}
			await task;
		}
		catch (Exception ex) when ((ex is InvalidOperationException || ex is COMException) ? true : false)
		{
			DiagnosticLog.Write("UI", "WebView2 sleep transition failed", ex);
		}
	}

	private void FlushBrowserMessages()
	{
		KeyValuePair<string, string>[] array = _pendingBrowserMessages.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			var (text3, envelope) = array[i];
			DeliverBrowserMessage(text3, envelope);
			_pendingBrowserMessages.Remove(text3);
		}
		WakeMonitor();
	}

	private async void OnClosing(object? sender, CancelEventArgs e)
	{
		if (_shutdownComplete)
		{
			return;
		}
		e.Cancel = true;
		if (_shutdownInProgress)
		{
			return;
		}
		_shutdownInProgress = true;
		Panels.Shutdown();
		_diagnostics?.CloseForOwner();
		_networkSettings?.CloseForOwner();
		_trafficTimer.Stop();
		_traffic.SetPaused(paused: true);
		_autoStartRequested = false;
		_monitorCancellation.Cancel();
		using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40L));
		try
		{
			await _agentClient.ShutdownAsync(timeout.Token);
		}
		catch (Exception exception)
		{
			DiagnosticLog.Write("UI", "Agent shutdown failed", exception);
		}
		finally
		{
			DisposeBrowser();
			_updateChecker.Dispose();
			_monitorCancellation.Dispose();
			_shutdownComplete = true;
			Dispatcher.BeginInvoke(new Action(Close));
		}
	}

	private async void OnLoaded(object sender, RoutedEventArgs e)
	{
		try
		{
			await InitializeBrowserAsync();
		}
		catch (Exception exception)
		{
			DiagnosticLog.Write("UI", "WebView2 initialization failed", exception);
			ShowBrowserFailure();
		}
	}

	private async Task InitializeBrowserAsync()
	{
		string userDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOG Prime", "WebView2Profile");
		CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
		if (_shutdownInProgress)
		{
			return;
		}
		await Browser.EnsureCoreWebView2Async(environment);
		if (_shutdownInProgress)
		{
			return;
		}
		_webView = Browser.CoreWebView2;
		CoreWebView2 view = _webView;
		_browserSleep = new BrowserSleepController(async () =>
		{
			if (_shutdownInProgress || view != _webView)
			{
				return false;
			}
			bool flag = await view.TrySuspendAsync();
			if (!_shutdownInProgress && view == _webView)
			{
				DiagnosticLog.Write("UI", $"WebView2 sleep requested; accepted={flag}");
			}
			return flag;
		}, () =>
		{
			if (!_shutdownInProgress && view == _webView)
			{
				view.Resume();
			}
		});
		_webView.ProcessFailed += OnBrowserProcessFailed;
		Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
		Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
		Browser.CoreWebView2.Settings.AreHostObjectsAllowed = false;
		Browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
		Browser.CoreWebView2.Settings.IsZoomControlEnabled = false;
		Browser.CoreWebView2.NavigationCompleted += OnInitialNavigationCompleted;
		Browser.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
		Browser.CoreWebView2.PermissionRequested += OnPermissionRequested;
		Browser.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
		using Stream stream = typeof(MainWindow).Assembly.GetManifestResourceStream("FOG.WebView2.wwwroot.index.html") ?? throw new InvalidOperationException("Embedded interface was not found.");
		using StreamReader reader = new StreamReader(stream, Encoding.UTF8);
		Microsoft.Web.WebView2.Wpf.WebView2 browser = Browser;
		browser.NavigateToString(await reader.ReadToEndAsync());
		DiagnosticLog.Write("UI", "WebView2 interface initialized");
	}

	private void DisposeBrowser()
	{
		_browserSleep?.Dispose();
		_browserSleep = null;
		_browserDocumentReady = false;
		_pendingBrowserMessages.Clear();
		CoreWebView2 webView = _webView;
		_webView = null;
		try
		{
			if (webView != null)
			{
				webView.ProcessFailed -= OnBrowserProcessFailed;
				webView.NavigationCompleted -= OnInitialNavigationCompleted;
				webView.NavigationStarting -= OnNavigationStarting;
				webView.NewWindowRequested -= OnNewWindowRequested;
				webView.PermissionRequested -= OnPermissionRequested;
				webView.WebMessageReceived -= OnWebMessageReceived;
			}
		}
		catch (Exception exception)
		{
			DiagnosticLog.Write("UI", "WebView2 event cleanup failed", exception);
		}
		finally
		{
			try
			{
				Browser.Dispose();
			}
			catch (Exception exception2)
			{
				DiagnosticLog.Write("UI", "WebView2 disposal failed", exception2);
			}
		}
	}

	private void OnBrowserProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
	{
		if (sender == _webView && !_shutdownInProgress)
		{
			DiagnosticLog.Write("UI", $"WebView2 process failure: kind={e.ProcessFailedKind}; reason={e.Reason}; exit={e.ExitCode}");
			CoreWebView2ProcessFailedKind processFailedKind = e.ProcessFailedKind;
			if ((uint)processFailedKind <= 2u)
			{
				RecoverBrowserAsync();
			}
		}
	}

	private async Task RecoverBrowserAsync()
	{
		if (_shutdownInProgress || _recoveringBrowser)
		{
			return;
		}
		_recoveringBrowser = true;
		try
		{
			if (++_browserRecoveryAttempts > 2)
			{
				ShowBrowserFailure();
				return;
			}
			await Dispatcher.Yield();
			if (!_shutdownInProgress)
			{
				Grid grid = (Grid)Browser.Parent;
				DisposeBrowser();
				grid.Children.Remove(Browser);
				Browser = new Microsoft.Web.WebView2.Wpf.WebView2
				{
					DefaultBackgroundColor = Color.FromArgb(16, 18, 18)
				};
				Grid.SetRow(Browser, 1);
				grid.Children.Add(Browser);
				await InitializeBrowserAsync();
				DiagnosticLog.Write("UI", "WebView2 recreated; existing Agent session preserved");
			}
		}
		catch (Exception exception)
		{
			DiagnosticLog.Write("UI", "WebView2 recovery failed", exception);
			if (!_shutdownInProgress)
			{
				ShowBrowserFailure();
			}
		}
		finally
		{
			_recoveringBrowser = false;
		}
	}

	private void ShowBrowserFailure()
	{
		if (!_shutdownInProgress)
		{
			MessageBox.Show(this, "Не удалось восстановить интерфейс FOG. Приложение будет закрыто. Подробности сохранены в журнале.", "FOG Prime", MessageBoxButton.OK, MessageBoxImage.Hand);
			Close();
		}
	}

	private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
	{
		try
		{
			if (!string.Equals(e.Source, "about:blank", StringComparison.OrdinalIgnoreCase) || e.WebMessageAsJson.Length > 4096)
			{
				return;
			}
			using JsonDocument document = JsonDocument.Parse(e.WebMessageAsJson);
			if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("command", out var value) || value.ValueKind != JsonValueKind.String)
			{
				return;
			}
			string command = value.GetString();
			if (command == "ready")
			{
				_lastPrimeEnvelope = null;
				_lastVpnEnvelope = null;
				_pendingBrowserMessages.Clear();
				_browserDocumentReady = true;
				await PostAsync("version", new
				{
					version = ApplicationVersion.Short,
					full = ApplicationVersion.Full
				});
				UpdateBrowserSleepAsync();
			}
			if (command == "stopNetworkMode")
			{
				await StopNetworkModeAsync(_agentClient.SendAsync);
				return;
			}
			if (command == "startNetworkMode")
			{
				await RunPrimeAsync(autoStart: true, restart: false);
				return;
			}
			string text = command;
			if (text == null)
			{
				return;
			}
			switch (text.Length)
			{
			case 5:
				switch (text[0])
				{
				case 'r':
					if (!(text == "ready"))
					{
						break;
					}
					if (_primeStarted)
					{
						await RenderSnapshotAsync((await _agentClient.SendAsync("status", _monitorCancellation.Token)).Snapshot, null);
						if ((object)_pendingUpdatePage != null)
						{
							CheckForUpdatesAsync(_monitorCancellation.Token);
						}
					}
					else if (!_primeStarted)
					{
						_primeStarted = true;
						await RunPrimeAsync(!IsAutoStartDisabled());
						CheckForUpdatesAsync(_monitorCancellation.Token);
					}
					break;
				case 'c':
					if (text == "close")
					{
						Close();
					}
					break;
				}
				break;
			case 16:
				switch (text[0])
				{
				case 't':
					if (text == "toggleGameFilter")
					{
						await ToggleGameFilterAsync();
					}
					break;
				case 'c':
					if (text == "copyBuildVersion")
					{
						try
						{
							Clipboard.SetText(ApplicationVersion.Full);
							await PostAsync("versionCopied", new
							{
								copied = true
							});
						}
						catch (ExternalException exception)
						{
							DiagnosticLog.Write("UI", "Build version clipboard is busy", exception);
							await PostAsync("versionCopied", new
							{
								copied = false
							});
						}
					}
					break;
				}
				break;
			case 8:
				if (text == "runPrime")
				{
					await RunPrimeAsync(autoStart: true, restart: true);
				}
				break;
			case 20:
				if (text == "checkDiscordRecovery")
				{
					await CheckDiscordRecoveryAsync();
				}
				break;
			case 15:
				if (text == "openDiagnostics")
				{
					OpenDiagnostics();
				}
				break;
			case 19:
				if (text == "openNetworkSettings")
				{
					OpenNetworkSettings();
				}
				break;
			case 10:
				if (text == "openUpdate" && (object)_pendingUpdatePage != null)
				{
					OpenUpdatePage(_pendingUpdatePage);
				}
				break;
			}
		}
		catch (Exception exception2)
		{
			DiagnosticLog.Write("UI", "Interface command failed", exception2);
			await PostAsync("prime", new PrimePayload("needsAttention", "Не удалось подключиться", "Попробуйте ещё раз.", 0, null, Array.Empty<CheckItem>(), _gameFilterEnabled, _gameFilterBusy));
		}
	}

	private static void OnInitialNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
	{
		if (sender is CoreWebView2 coreWebView)
		{
			coreWebView.NavigationCompleted -= OnInitialNavigationCompleted;
			coreWebView.NavigationStarting += OnNavigationStarting;
		}
	}

	private static void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
	{
		if (!string.Equals(e.Uri, "about:blank", StringComparison.OrdinalIgnoreCase))
		{
			e.Cancel = true;
		}
	}

	private static void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
	{
		e.Handled = true;
	}

	private static void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
	{
		e.State = CoreWebView2PermissionState.Deny;
	}

	private async Task ToggleGameFilterAsync()
	{
		if (!(await _primeGate.WaitAsync(0)))
		{
			return;
		}
		_gameFilterBusy = true;
		WakeMonitor();
		try
		{
			await RenderSnapshotAsync(null, null);
			AgentResponse agentResponse = await _agentClient.SendAsync(_gameFilterEnabled ? "game-filter-off" : "game-filter-on", _monitorCancellation.Token);
			if (!agentResponse.Ok)
			{
				throw new InvalidOperationException(agentResponse.Message);
			}
			_presentation.Reset();
			await RenderSnapshotAsync(agentResponse.Snapshot, null);
		}
		finally
		{
			_gameFilterBusy = false;
			_primeGate.Release();
			if (!_monitorCancellation.IsCancellationRequested)
			{
				await RenderSnapshotAsync((await _agentClient.SendAsync("status", _monitorCancellation.Token)).Snapshot, null);
			}
		}
	}

	private async Task RunPrimeAsync(bool autoStart, bool restart = false)
	{
		if (!(await _primeGate.WaitAsync(0)))
		{
			return;
		}
		try
		{
			if (autoStart) { _modeGeneration++; _modePaused = false; _restart.Reset(); _statusFailures = 0; _nextStatus = 0; }
			_autoStartRequested |= autoStart;
			WakeMonitor();
			_presentation.Reset();
			_presentation.Present(null);
			await PostAsync("prime", new PrimePayload("checking", "Подключаемся", "Это займёт немного времени.", 0, null, Array.Empty<CheckItem>(), _gameFilterEnabled, GameFilterBusy: true));
			DiagnosticsPayload diagnostics = BuildDiagnostics();
			if (diagnostics.Summary.Fail > 0)
			{
                var failed=diagnostics.Checks.First(check=>check.Status=="fail").Name;
                DiagnosticLog.Write("UI","Startup prerequisite failed: "+failed);
                await PostAsync("prime", new PrimePayload("needsAttention", "Не удалось запустить FOG",
                    ConnectionPresentation.PrerequisiteMessage(failed), 0, null, Array.Empty<CheckItem>(), _gameFilterEnabled));
				return;
			}
			await PostAsync("prime", new PrimePayload("starting", "Подключаемся", "Это займёт немного времени.", 0, null, Array.Empty<CheckItem>(), _gameFilterEnabled, GameFilterBusy: true));
			StartMonitor();
			AgentResponse response;
			try
			{
				bool preserve = restart && _diagnosticSnapshot is { EngineRunning:true } or { TransportMode:"direct" };
                response = await _agentClient.SendAsync(autoStart && !preserve ? "start" : "recheck", _monitorCancellation.Token);
                if (!ConnectionPresentation.HasSnapshot(response))
                    throw new System.IO.InvalidDataException("Agent did not confirm startup.");
			}
			catch (Exception exception) when (!_monitorCancellation.IsCancellationRequested)
			{
				DiagnosticLog.Write("UI", "Initial Agent command failed", exception);
                await ReportCommandFailureAsync();
				return;
			}
			await RenderSnapshotAsync(response.Snapshot, diagnostics);
			StartMonitor();
		}
		finally
		{
			_primeGate.Release();
		}
	}

    private Task ReportCommandFailureAsync()
    {
        bool running = _diagnosticSnapshot is {EngineRunning:true} or {TransportMode:"direct"};
        var view=_presentation.CommandFailed();
        return PostAsync("prime",new PrimePayload(view.Status,view.Title,view.Message,0,null,Array.Empty<CheckItem>(),
            _gameFilterEnabled,CanStop:running && !_modePaused));
    }

	private void StartMonitor()
	{
		if (!_monitorStarted)
		{
			_monitorStarted = true;
			MonitorAsync(_monitorCancellation.Token);
		}
	}

	internal async Task StopNetworkModeAsync(Func<string, CancellationToken, Task<AgentResponse>> send)
	{
		if (_shutdownInProgress) return;
		var token = _monitorCancellation.Token;
		await _primeGate.WaitAsync(token);
		try
		{
			if (_shutdownInProgress || _modePaused) return;
			_modeGeneration++;
			_autoStartRequested = false;
			await PostAsync("prime", new PrimePayload("stopping", "Выключаем режим", "Окно останется открытым.", 0, null, Array.Empty<CheckItem>(), _gameFilterEnabled, GameFilterBusy: true));
			var response = await send("stop", token);
			if (!response.Ok || response.Snapshot is not { State: "stopped", EngineRunning: false } stopped)
				throw new InvalidOperationException("Agent did not confirm stopped state.");
			_modePaused = true;
			_presentation.Reset();
			await RenderSnapshotAsync(stopped, null);
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
		}
		catch (Exception ex)
		{
			DiagnosticLog.Write("UI", "Network mode stop was not confirmed", ex);
			await PostAsync("prime", new PrimePayload("needsAttention", "Остановка не подтверждена", "FOG не будет перезапускать режим сам.", 0, null, Array.Empty<CheckItem>(), _gameFilterEnabled));
		}
		finally
		{
			_primeGate.Release();
			if (_modePaused) WakeMonitor();
		}
	}

	private async Task MonitorAsync(CancellationToken cancellationToken)
	{
		while (!cancellationToken.IsCancellationRequested)
		{
			int generation = _modeGeneration;
			try
			{
				await _monitorWake.WaitAsync(GetMonitorInterval(), cancellationToken);
				if (_modePaused || _primeGate.CurrentCount == 0 || Environment.TickCount64 < _nextStatus) continue;
				generation = _modeGeneration;
				AgentResponse agentResponse = await _agentClient.SendAsync("status", cancellationToken);
				if (generation != _modeGeneration || _primeGate.CurrentCount == 0) continue;
				if (!agentResponse.Ok || agentResponse.Snapshot == null) throw new System.IO.InvalidDataException("Status unavailable");
				_statusFailures = 0;
				_nextStatus = 0;
				if (agentResponse.Snapshot.State == "ready" && agentResponse.Snapshot.ConnectionHealthy) _restart.Reset();
				if (_autoStartRequested && agentResponse.Snapshot.State == "stopped" &&
					_restart.TrySchedule(Environment.TickCount64) && await _primeGate.WaitAsync(0, cancellationToken))
				{
					try
					{
						if (generation != _modeGeneration || !_autoStartRequested) continue;
						DiagnosticLog.Write("UI", "Agent is stopped while automatic mode is requested; sending start again");
						agentResponse = await _agentClient.SendAsync("start", cancellationToken);
                        if (!ConnectionPresentation.HasSnapshot(agentResponse))
                        {
                            DiagnosticLog.Write("UI","Agent rejected automatic start");
                            await ReportCommandFailureAsync();
                            continue;
                        }
					}
					finally { _primeGate.Release(); }
				}
				if (generation == _modeGeneration && _primeGate.CurrentCount != 0)
					await RenderSnapshotAsync(agentResponse.Snapshot, null);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				break;
			}
			catch (Exception exception)
			{
				if (generation != _modeGeneration || _modePaused || _shutdownInProgress || _primeGate.CurrentCount == 0) continue;
				_statusFailures = Math.Min(5, _statusFailures + 1);
				_nextStatus = Environment.TickCount64 + (1000L << _statusFailures);
				if (_statusFailures <= 2) DiagnosticLog.Write("UI", "Agent status request failed", exception);
				if (_statusFailures == 1 && exception is TimeoutException) continue;
                await ReportCommandFailureAsync();
			}
		}
	}

	private void WakeMonitor()
	{
		Dispatcher.VerifyAccess();
		if (!_shutdownInProgress && _monitorWake.CurrentCount == 0)
		{
			_monitorWake.Release();
		}
	}

	private async Task CheckDiscordRecoveryAsync()
	{
		if (_recoveryCheckBusy)
		{
			return;
		}
		if (!(await _primeGate.WaitAsync(0)))
		{
			_diagnostics?.DisplayRecovery(null, "busy");
			return;
		}
		_recoveryCheckBusy = true;
		try
		{
			_diagnostics?.DisplayRecovery(null, "checking");
			AgentResponse agentResponse = await _agentClient.CheckDiscordRecoveryAsync(_monitorCancellation.Token);
			_diagnostics?.DisplayRecovery(agentResponse.Recovery);
		}
		catch (Exception)
		{
			_diagnostics?.DisplayRecovery(null, "failed");
		}
		finally
		{
			_recoveryCheckBusy = false;
			_primeGate.Release();
		}
	}

	private TimeSpan GetMonitorInterval()
	{
		Dispatcher.VerifyAccess();
		if (_modePaused) return Timeout.InfiniteTimeSpan;
		long remaining = _nextStatus - Environment.TickCount64;
		if (remaining > 0) return TimeSpan.FromMilliseconds(remaining);
		bool flag = _gameFilterBusy || _primeGate.CurrentCount == 0;
		if (!flag)
		{
			bool flag2;
			switch (_monitorStatus)
			{
			case "ready":
			case "vpnReady":
                case "partial":
			case "needsAttention":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2;
		}
		if (flag)
		{
			return TimeSpan.FromSeconds(1L);
		}
		return TimeSpan.FromSeconds((WindowState == WindowState.Minimized) ? 10 : 3);
	}

	private async Task RenderSnapshotAsync(AgentSnapshot? snapshot, DiagnosticsPayload? diagnostics)
	{
		_diagnosticSnapshot = snapshot;
		if (snapshot != null)
		{
            string summary = ConnectionPresentation.TransportSummary(snapshot);
			if (_lastTransportLog != summary)
			{
				_lastTransportLog = summary;
				DiagnosticLog.Write("Transport", summary);
			}
		}
		DiagnosticsWindow diagnostics2 = _diagnostics;
		if (diagnostics2 != null && diagnostics2.IsVisible && diagnostics2.WindowState != WindowState.Minimized && WindowState != WindowState.Minimized)
		{
			_diagnostics.DisplaySnapshot(snapshot);
		}
		if ((object)snapshot != null)
		{
			_gameFilterEnabled = snapshot.GameFilterEnabled;
		}
		bool active = !string.IsNullOrWhiteSpace(snapshot?.ActiveTunnel);
		ConnectionView view = _modePaused && snapshot?.EngineRunning != true
			? new ConnectionView("stopped", "Выключен", "Окно остаётся открытым.", 0)
			: _presentation.Present(snapshot);
		await PostAsync("vpn", new VpnPayload(active, snapshot?.ConnectionHealthy ?? false));
		await PostAsync("prime", new PrimePayload(view.Status, view.Title, view.Message, view.Progress, null, Array.Empty<CheckItem>(), _gameFilterEnabled, _gameFilterBusy,
            CanStop: !_modePaused && (snapshot?.EngineRunning == true || snapshot?.TransportMode == "direct")));
	}

	private async Task CheckForUpdatesAsync(CancellationToken cancellationToken)
	{
		_ = 1;
		try
		{
			string currentVersion = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.1.9";
			ReleaseUpdate releaseUpdate = await _updateChecker.CheckAsync(currentVersion, cancellationToken);
			if ((object)releaseUpdate != null)
			{
				_pendingUpdatePage = releaseUpdate.PageUri;
				await PostAsync("update", new UpdatePayload(releaseUpdate.Version));
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
		}
		catch (Exception ex2) when ((ex2 is HttpRequestException || ex2 is JsonException || ex2 is InvalidOperationException) ? true : false)
		{
			DiagnosticLog.Write("UI", "Update check failed", ex2);
		}
	}

	private static void OpenUpdatePage(Uri page)
	{
		if (!UpdateChecker.IsTrustedReleaseUri(page))
		{
			return;
		}
		try
		{
			Process.Start(new ProcessStartInfo(page.AbsoluteUri)
			{
				UseShellExecute = true
			});
		}
		catch (Exception ex) when ((ex is Win32Exception || ex is InvalidOperationException) ? true : false)
		{
		}
	}

	private static bool IsAutoStartDisabled()
	{
		return string.Equals(Environment.GetEnvironmentVariable("FOG_PRIME_NO_AUTOSTART"), "1", StringComparison.OrdinalIgnoreCase);
	}

	private static DiagnosticsPayload BuildDiagnostics()
	{
		List<CheckItem> list = new List<CheckItem>();
		string baseDirectory = AppContext.BaseDirectory;
		AddCheck(list, "Windows", OperatingSystem.IsWindows(), "Supported platform.", "FOG Prime runs on Windows only.");
		AddCheck(list, "WebView2", HasWebView2Runtime(out string version), version, "WebView2 Runtime is missing.");
		AddCheck(list, "Privileges", IsAdministrator(), "Administrator session.", "Administrator permission is required.");
		AddCheck(list, "FOG Agent", File.Exists(PackagePaths.Agent(baseDirectory)), "Local Agent found.", "FOG.Agent.exe is missing.");
		AddCheck(list, "Runtime manifest", File.Exists(PackagePaths.Manifest(baseDirectory)), "Integrity manifest found.", "Runtime manifest is missing.");
		AddCheck(list, "FOG Engine", File.Exists(PackagePaths.Engine(baseDirectory)), "Engine runtime found.", "FOG Engine runtime is missing.");
		Summary summary = new Summary(Enumerable.Count(list, (CheckItem check) => check.Status == "ok"), Enumerable.Count(list, (CheckItem check) => check.Status == "warn"), Enumerable.Count(list, (CheckItem check) => check.Status == "fail"), DateTimeOffset.Now.ToString("HH:mm:ss"));
		return new DiagnosticsPayload(baseDirectory, summary, list);
	}

	private async Task PostAsync(string type, object payload)
	{
		await Dispatcher.InvokeAsync(() =>
		{
			if (!_shutdownInProgress && _webView != null)
			{
				if (payload is PrimePayload primePayload)
				{
					_monitorStatus = primePayload.Status;
				}
				string text;
				if (type == "prime" && payload is PrimePayload prime && _cachedPrime == prime && _primeJson != null)
					text = _primeJson;
				else if (type == "vpn" && payload is VpnPayload vpn && _cachedVpn == vpn && _vpnJson != null)
					text = _vpnJson;
				else
				{
					text = JsonSerializer.Serialize(new { type, payload }, _json);
					if (type == "prime") { _cachedPrime = payload as PrimePayload; _primeJson = text; }
					if (type == "vpn") { _cachedVpn = payload as VpnPayload; _vpnJson = text; }
				}
				if (WindowState == WindowState.Minimized)
				{
					bool flag;
					switch (type)
					{
					case "prime":
					case "vpn":
					case "update":
					case "recovery":
					case "version":
						flag = true;
						break;
					default:
						flag = false;
						break;
					}
					if (flag)
					{
						_pendingBrowserMessages[type] = text;
					}
				}
				else
				{
					DeliverBrowserMessage(type, text);
				}
			}
		});
	}

	private void DeliverBrowserMessage(string type, string envelope)
	{
		if (_shutdownInProgress || _webView == null || (type == "prime" && envelope == _lastPrimeEnvelope) || (type == "vpn" && envelope == _lastVpnEnvelope))
		{
			return;
		}
		try
		{
			_webView.PostWebMessageAsJson(envelope);
			if (type == "prime")
			{
				_lastPrimeEnvelope = envelope;
			}
			if (type == "vpn")
			{
				_lastVpnEnvelope = envelope;
			}
		}
		catch (Exception ex) when ((ex is InvalidOperationException || ex is COMException) ? true : false)
		{
			DiagnosticLog.Write("UI", "WebView2 message delivery failed", ex);
			RecoverBrowserAsync();
		}
	}

	private static void AddCheck(List<CheckItem> checks, string name, bool ok, string detail, string failDetail)
	{
		checks.Add(new CheckItem(name, ok ? "ok" : "fail", ok ? detail : failDetail));
	}

	private static bool IsAdministrator()
	{
		using WindowsIdentity ntIdentity = WindowsIdentity.GetCurrent();
		return new WindowsPrincipal(ntIdentity).IsInRole(WindowsBuiltInRole.Administrator);
	}

	private static bool HasWebView2Runtime(out string version)
	{
		try
		{
			version = CoreWebView2Environment.GetAvailableBrowserVersionString();
			return !string.IsNullOrWhiteSpace(version);
		}
		catch (Exception ex)
		{
			version = ex.Message;
			return false;
		}
	}
}


