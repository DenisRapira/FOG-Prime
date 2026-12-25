using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FOG.Agent;

public sealed class PreferredProfileStore
{
	private sealed record ProfileHistory(int Version, List<PreferredProfileState> Entries);

	private const int StateVersion = 3;

	private const int MaximumEntries = 16;

	private const int MaximumBytes = 65536;

	private readonly object _sync = new object();

	private readonly string _path;

	private readonly ILogger<PreferredProfileStore> _logger;

	private readonly JsonSerializerOptions _json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
	{
		WriteIndented = true
	};

	public PreferredProfileStore(IOptions<AgentOptions> options, ILogger<PreferredProfileStore> logger)
		: this(Path.Combine(options.Value.ResolveDataDirectory(), "preferred-profile.json"), logger)
	{
	}

	internal PreferredProfileStore(string path, ILogger<PreferredProfileStore> logger)
	{
		_path = Path.GetFullPath(path);
		_logger = logger;
		Directory.CreateDirectory(Path.GetDirectoryName(_path));
	}

	public PreferredProfileState? TryLoad(string? context = null)
	{
		if (!ValidContext(context))
		{
			return null;
		}
		lock (_sync)
		{
			try
			{
				List<PreferredProfileState> list = ReadEntries(out var migrated);
				if (migrated)
				{
					try
					{
						WriteEntries(list);
					}
					catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
					{
						LoggerExtensions.LogDebug((ILogger)(object)_logger, ex, "Preferred profile migration will be retried later", Array.Empty<object>());
					}
				}
				return list.FirstOrDefault((PreferredProfileState entry) => string.Equals(entry.Context, context, StringComparison.Ordinal));
			}
			catch (Exception ex2) when ((ex2 is IOException || ex2 is InvalidDataException || ex2 is UnauthorizedAccessException || ex2 is JsonException) ? true : false)
			{
				LoggerExtensions.LogDebug((ILogger)(object)_logger, ex2, "Preferred profile state could not be read", Array.Empty<object>());
				return null;
			}
		}
	}

	public void Save(string profileId, string? context = null)
	{
		if (!ValidId(profileId) || !ValidContext(context))
		{
			return;
		}
		lock (_sync)
		{
			try
			{
				List<PreferredProfileState> list;
				try
				{
					list = ReadEntries(out var _);
				}
				catch (Exception ex) when ((ex is InvalidDataException || ex is JsonException) ? true : false)
				{
					LoggerExtensions.LogDebug((ILogger)(object)_logger, ex, "Invalid preferred profile history will be replaced", Array.Empty<object>());
					list = new List<PreferredProfileState>();
				}
				list.RemoveAll((PreferredProfileState entry) => string.Equals(entry.Context, context, StringComparison.Ordinal));
				list.Insert(0, new PreferredProfileState(3, profileId, DateTimeOffset.UtcNow, context));
				WriteEntries(list);
			}
			catch (Exception ex2) when ((ex2 is IOException || ex2 is InvalidDataException || ex2 is UnauthorizedAccessException || ex2 is JsonException) ? true : false)
			{
				LoggerExtensions.LogWarning((ILogger)(object)_logger, ex2, "Preferred profile state could not be saved", Array.Empty<object>());
			}
		}
	}

	public void Clear()
	{
		lock (_sync)
		{
			try
			{
				File.Delete(_path);
			}
			catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
			{
				LoggerExtensions.LogDebug((ILogger)(object)_logger, ex, "Preferred profile state cleanup was deferred", Array.Empty<object>());
			}
		}
	}

	public void Clear(string? context)
	{
		if (!ValidContext(context))
		{
			return;
		}
		lock (_sync)
		{
			try
			{
				List<PreferredProfileState> list = ReadEntries(out var _);
				if (list.RemoveAll((PreferredProfileState entry) => string.Equals(entry.Context, context, StringComparison.Ordinal)) > 0)
				{
					WriteEntries(list);
				}
			}
			catch (Exception ex) when ((ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
			{
				LoggerExtensions.LogDebug((ILogger)(object)_logger, ex, "Preferred profile context cleanup was deferred", Array.Empty<object>());
			}
		}
	}

	private List<PreferredProfileState> ReadEntries(out bool migrated)
	{
		migrated = false;
		if (!File.Exists(_path))
		{
			return new List<PreferredProfileState>();
		}
		using FileStream fileStream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
		long length = fileStream.Length;
		if ((length > 65536 || length == 0L) ? true : false)
		{
			throw new InvalidDataException("Preferred profile history size is invalid.");
		}
		byte[] array = new byte[checked((int)fileStream.Length)];
		fileStream.ReadExactly(array);
		Memory<byte> memory = array.AsMemory();
		if (((ReadOnlySpan<byte>)array.AsSpan()).StartsWith("\ufeff"u8))
		{
			memory = memory.Slice(3);
		}
		using JsonDocument jsonDocument = JsonDocument.Parse(memory);
		if (jsonDocument.RootElement.ValueKind != JsonValueKind.Object || !jsonDocument.RootElement.TryGetProperty("version", out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var value2))
		{
			throw new InvalidDataException("Preferred profile history version is invalid.");
		}
		List<PreferredProfileState> list;
		switch (value2)
		{
		case 2:
		{
			PreferredProfileState preferredProfileState = jsonDocument.RootElement.Deserialize<PreferredProfileState>(_json) ?? throw new InvalidDataException("Legacy preferred profile state is invalid.");
			list = new List<PreferredProfileState> { preferredProfileState with
			{
				Version = 3
			} };
			migrated = true;
			break;
		}
		case 3:
			list = jsonDocument.RootElement.Deserialize<ProfileHistory>(_json)?.Entries ?? throw new InvalidDataException("Preferred profile history is invalid.");
			break;
		default:
			throw new InvalidDataException("Preferred profile history version is unsupported.");
		}
		DateTimeOffset now = DateTimeOffset.UtcNow;
		if (list.Count > 16 || list.Any((PreferredProfileState entry) => (object)entry == null || entry.Version != 3 || !ValidId(entry.ProfileId) || !ValidContext(entry.Context) || entry.VerifiedAt == default(DateTimeOffset) || entry.VerifiedAt > now.AddMinutes(5.0)) || list.Select((PreferredProfileState entry) => entry.Context).Distinct(StringComparer.Ordinal).Count() != list.Count)
		{
			throw new InvalidDataException("Preferred profile history contains invalid entries.");
		}
		return list.Where((PreferredProfileState entry) => now - entry.VerifiedAt <= TimeSpan.FromDays(7)).ToList();
	}

	private void WriteEntries(List<PreferredProfileState> entries)
	{
		entries = entries.OrderByDescending((PreferredProfileState entry) => entry.VerifiedAt).Take(16).ToList();
		byte[] array;
		while ((array = JsonSerializer.SerializeToUtf8Bytes(new ProfileHistory(3, entries), _json)).Length > 65536)
		{
			entries.RemoveAt(entries.Count - 1);
		}
		string text = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
		bool flag = false;
		try
		{
			using (FileStream fileStream = new FileStream(text, FileMode.CreateNew, FileAccess.Write, FileShare.None))
			{
				flag = true;
				fileStream.Write(array);
			}
			File.Move(text, _path, overwrite: true);
		}
		finally
		{
			try
			{
				if (flag)
				{
					File.Delete(text);
				}
			}
			catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
			{
				LoggerExtensions.LogDebug((ILogger)(object)_logger, ex, "Preferred profile temporary file cleanup was deferred", Array.Empty<object>());
			}
		}
	}

	private static bool ValidId(string? id)
	{
		if (!string.IsNullOrWhiteSpace(id) && id.Length <= 128)
		{
			return id.All((char character) =>
			{
				bool flag = char.IsAsciiLetterOrDigit(character);
				if (!flag)
				{
					bool flag2 = ((character == '-' || character == '.' || character == '_') ? true : false);
					flag = flag2;
				}
				return flag;
			});
		}
		return false;
	}

	private static bool ValidContext(string? context)
	{
		if (context != null)
		{
			if (!string.IsNullOrWhiteSpace(context) && context.Length <= 1024)
			{
				return !context.Any(char.IsControl);
			}
			return false;
		}
		return true;
	}
}
