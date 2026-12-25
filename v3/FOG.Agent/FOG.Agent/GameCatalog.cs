using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FOG.Agent;

internal static class GameCatalog
{
	public static IReadOnlyList<GameDefinition> All { get; } = Load();

	public static string Fingerprint { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(All))));

	internal static IReadOnlyList<GameDefinition> Parse(string json)
	{
		if (json.Length > 32768)
		{
			throw new InvalidDataException("Game catalog is too large.");
		}
		GameDefinition[] array = JsonSerializer.Deserialize<GameDefinition[]>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
		bool flag = array == null;
		if (!flag)
		{
			int num = array.Length;
			bool flag2 = ((num > 16 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag || array.Any((GameDefinition game) =>
		{
			bool flag3 = (object)game == null || string.IsNullOrWhiteSpace(game.Id) || game.Id.Length > 48 || game.Id.Any((char c) =>
			{
				bool flag5;
				switch (c)
				{
				case '-':
				case '0':
				case '1':
				case '2':
				case '3':
				case '4':
				case '5':
				case '6':
				case '7':
				case '8':
				case '9':
				case 'a':
				case 'b':
				case 'c':
				case 'd':
				case 'e':
				case 'f':
				case 'g':
				case 'h':
				case 'i':
				case 'j':
				case 'k':
				case 'l':
				case 'm':
				case 'n':
				case 'o':
				case 'p':
				case 'q':
				case 'r':
				case 's':
				case 't':
				case 'u':
				case 'v':
				case 'w':
				case 'x':
				case 'y':
				case 'z':
					flag5 = true;
					break;
				default:
					flag5 = false;
					break;
				}
				return !flag5;
			}) || string.IsNullOrWhiteSpace(game.Name) || game.Name.Length > 64 || game.Name.Any(char.IsControl) || game.Domains == null;
			if (!flag3)
			{
				int count = game.Domains.Count;
				bool flag4 = ((count > 32 || count == 0) ? true : false);
				flag3 = flag4;
			}
			return flag3 || game.Domains.Any((string domain) => string.IsNullOrWhiteSpace(domain) || domain.Length > 253 || domain != domain.ToLowerInvariant() || !domain.Contains('.') || domain.EndsWith('.') || Uri.CheckHostName(domain) != UriHostNameType.Dns) || game.Domains.Distinct(StringComparer.OrdinalIgnoreCase).Count() != game.Domains.Count;
		}) || array.Select((GameDefinition game) => game.Id).Distinct(StringComparer.Ordinal).Count() != array.Length)
		{
			throw new InvalidDataException("Game catalog contains unsafe or duplicate entries.");
		}
		return Array.AsReadOnly(array.Select((GameDefinition game) => game with
		{
			Domains = Array.AsReadOnly(game.Domains.ToArray())
		}).ToArray());
	}

	private static IReadOnlyList<GameDefinition> Load()
	{
		using Stream stream = typeof(GameCatalog).Assembly.GetManifestResourceStream("FOG.Agent.TrustedGames.json") ?? throw new InvalidDataException("Trusted game catalog is missing.");
		using StreamReader streamReader = new StreamReader(stream);
		return Parse(streamReader.ReadToEnd());
	}
}
