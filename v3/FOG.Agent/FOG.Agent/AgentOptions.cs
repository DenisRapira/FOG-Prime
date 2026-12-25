using System;
using System.IO;

namespace FOG.Agent;

public sealed class AgentOptions
{
	public string RuntimeDirectory { get; } = "runtime";

	public string ManifestPath { get; } = "runtime.manifest.json";

	public string ProfilesPath { get; } = "profiles.json";

    internal string? StandDirectory { get; init; }

	public string ResolveDataDirectory()
	{
		return StandDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ExperimentalEngineControl.OptedIn ? "FOG Prime Targeted Prototype" : "FOG Prime");
	}

	public string ResolveFromBase(string path)
	{
		return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path));
	}
}
