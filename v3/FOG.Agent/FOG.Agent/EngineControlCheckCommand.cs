using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

internal static class EngineControlCheckCommand
{
	private readonly record struct Reply(byte Result, byte State, ulong Generation);

	internal static async Task<int> RunTransportAsync(string enginePath)
	{
		string fullPath = Path.GetFullPath(enginePath);
		if (!File.Exists(fullPath) || !Path.GetFileName(fullPath).Equals("FOG.Engine.exe", StringComparison.OrdinalIgnoreCase))
		{
			throw new ArgumentException("Expected a local FOG.Engine.exe build.");
		}
		ProcessStartInfo processStartInfo = new ProcessStartInfo(fullPath)
		{
			WorkingDirectory = Path.GetDirectoryName(fullPath),
			UseShellExecute = false,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true
		};
		processStartInfo.ArgumentList.Add("--fog-targeted-control-host-check");
		using Process engine = Process.Start(processStartInfo) ?? throw new IOException("Native test child did not start.");
		Task<string> errors = engine.StandardError.ReadToEndAsync();
		long topology = 1L;
		int result;
		await using (ExperimentalEngineControl control = new ExperimentalEngineControl(engine, () => Interlocked.Read(in topology), 2))
		{
			using CancellationTokenSource deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15L));
			int num;
			try
			{
				while (!control.SupportsNewFlowRules)
				{
					string failureReason = control.FailureReason;
					if (failureReason != null)
					{
						throw new IOException(failureReason);
					}
					await Task.Delay(20, deadline.Token);
				}
				RecoveryContext context = new RecoveryContext("offline-native-check", 1L, engine.Id, engine.StartTime.ToUniversalTime().Ticks);
				ExperimentalEngineControl.Reply initial = await control.ExchangeForCheckAsync(1, 0uL, 0);
				Require(initial.Result == 0 && initial.State == 0, "Initial native state was not clear.");
				ExperimentalEngineControl.Reply reply = await control.ExchangeForCheckAsync(2, initial.Generation, byte.MaxValue);
				Require(reply.Result == 1 && reply.State == 0, "Unknown registry ID was accepted.");
				await using (IRecoveryLease attempt = await control.BeginAsync(context, deadline.Token))
				{
					ExperimentalEngineControl.Reply reply2 = await control.ExchangeForCheckAsync(3, initial.Generation, 0);
					Require(reply2.Result == 1 && reply2.State == 1, "Stale commit modified native state.");
					await attempt.RollbackAsync(deadline.Token);
				}
				Require((await control.ExchangeForCheckAsync(1, 0uL, 0)).State == 0, "Rollback did not clear the trial.");
				await using (IRecoveryLease attempt = await control.BeginAsync(context, deadline.Token))
				{
					Require(await attempt.CommitAsync(context, deadline.Token), "Native commit was not acknowledged.");
					Require((await control.ExchangeForCheckAsync(1, 0uL, 0)).State == 2, "Native commit was not retained.");
	                Require(await control.RevokeOwnedAsync(deadline.Token), "Owned commit could not be revoked.");
                Require(!await control.RevokeOwnedAsync(deadline.Token), "Duplicate revoke should be inert.");
                await using (var repeat=await control.BeginAsync(context,deadline.Token))
                {
                    Require(await repeat.CommitAsync(context, deadline.Token),"Second commit rejected.");
                }
				Interlocked.Increment(ref topology);
					while ((await control.ExchangeForCheckAsync(1, 0uL, 0)).State != 0)
					{
						await Task.Delay(50, deadline.Token);
					}
				}
				Require(control.ProcessId == engine.Id && !engine.HasExited, "Engine PID changed during control operations.");
				Console.WriteLine($"PASS: ordinary Agent transport and native registry in PID {engine.Id}; unknown ID/stale rejection, rollback, commit, topology revoke; driver-free capability 2 only.");
				num = 0;
			}
			finally
			{
				await control.DisposeAsync();
				await engine.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3L));
				Require(engine.ExitCode == 0, "Native control owner did not exit cleanly on pipe EOF.");
				string value = await errors;
				if (!string.IsNullOrWhiteSpace(value))
				{
					Console.Error.WriteLine(value);
				}
			}
			result = num;
		}
		return result;
	}

	internal static async Task<int> RunAsync(string enginePath)
	{
		string fullPath = Path.GetFullPath(enginePath);
		if (!File.Exists(fullPath) || !Path.GetFileName(fullPath).Equals("FOG.Engine.exe", StringComparison.OrdinalIgnoreCase))
		{
			throw new ArgumentException("Expected a local FOG.Engine.exe build.");
		}
		ProcessStartInfo processStartInfo = new ProcessStartInfo(fullPath)
		{
			WorkingDirectory = Path.GetDirectoryName(fullPath),
			UseShellExecute = false,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			CreateNoWindow = true
		};
		processStartInfo.ArgumentList.Add("--fog-targeted-control-check");
		Process engine = Process.Start(processStartInfo) ?? throw new InvalidOperationException("Could not launch Engine.");
		Stream input;
		Stream output;
		CancellationToken token;
		uint sequence;
		try
		{
			using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8L));
			input = engine.StandardInput.BaseStream;
			output = engine.StandardOutput.BaseStream;
			token = timeout.Token;
			sequence = 0u;
			int result;
			try
			{
				Reply startState = await SendAsync(1, 0uL);
				Require(startState == new Reply(0, 0, 1uL), "Unexpected initial state.");
				Reply stage = await SendAsync(2, startState.Generation);
				Require(stage == new Reply(0, 1, 2uL), "Engine did not stage the fixture.");
				Require(await SendAsync(3, startState.Generation) == new Reply(1, 1, 2uL), "Stale request was not rejected.");
				Reply reply = await SendAsync(4, stage.Generation);
				Require(reply == new Reply(0, 0, 3uL), "Engine did not roll back.");
				stage = await SendAsync(2, reply.Generation);
				Require(stage == new Reply(0, 1, 4uL), "Engine did not stage after rollback.");
				Reply reply2 = await SendAsync(3, stage.Generation);
				Require(reply2 == new Reply(0, 2, 4uL), "Engine did not commit the fixture.");
				Require(await SendAsync(6, reply2.Generation) == new Reply(0, 0, 5uL), "Engine did not revoke.");
				Require(await SendAsync(byte.MaxValue, 0uL) == new Reply(2, 0, 5uL), "Unknown command changed state.");
				Require(await SendAsync(5, 0uL) == new Reply(0, 0, 5uL), "Engine did not acknowledge exit.");
				await engine.WaitForExitAsync(token);
				Require(engine.ExitCode == 0, "Engine test process did not exit cleanly.");
				Console.WriteLine($"PASS: Agent ↔ native Engine PID {engine.Id}; stage, stale rejection, rollback, commit, revoke; no driver, no packet changes.");
				result = 0;
			}
			finally
			{
				if (!engine.HasExited)
				{
					try
					{
						engine.Kill();
					}
					catch (InvalidOperationException)
					{
					}
					await engine.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3L));
				}
			}
			return result;
		}
		finally
		{
			if (engine != null)
			{
				((IDisposable)engine).Dispose();
			}
		}
		async Task<Reply> SendAsync(byte op, ulong generation = 0uL)
		{
			byte[] array = new byte[24];
			"FGQ1"u8.CopyTo(array);
			array[4] = op;
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8, 4), ++sequence);
			BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(12, 8), generation);
			await input.WriteAsync(array, token);
			await input.FlushAsync(token);
			byte[] reply3 = new byte[24];
			await output.ReadExactlyAsync(reply3, token);
			Require(((ReadOnlySpan<byte>)reply3.AsSpan(0, 4)).SequenceEqual("FGR1"u8) && BinaryPrimitives.ReadUInt32LittleEndian(reply3.AsSpan(8, 4)) == sequence && BinaryPrimitives.ReadUInt32LittleEndian(reply3.AsSpan(20, 4)) == engine.Id && reply3[6] == 0 && reply3[7] == 0, "Reply did not match the child or advertised live support.");
			return new Reply(reply3[4], reply3[5], BinaryPrimitives.ReadUInt64LittleEndian(reply3.AsSpan(12, 8)));
		}
	}

	private static void Require(bool condition, string message)
	{
		if (!condition)
		{
			throw new InvalidDataException(message);
		}
	}
}
