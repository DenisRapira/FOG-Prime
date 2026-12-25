using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FOG.Protocol;
using Microsoft.Extensions.Options;

namespace FOG.Agent;

public sealed class ProfileCatalog
{
	private const string TrustedProfilesResource = "FOG.Agent.TrustedProfiles.json";

	private readonly IReadOnlyList<EngineProfile> _profiles;

	public IReadOnlyList<EngineProfile> All => _profiles;

	public ProfileCatalog(IOptions<AgentOptions> options)
	{
		using Stream stream = typeof(ProfileCatalog).Assembly.GetManifestResourceStream("FOG.Agent.TrustedProfiles.json") ?? throw new InvalidDataException("Trusted Engine profiles are missing.");
		using MemoryStream memoryStream = new MemoryStream();
		stream.CopyTo(memoryStream);
		byte[] array = memoryStream.ToArray();
		byte[] source = File.ReadAllBytes(options.Value.ResolveFromBase(options.Value.ProfilesPath));
		if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(array), SHA256.HashData(source)))
		{
			throw new InvalidDataException("Engine profile integrity check failed.");
		}
		_profiles = JsonSerializer.Deserialize<EngineProfile[]>(array, new JsonSerializerOptions(JsonSerializerDefaults.Web))?.OrderBy((EngineProfile profile) => profile.Priority).ToArray() ?? throw new InvalidDataException("Engine profile catalog is invalid.");
		int count = _profiles.Count;
		bool flag = ((count > 16 || count == 0) ? true : false);
		if (flag || _profiles.Select((EngineProfile profile) => profile.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _profiles.Count || _profiles.Any((EngineProfile profile) =>
		{
			bool flag2 = string.IsNullOrWhiteSpace(profile.Id) || !profile.Executable.Equals("FOG.Engine.exe", StringComparison.OrdinalIgnoreCase);
			if (!flag2)
			{
				int count2 = profile.Arguments.Count;
				bool flag3 = ((count2 > 128 || count2 == 0) ? true : false);
				flag2 = flag3;
			}
			return flag2 || profile.Arguments.Any((string argument) =>
			{
				int length = argument.Length;
				bool flag4 = ((length > 2048 || length == 0) ? true : false);
				return flag4 || !argument.StartsWith("--", StringComparison.Ordinal) || argument.Any(char.IsControl);
			});
		}))
		{
			throw new InvalidDataException("Engine profile catalog is empty or unsafe.");
		}
	}
}
