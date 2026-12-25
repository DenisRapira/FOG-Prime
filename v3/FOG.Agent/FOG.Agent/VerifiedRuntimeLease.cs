using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FOG.Protocol;

namespace FOG.Agent;

internal sealed class VerifiedRuntimeLease : IDisposable
{
	private FileReadLease? _files;

	internal static async Task<VerifiedRuntimeLease> AcquireAsync(string runtimeRoot, string manifestPath, byte[] trustedBytes, CancellationToken cancellationToken)
	{
		VerifiedRuntimeLease lease = new VerifiedRuntimeLease();
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			runtimeRoot = Path.GetFullPath(runtimeRoot);
			manifestPath = Path.GetFullPath(manifestPath);
			lease._files = FileReadLease.LockDirectories(runtimeRoot, Path.GetDirectoryName(manifestPath));
			FileStream fileStream = lease._files.OpenRead(manifestPath);
			int num = trustedBytes.Length;
			bool flag = ((num > 1048576 || num == 0) ? true : false);
			if (flag || fileStream.Length != trustedBytes.Length)
			{
				throw new InvalidDataException("Runtime manifest size check failed.");
			}
			byte[] array = await SHA256.HashDataAsync(fileStream, cancellationToken);
			if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(trustedBytes), array))
			{
				throw new InvalidDataException("Runtime manifest integrity check failed.");
			}
			RuntimeManifest runtimeManifest = JsonSerializer.Deserialize<RuntimeManifest>(Encoding.UTF8.GetString(trustedBytes).TrimStart('\ufeff'), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidDataException("Trusted runtime manifest is invalid.");
			flag = runtimeManifest.Sha256 == null;
			if (!flag)
			{
				num = runtimeManifest.Sha256.Count;
				bool flag2 = ((num > 128 || num == 0) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Trusted runtime file count is invalid.");
			}
			foreach (KeyValuePair<string, string> entry in runtimeManifest.Sha256)
			{
				cancellationToken.ThrowIfCancellationRequested();
				flag = string.IsNullOrWhiteSpace(entry.Key) || entry.Key != Path.GetFileName(entry.Key);
				if (!flag)
				{
					string key = entry.Key;
					bool flag2 = ((key == "." || key == "..") ? true : false);
					flag = flag2;
				}
				if (flag || entry.Key.IndexOfAny(new char[3] { ':', '/', '\\' }) >= 0 || entry.Value == null || entry.Value.Length != 64 || !entry.Value.All(Uri.IsHexDigit))
				{
					throw new InvalidDataException("Trusted runtime entry is unsafe.");
				}
				if (!Convert.ToHexString(await SHA256.HashDataAsync(lease._files.OpenRead(Path.Combine(runtimeRoot, entry.Key)), cancellationToken)).Equals(entry.Value, StringComparison.OrdinalIgnoreCase))
				{
					throw new InvalidDataException("Runtime integrity check failed: " + entry.Key);
				}
			}
			cancellationToken.ThrowIfCancellationRequested();
			return lease;
		}
		catch
		{
			lease.Dispose();
			throw;
		}
	}

	public void Dispose()
	{
		Interlocked.Exchange(ref _files, null)?.Dispose();
	}
}
