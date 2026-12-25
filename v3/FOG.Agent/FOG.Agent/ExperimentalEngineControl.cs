using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

internal sealed class ExperimentalEngineControl : IRecoveryTransport, IAsyncDisposable
{
	internal sealed record Reply(byte Result, byte State, ulong Generation);

	private sealed class Lease(ExperimentalEngineControl owner, RecoveryContext context, ulong generation) : IRecoveryLease, IAsyncDisposable
	{
		private bool _committed;

		private bool _cleaned;

		public async Task<bool> CommitAsync(RecoveryContext expected, CancellationToken token)
		{
			await owner._io.WaitAsync(token);
			try
			{
				if (context != expected || !owner.Matches(expected))
				{
					return false;
				}
				Reply reply = await owner.ExchangeAsync(3, generation, 0, token);
				_committed = reply.Result == 0 && reply.State == 2 && reply.Generation == generation;
				if (_committed) owner._ownedGeneration=generation;
				return _committed && owner.Matches(expected);
			}
			finally
			{
				owner._io.Release();
			}
		}

		public async Task RollbackAsync(CancellationToken token)
		{
			if (_cleaned)
			{
				return;
			}
			await owner._io.WaitAsync(token);
			try
			{
				Reply reply = await owner.ExchangeAsync(1, 0uL, 0, token);
				if (reply.Result != 0 || reply.State != 0 && reply.Generation != generation)
                    throw new IOException("Cannot confirm ownership of the live generation.");
                if (reply.State != 0)
				{
					Reply reply2 = await owner.ExchangeAsync((byte)((reply.State == 1) ? 4 : 6), generation, 0, token);
					if (reply2.Result != 0 || reply2.State != 0)
					{
						throw new IOException("Native cleanup unconfirmed.");
					}
				}
				if (owner._ownedGeneration == generation) owner._ownedGeneration = null;
                _cleaned = true;
                _committed = false;
			}
			finally
			{
				owner._io.Release();
			}
		}

		public async ValueTask DisposeAsync()
		{
			if (!_committed && !_cleaned)
			{
				using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3L));
				await RollbackAsync(timeout.Token);
			}
		}
	}

	internal const string OptInEnvironment = "FOG_PRIME_EXPERIMENTAL_TARGETED_RECOVERY";

	private readonly Process _process;

	private readonly Func<long> _topology;

	private readonly SemaphoreSlim _io = new SemaphoreSlim(1, 1);

	private readonly CancellationTokenSource _stop = new CancellationTokenSource();

	private readonly byte _expectedCapability;

	private readonly Task _keepAlive;

	private long _observedTopology;

	private ulong? _ownedGeneration;

    internal async Task<bool> ConfirmIdleAsync(CancellationToken token)
    {
        if (!SupportsNewFlowRules) return false;
        await _io.WaitAsync(token);
        try
        {
            var state = await SynchronizeAsync(token);
            if (state.Result != 0 || state.State != 0) return false;
            _ownedGeneration = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
        finally { _io.Release(); }
    }

    internal async Task<bool> RevokeOwnedAsync(CancellationToken token)
    {
        await _io.WaitAsync(token);
        try
        {
            if (_ownedGeneration is not ulong generation || !SupportsNewFlowRules) return false;
            var current=await SynchronizeAsync(token);
            if (current.State!=2 || current.Generation!=generation)
            {
                _ownedGeneration=null;
                return false;
            }
            var reply=await ExchangeAsync(6,generation,0,CancellationToken.None);
            if(reply.Result!=0 || reply.State!=0) throw new IOException("Native revoke not acknowledged.");
            _ownedGeneration=null;
            return true;
        }
        finally { _io.Release(); }
    }

    private uint _sequence;

	private volatile bool _ready;

	private volatile bool _broken;

	internal static bool OptedIn => Environment.GetEnvironmentVariable("FOG_PRIME_EXPERIMENTAL_TARGETED_RECOVERY") == "1";

	internal string? FailureReason { get; private set; }

	internal int ProcessId => _process.Id;

	public bool SupportsNewFlowRules
	{
		get
		{
			if (_ready && !_broken)
			{
				return !_process.HasExited;
			}
			return false;
		}
	}

	internal static bool ConfigureLaunch(ProcessStartInfo start, bool local = false)
	{
		if (!OptedIn && !local)
		{
			return false;
		}
		bool flag = (start.RedirectStandardError = true);
		bool redirectStandardInput = (start.RedirectStandardOutput = flag);
		start.RedirectStandardInput = redirectStandardInput;
		start.ArgumentList.Add("--fog-targeted-experimental");
		return true;
	}

	internal ExperimentalEngineControl(Process process, Func<long> topology, byte expectedCapability = 1, Action<string>? log = null)
	{
		_process = process;
		_topology = topology;
		_observedTopology = topology();
		_expectedCapability = expectedCapability;
		if (log != null)
		{
			process.ErrorDataReceived += (object _, DataReceivedEventArgs e) =>
			{
				if (!string.IsNullOrEmpty(e.Data))
				{
					log(e.Data);
				}
			};
			process.BeginErrorReadLine();
		}
		_keepAlive = MaintainAsync();
	}

	private async Task MaintainAsync()
	{
		_ = 2;
		try
		{
			while (!_stop.IsCancellationRequested)
			{
				await _io.WaitAsync(_stop.Token);
				try
				{
					await SynchronizeAsync(_stop.Token);
					_ready = true;
				}
				finally
				{
					_io.Release();
				}
				await Task.Delay(TimeSpan.FromSeconds(3L), _stop.Token);
			}
		}
		catch (Exception ex)
		{
			FailureReason = ex.GetType().Name + ": " + ex.Message;
			BreakChannel();
		}
	}

	private bool Matches(RecoveryContext context)
	{
		if (context.Generation == _topology() && context.EnginePid == _process.Id)
		{
			return context.EngineStarted == _process.StartTime.ToUniversalTime().Ticks;
		}
		return false;
	}

	private async Task<Reply> SynchronizeAsync(CancellationToken token)
	{
		long epoch = _topology();
		Reply reply = await ExchangeAsync(1, 0uL, 0, token);
		if (epoch != _observedTopology)
		{
			reply = await ExchangeAsync(6, reply.Generation, 0, token);
			if (reply.Result != 0 || reply.State!=0)
			{
				throw new IOException("Native epoch invalidation was not acknowledged.");
			}
			_ownedGeneration=null;
            _observedTopology = epoch;
		}
		return reply;
	}

	public async Task<IRecoveryLease> BeginAsync(RecoveryContext expected, CancellationToken token)
	{
		await _io.WaitAsync(token);
		try
		{
			if (!SupportsNewFlowRules || !Matches(expected))
			{
				throw new InvalidOperationException("Experimental Engine context is not ready.");
			}
			Reply reply = await SynchronizeAsync(token);
			token.ThrowIfCancellationRequested();
			if (reply.Result != 0 || reply.State != 0)
                throw new InvalidOperationException("Control is not idle.");
            if (!Matches(expected))
			{
				throw new OperationCanceledException("Network changed before stage.");
			}
			Reply reply2;
			try
			{
				reply2 = await ExchangeAsync(2, reply.Generation, 1, CancellationToken.None);
			}
			catch (Exception inner)
			{
				throw new RecoveryControlUncertainException(inner);
			}
			if (reply2.Result != 0 || reply2.State != 1)
			{
				throw new IOException("Native candidate rejected.");
			}
			return new Lease(this, expected, reply2.Generation);
		}
		finally
		{
			_io.Release();
		}
	}

	internal async Task<Reply> ExchangeForCheckAsync(byte op, ulong generation, byte id = 0)
	{
		await _io.WaitAsync();
		try
		{
			return await ExchangeAsync(op, generation, id, CancellationToken.None);
		}
		finally
		{
			_io.Release();
		}
	}

	private async Task<Reply> ExchangeAsync(byte op, ulong generation, byte id, CancellationToken caller)
	{
		if (_broken || _process.HasExited)
		{
			throw new IOException("Experimental Engine channel unavailable.");
		}
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(caller, _stop.Token);
		timeout.CancelAfter(TimeSpan.FromSeconds(_ready ? 2 : 12));
		byte[] array = new byte[24];
		byte[] reply = new byte[24];
		"FGQ1"u8.CopyTo(array);
		array[4] = op;
		array[5] = id;
		uint seq = checked(++_sequence);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8, 4), seq);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(12, 8), generation);
		try
		{
			await _process.StandardInput.BaseStream.WriteAsync(array, timeout.Token);
			await _process.StandardInput.BaseStream.FlushAsync(timeout.Token);
			await _process.StandardOutput.BaseStream.ReadExactlyAsync(reply, timeout.Token);
			if (!((ReadOnlySpan<byte>)reply.AsSpan(0, 4)).SequenceEqual("FGR1"u8) || reply[6] != _expectedCapability || reply[7] != 0 || BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(8, 4)) != seq || BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(20, 4)) != _process.Id || reply[4] > 2 || reply[5] > 2)
			{
				throw new InvalidDataException("Native response identity or capabilities did not match.");
			}
			return new Reply(reply[4], reply[5], BinaryPrimitives.ReadUInt64LittleEndian(reply.AsSpan(12, 8)));
		}
		catch
		{
			BreakChannel();
			throw;
		}
	}

	private void BreakChannel()
	{
		_broken = true;
		_ready = false;
		try
		{
			_process.StandardInput.Close();
		}
		catch (Exception)
		{
		}
	}

	public async ValueTask DisposeAsync()
	{
		_stop.Cancel();
		BreakChannel();
		try
		{
			await _keepAlive.WaitAsync(TimeSpan.FromSeconds(3L));
		}
		catch (Exception)
		{
		}
	}
}
