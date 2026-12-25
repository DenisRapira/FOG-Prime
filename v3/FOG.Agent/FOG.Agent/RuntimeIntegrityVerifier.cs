using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;

namespace FOG.Agent;

public sealed class RuntimeIntegrityVerifier(IOptions<AgentOptions> options) : IDisposable
{
	private const string TrustedManifestResource = "FOG.Agent.TrustedRuntimeManifest.json";

	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private VerifiedRuntimeLease? _lease;

	private bool _disposed;

	public async Task VerifyAsync(CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken);
		try
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			if (_lease == null)
			{
				byte[] trustedBytes = await ReadTrustedManifestAsync(cancellationToken);
				string manifestPath = options.Value.ResolveFromBase(options.Value.ManifestPath);
				_lease = await VerifiedRuntimeLease.AcquireAsync(options.Value.ResolveFromBase(options.Value.RuntimeDirectory), manifestPath, trustedBytes, cancellationToken);
			}
		}
		finally
		{
			_gate.Release();
		}
	}

	public void Dispose()
	{
		_gate.Wait();
		try
		{
			_disposed = true;
			_lease?.Dispose();
			_lease = null;
		}
		finally
		{
			_gate.Release();
		}
	}

	private static async Task<byte[]> ReadTrustedManifestAsync(CancellationToken cancellationToken)
	{
		byte[] result;
		await using (Stream resource = typeof(RuntimeIntegrityVerifier).Assembly.GetManifestResourceStream("FOG.Agent.TrustedRuntimeManifest.json") ?? throw new InvalidDataException("Trusted runtime manifest is missing from this build."))
		{
			using MemoryStream memory = new MemoryStream();
			await resource.CopyToAsync(memory, cancellationToken);
			result = memory.ToArray();
		}
		return result;
	}
}
