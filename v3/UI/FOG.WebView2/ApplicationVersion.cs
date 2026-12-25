using System.Reflection;

namespace FOG.WebView2;

internal static class ApplicationVersion
{
	internal static string Full { get; } = typeof(ApplicationVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? typeof(ApplicationVersion).Assembly.GetName().Version?.ToString() ?? "unknown";

	internal static string Short { get; } = Full.Split('+', 2)[0];
}
