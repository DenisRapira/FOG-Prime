using System;
using System.CodeDom.Compiler;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace FOG.WebView2;

public class App : Application
{
	private Mutex? _instanceMutex;

	private bool _ownsInstance;

	protected override void OnStartup(StartupEventArgs e)
	{
		_instanceMutex = new Mutex(initiallyOwned: false, "Local\\FOG.Prime.Desktop");
		try
		{
			_ownsInstance = _instanceMutex.WaitOne(0);
		}
		catch (AbandonedMutexException)
		{
			_ownsInstance = true;
		}
		if (!_ownsInstance)
		{
			MessageBox.Show("FOG уже запущен. Используйте открытое окно приложения.", "FOG", MessageBoxButton.OK, MessageBoxImage.Asterisk);
			Shutdown();
			return;
		}
		DiagnosticLog.BeginSession();
		DispatcherUnhandledException += OnDispatcherUnhandledException;
		AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
		TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
		base.OnStartup(e);
	}

	protected override void OnExit(ExitEventArgs e)
	{
		if (_ownsInstance)
		{
			_instanceMutex?.ReleaseMutex();
		}
		_instanceMutex?.Dispose();
		base.OnExit(e);
	}

	private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
	{
		DiagnosticLog.Write("UI", "Unhandled dispatcher exception", e.Exception);
	}

	private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
	{
		DiagnosticLog.Write("UI", "Unhandled application exception", e.ExceptionObject as Exception);
	}

	private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
	{
		DiagnosticLog.Write("UI", "Unobserved task exception", e.Exception);
		e.SetObserved();
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.15.0")]
	public void InitializeComponent()
	{
		StartupUri = new Uri("MainWindow.xaml", UriKind.Relative);
	}

	[STAThread]
	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.15.0")]
	public static void Main()
	{
		App app = new App();
		app.InitializeComponent();
		app.Run();
	}
}
