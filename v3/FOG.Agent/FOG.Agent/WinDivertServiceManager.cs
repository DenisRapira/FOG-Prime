using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Win32;

namespace FOG.Agent;

public sealed class WinDivertServiceManager(IOptions<AgentOptions> options, ILogger<WinDivertServiceManager> logger)
{
	private const string ServiceName = "WinDivert";

	public async Task StopOwnedAsync(CancellationToken cancellationToken)
	{
		string fullPath = Path.GetFullPath(Path.Combine(options.Value.ResolveFromBase(options.Value.RuntimeDirectory), "WinDivert64.sys"));
		if (!IsOwnedImagePath(ReadImagePath(), fullPath))
		{
			return;
		}
		try
		{
			if (!ServiceExists("WinDivert"))
			{
				LoggerExtensions.LogDebug((ILogger)(object)logger, "WinDivert service is not installed; nothing to stop.", Array.Empty<object>());
				return;
			}
			ServiceController service = new ServiceController("WinDivert");
			try
			{
				service.Refresh();
				if ((int)service.Status != 1)
				{
					if ((int)service.Status != 3)
					{
						service.Stop();
					}
					await Task.Run(() =>
					{
						service.WaitForStatus((ServiceControllerStatus)1, TimeSpan.FromSeconds(8L));
					}, cancellationToken);
				}
				await DeleteServiceEntryAsync(cancellationToken);
				LoggerExtensions.LogInformation((ILogger)(object)logger, "Owned WinDivert driver service stopped and removed", Array.Empty<object>());
			}
			finally
			{
				if (service != null)
				{
					((IDisposable)service).Dispose();
				}
			}
		}
		catch (Exception ex) when ((ex is InvalidOperationException || ex is Win32Exception || ex is System.TimeoutException || ex is System.ServiceProcess.TimeoutException) ? true : false)
		{
			if (ex is InvalidOperationException || ex is Win32Exception)
			{
				LoggerExtensions.LogDebug((ILogger)(object)logger, ex, "WinDivert driver service stop was skipped because the service is unavailable.", Array.Empty<object>());
			}
			else
			{
				LoggerExtensions.LogWarning((ILogger)(object)logger, ex, "Owned WinDivert driver service did not stop cleanly", Array.Empty<object>());
			}
		}
	}

	public static bool IsOwnedImagePath(string? imagePath, string expectedPath)
	{
		if (string.IsNullOrWhiteSpace(imagePath))
		{
			return false;
		}
		string text = Environment.ExpandEnvironmentVariables(imagePath.Trim().Trim('"'));
		if (text.StartsWith("\\??\\", StringComparison.Ordinal) || text.StartsWith("\\\\?\\", StringComparison.Ordinal))
		{
			text = text.Substring(4);
		}
		try
		{
			return Path.GetFullPath(text).Equals(Path.GetFullPath(expectedPath), StringComparison.OrdinalIgnoreCase);
		}
		catch (Exception ex) when ((ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) ? true : false)
		{
			return false;
		}
	}

	private static string? ReadImagePath()
	{
		try
		{
			using RegistryKey registryKey = Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Services\\WinDivert");
			return registryKey?.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
		}
		catch (UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static bool ServiceExists(string serviceName)
	{
		try
		{
			ServiceController[] services = ServiceController.GetServices();
			try
			{
				return services.Any((ServiceController service) => string.Equals(service.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
			}
			finally
			{
				ServiceController[] array = services;
				for (int num = 0; num < array.Length; num++)
				{
					((Component)(object)array[num]).Dispose();
				}
			}
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static async Task DeleteServiceEntryAsync(CancellationToken cancellationToken)
	{
		ProcessStartInfo processStartInfo = new ProcessStartInfo
		{
			FileName = Path.Combine(Environment.SystemDirectory, "sc.exe"),
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};
		processStartInfo.ArgumentList.Add("delete");
		processStartInfo.ArgumentList.Add("WinDivert");
		using Process process = Process.Start(processStartInfo) ?? throw new InvalidOperationException("Windows service manager could not be started.");
		await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(5L), cancellationToken);
		int exitCode = process.ExitCode;
		if (exitCode != 0 && exitCode != 1072)
		{
			throw new Win32Exception(process.ExitCode, "WinDivert service entry could not be removed.");
		}
	}
}
