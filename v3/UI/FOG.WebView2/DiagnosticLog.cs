using System;
using System.IO;
using System.Text;
using System.Threading;

namespace FOG.WebView2;

internal static class DiagnosticLog
{
	internal static bool SuppressForTests { get; set; }
	private const long MaximumBytes = 1048576L;

	private static readonly object Sync = new object();

	private static readonly string LogDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOG Prime", "logs");

	private static readonly string LogPath = Path.Combine(LogDirectory, "fog-prime.log");

	private static readonly string PreviousLogPath = Path.Combine(LogDirectory, "fog-prime.previous.log");

	private static int _sessionStarted;

	public static void BeginSession()
	{
		if (Interlocked.Exchange(ref _sessionStarted, 1) != 0)
		{
			return;
		}
		try
		{
			lock (Sync)
			{
				Directory.CreateDirectory(LogDirectory);
				if (File.Exists(LogPath))
				{
					File.Move(LogPath, PreviousLogPath, overwrite: true);
				}
				File.WriteAllText(LogPath, $"{DateTimeOffset.UtcNow:O} [UI] Session started; version={GetVersion()}; os={Environment.OSVersion.VersionString}{Environment.NewLine}", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			}
		}
		catch
		{
		}
	}

	// Only persist the fixed-format status summary, never raw subprocess output.
	internal static void AgentLine(string line)
	{
		int start = line.IndexOf("FOG41:", StringComparison.Ordinal);
		if (start >= 0 && line.Length - start <= 260)
		{
			string summary = line.Substring(start);
			if (System.Text.RegularExpressions.Regex.IsMatch(summary,
				@"^FOG41: (discord|youtube|gateway|cdn) (down|restored|still-down) [0-9]{1,10}s$"))
				Write("Agent", summary);
		}
	}

	public static void Write(string component, string message, Exception? exception = null)
	{
		try
		{
			if (SuppressForTests) return;
			BeginSession();
			lock (Sync)
			{
				if (File.Exists(LogPath) && new FileInfo(LogPath).Length >= 1048576)
				{
					File.WriteAllText(LogPath, $"{DateTimeOffset.UtcNow:O} [UI] Log size limit reached; earlier entries were removed.{Environment.NewLine}", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
				}
				string value = ((exception == null) ? message : $"{message}: {exception.GetType().Name}");
				File.AppendAllText(LogPath, $"{DateTimeOffset.UtcNow:O} [{Clean(component)}] {Clean(value)}{Environment.NewLine}", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			}
		}
		catch
		{
		}
	}

	private static string GetVersion()
	{
		return System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(DiagnosticLog).Assembly)?.InformationalVersion ?? "unknown";
	}

	private static string Clean(string value)
	{
		StringBuilder stringBuilder = new StringBuilder(value.Length);
		foreach (char c in value)
		{
			stringBuilder.Append(char.IsControl(c) ? ' ' : c);
		}
		return stringBuilder.ToString().Trim();
	}
}
