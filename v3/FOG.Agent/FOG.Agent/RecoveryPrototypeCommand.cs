using System;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FOG.Protocol;

namespace FOG.Agent;

internal static class RecoveryPrototypeCommand
{
	internal static async Task<int> RunAsync()
	{
		SystemNetworkAdapterSource adapters = new SystemNetworkAdapterSource();
		ExternalTunnelDetector detector = new ExternalTunnelDetector(adapters);
		long generation = 0L;
		CancellationTokenSource cancel = new CancellationTokenSource(TimeSpan.FromSeconds(25L));
		try
		{
			ConsoleCancelEventHandler handler = (object? _, ConsoleCancelEventArgs e) =>
			{
				e.Cancel = true;
				cancel.Cancel();
			};
			Console.CancelKeyPress += handler;
			using (new NetworkChangeMonitor(() =>
			{
				Interlocked.Increment(ref generation);
				adapters.Invalidate();
			}))
			{
				try
				{
					RecoveryReport recoveryReport = await new TargetedRecovery(new DiscordRecoveryProbe(), new StartupOnlyRecoveryTransport(), Capture).RunAsync(cancel.Token);
					Console.WriteLine(JsonSerializer.Serialize(recoveryReport, new JsonSerializerOptions(JsonSerializerDefaults.Web)
					{
						WriteIndented = true
					}));
					return (!(recoveryReport.Status == "reachable")) ? 2 : 0;
				}
				finally
				{
					Console.CancelKeyPress -= handler;
				}
			}
		}
		finally
		{
			if (cancel != null)
			{
				((IDisposable)cancel).Dispose();
			}
		}
		RecoveryContext Capture()
		{
			Process[] processesByName = Process.GetProcessesByName("FOG.Engine");
			try
			{
				Process process = ((processesByName.Length == 1) ? processesByName[0] : null);
				return new RecoveryContext(detector.GetNetworkIdentity(), Interlocked.Read(in generation), (process != null && !process.HasExited) ? new int?(process.Id) : ((int?)null), (process != null && !process.HasExited) ? new long?(process.StartTime.ToUniversalTime().Ticks) : ((long?)null));
			}
			catch (Exception)
			{
				return new RecoveryContext(detector.GetNetworkIdentity(), Interlocked.Read(in generation), null, null);
			}
			finally
			{
				Process[] array = processesByName;
				for (int i = 0; i < array.Length; i++)
				{
					array[i].Dispose();
				}
			}
		}
	}
}
