using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FOG.Agent;

public sealed class EngineSessionLeaseStore
{
	private const int LeaseVersion = 2;

	private readonly string _leasePath;

	private readonly byte[]? _sessionKey;

	private readonly ILogger<EngineSessionLeaseStore> _logger;

	private readonly JsonSerializerOptions _json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	public EngineSessionLeaseStore(IOptions<AgentOptions> options, ILogger<EngineSessionLeaseStore> logger)
		: this(Path.Combine(options.Value.ResolveDataDirectory(), "engine-session.json"), ReadSessionKey(), logger)
	{
	}

	internal EngineSessionLeaseStore(string leasePath, byte[]? sessionKey, ILogger<EngineSessionLeaseStore> logger)
	{
		_logger = logger;
		_leasePath = Path.GetFullPath(leasePath);
		Directory.CreateDirectory(Path.GetDirectoryName(_leasePath));
		_sessionKey = sessionKey?.ToArray();
	}

	public EngineSessionLease? TryLoad()
	{
		if (_sessionKey == null || !File.Exists(_leasePath))
		{
			return null;
		}
		try
		{
			EngineSessionLease engineSessionLease = JsonSerializer.Deserialize<EngineSessionLease>(File.ReadAllText(_leasePath), _json);
			if ((object)engineSessionLease == null || engineSessionLease.Version != 2 || engineSessionLease.ProcessId <= 0 || engineSessionLease.ProcessStartUtcTicks <= 0 || string.IsNullOrWhiteSpace(engineSessionLease.ProfileId) || string.IsNullOrWhiteSpace(engineSessionLease.ExecutablePath) || string.IsNullOrWhiteSpace(engineSessionLease.Signature) || !VerifySignature(engineSessionLease))
			{
				Clear();
				return null;
			}
			return engineSessionLease;
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is CryptographicException || ex is ArgumentException || ex is NotSupportedException) ? true : false)
		{
			LoggerExtensions.LogWarning((ILogger)(object)_logger, ex, "Engine session lease could not be read", Array.Empty<object>());
			Clear();
			return null;
		}
	}

	public void Save(Process process, string profileId, string executablePath, bool gameFilterEnabled = false)
	{
		if (_sessionKey == null)
		{
			return;
		}
		try
		{
			EngineSessionLease engineSessionLease = new EngineSessionLease(2, process.Id, process.StartTime.ToUniversalTime().Ticks, profileId, Path.GetFullPath(executablePath), string.Empty, gameFilterEnabled);
			EngineSessionLease value = engineSessionLease with
			{
				Signature = ComputeSignature(engineSessionLease)
			};
			string text = _leasePath + ".tmp";
			File.WriteAllText(text, JsonSerializer.Serialize(value, _json));
			File.Move(text, _leasePath, overwrite: true);
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is CryptographicException || ex is ArgumentException || ex is NotSupportedException) ? true : false)
		{
			LoggerExtensions.LogWarning((ILogger)(object)_logger, ex, "Engine session lease could not be saved", Array.Empty<object>());
		}
	}

	public void Clear(int? processId = null)
	{
		try
		{
			if (processId.HasValue && File.Exists(_leasePath))
			{
				EngineSessionLease engineSessionLease = JsonSerializer.Deserialize<EngineSessionLease>(File.ReadAllText(_leasePath), _json);
				if ((object)engineSessionLease != null && engineSessionLease.ProcessId != processId)
				{
					return;
				}
			}
			File.Delete(_leasePath);
			File.Delete(_leasePath + ".tmp");
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
			LoggerExtensions.LogDebug((ILogger)(object)_logger, ex, "Engine session lease cleanup was deferred", Array.Empty<object>());
		}
	}

	private bool VerifySignature(EngineSessionLease lease)
	{
		byte[] array;
		try
		{
			array = Convert.FromHexString(lease.Signature);
		}
		catch (FormatException)
		{
			return false;
		}
		byte[] array2 = Convert.FromHexString(ComputeSignature(lease with
		{
			Signature = string.Empty
		}));
		if (array.Length == array2.Length)
		{
			return CryptographicOperations.FixedTimeEquals(array, array2);
		}
		return false;
	}

	private string ComputeSignature(EngineSessionLease lease)
	{
		InlineArray6<object> buffer = default;
		buffer[0] = lease.Version;
		buffer[1] = lease.ProcessId;
		buffer[2] = lease.ProcessStartUtcTicks;
		buffer[3] = lease.ProfileId;
		buffer[4] = Path.GetFullPath(lease.ExecutablePath);
		buffer[5] = lease.GameFilterEnabled;
		string s = string.Join('\n', (ReadOnlySpan<object?>)buffer);
		return Convert.ToHexString(HMACSHA256.HashData(_sessionKey, Encoding.UTF8.GetBytes(s)));
	}

	private static byte[]? ReadSessionKey()
	{
		string environmentVariable = Environment.GetEnvironmentVariable("FOG_PRIME_SESSION_TOKEN");
		if (environmentVariable == null || environmentVariable.Length != 64)
		{
			return null;
		}
		try
		{
			return Convert.FromHexString(environmentVariable);
		}
		catch (FormatException)
		{
			return null;
		}
	}
}
