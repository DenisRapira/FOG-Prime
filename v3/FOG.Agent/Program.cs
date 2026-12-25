using System;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FOG.Agent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

[CompilerGenerated]
internal class Program
{
	private static async Task Main(string[] args)
	{
		Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        if (args is ["--network-boost", ..])
        {
            Environment.ExitCode = await BoostSession.CommandAsync(args,Console.Out);
            return;
        }
		if (args is ["--home-report", ..])
		{
			string statePath = System.IO.Path.Combine(new AgentOptions().ResolveDataDirectory(), "state.json");
			Environment.ExitCode = await HomeReport.RunAsync(args, statePath, Console.Out);
			return;
		}
		if (args is ["--domain", ..])
		{
			var rules = DomainSessions.UserRules();
			Environment.ExitCode = await DomainCommand.RunAsync(args, rules, Console.Out, CancellationToken.None);
			return;
		}
		if (args != null && args.Length == 1 && args[0] == "--diagnose-discord-recovery")
		{
			Environment.ExitCode = await RecoveryPrototypeCommand.RunAsync();
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--verify-engine-control")
		{
			string enginePath = args[1];
			Environment.ExitCode = await EngineControlCheckCommand.RunAsync(enginePath);
			return;
		}
		if (args != null && args.Length == 2 && args[0] == "--verify-experimental-transport")
		{
			string enginePath2 = args[1];
			Environment.ExitCode = await EngineControlCheckCommand.RunTransportAsync(enginePath2);
			return;
		}
		HostApplicationBuilder val = Host.CreateApplicationBuilder(args);
		val.Logging.ClearProviders();
		ConsoleLoggerExtensions.AddSimpleConsole(val.Logging, (Action<SimpleConsoleFormatterOptions>)((SimpleConsoleFormatterOptions options) =>
		{
			options.SingleLine = true;
			((ConsoleFormatterOptions)options).TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
			((ConsoleFormatterOptions)options).UseUtcTimestamp = true;
			options.ColorBehavior = (LoggerColorBehavior)2;
		}));
		WindowsServiceLifetimeHostBuilderExtensions.AddWindowsService(val.Services, (Action<WindowsServiceLifetimeOptions>)((WindowsServiceLifetimeOptions options) =>
		{
			options.ServiceName = "FOG Prime Agent";
		}));
		OptionsServiceCollectionExtensions.AddOptions<AgentOptions>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<AgentStateStore>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<RuntimeIntegrityVerifier>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<ProfileCatalog>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<ConnectionHealthChecker>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<ICompatibilitySignalSource, SystemCompatibilitySignalSource>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<CompatibilityGuard>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<INetworkAdapterSource, SystemNetworkAdapterSource>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<ExternalTunnelDetector>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<DriverConflictBackoff>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<ProfileRotation>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<PreferredProfileStore>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<WinDivertServiceManager>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<EngineSessionLeaseStore>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<EngineSupervisor>(val.Services);
		ServiceCollectionServiceExtensions.AddSingleton<AgentPipeServer>(val.Services);
		ServiceCollectionHostedServiceExtensions.AddHostedService<Worker>(val.Services);
		try
		{
			IHost host = val.Build();
			try
			{
				ServiceProviderServiceExtensions.GetRequiredService<ProfileCatalog>(host.Services);
				await ServiceProviderServiceExtensions.GetRequiredService<RuntimeIntegrityVerifier>(host.Services).VerifyAsync(CancellationToken.None);
				await HostingAbstractionsHostExtensions.RunAsync(host, default(CancellationToken));
			}
			finally
			{
				((IDisposable)host)?.Dispose();
			}
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine("FOG Prime Agent could not start: " + ex.GetType().Name);
			Environment.ExitCode = 1;
		}
	}
}
