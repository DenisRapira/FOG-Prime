using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FOG.Protocol;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FOG.Agent;

public sealed class AgentPipeServer(EngineSupervisor supervisor, AgentStateStore stateStore, IHostApplicationLifetime applicationLifetime, ILogger<AgentPipeServer> logger)
{
	private const int MaxConnections = 4;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly byte[] _sessionToken = ReadSessionToken();

	private readonly string _pipeName = ReadPipeName();

	private readonly SemaphoreSlim _connectionSlots = new SemaphoreSlim(4, 4);

	public async Task RunAsync(CancellationToken cancellationToken)
	{
		while (!cancellationToken.IsCancellationRequested)
		{
			NamedPipeServerStream pipe = null;
			try
			{
				await _connectionSlots.WaitAsync(cancellationToken);
				pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
				await pipe.WaitForConnectionAsync(cancellationToken);
				ServeConnectionAsync(pipe, cancellationToken);
				pipe = null;
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				if (pipe != null)
				{
					pipe.Dispose();
					_connectionSlots.Release();
				}
				break;
			}
			catch (Exception ex2)
			{
				pipe?.Dispose();
				_connectionSlots.Release();
				LoggerExtensions.LogError((ILogger)(object)logger, ex2, "Named pipe request failed", Array.Empty<object>());
			}
		}
	}

	private async Task ServeConnectionAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
	{
		await using (pipe)
		{
			try
			{
				await HandleConnectionAsync(pipe, cancellationToken);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
			}
			catch (OperationCanceledException)
			{
				LoggerExtensions.LogDebug((ILogger)(object)logger, "Named pipe client exceeded its I/O deadline", Array.Empty<object>());
			}
			catch (Exception ex3)
			{
				LoggerExtensions.LogError((ILogger)(object)logger, ex3, "Named pipe request failed", Array.Empty<object>());
			}
			finally
			{
				_connectionSlots.Release();
			}
		}
	}

	private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
	{
		using StreamReader reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, -1, leaveOpen: true);
		using CancellationTokenSource readDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		readDeadline.CancelAfter(TimeSpan.FromSeconds(5L));
		string text = await ReadLimitedLineAsync(reader, 4096, readDeadline.Token);
		AgentRequest request = ((text == null) ? null : JsonSerializer.Deserialize<AgentRequest>(text, Json));
		AgentResponse agentResponse = (((object)request != null && !string.IsNullOrWhiteSpace(request.Command) && IsAuthorized(request.SessionToken)) ? (await DispatchAsync(request, cancellationToken)) : new AgentResponse(Ok: false, "invalid", "Invalid request.", null));
		AgentResponse response = agentResponse;
		if ((object)response.Snapshot != null && !string.Equals(request?.Command, "status", StringComparison.OrdinalIgnoreCase))
		{
			await stateStore.SaveAsync(response.Snapshot, cancellationToken);
		}
		try
		{
			using CancellationTokenSource writeDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			writeDeadline.CancelAfter(TimeSpan.FromSeconds(5L));
			byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response, Json) + "\n");
			await pipe.WriteAsync(bytes, writeDeadline.Token);
			await pipe.FlushAsync(writeDeadline.Token);
		}
		catch (IOException)
		{
			LoggerExtensions.LogDebug((ILogger)(object)logger, "Named pipe client disconnected before receiving a response", Array.Empty<object>());
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			LoggerExtensions.LogDebug((ILogger)(object)logger, "Named pipe client did not read the response before its deadline", Array.Empty<object>());
		}
		if (response.Ok && string.Equals(request?.Command, "shutdown", StringComparison.OrdinalIgnoreCase))
		{
			applicationLifetime.StopApplication();
		}
	}

	private static async Task<string?> ReadLimitedLineAsync(StreamReader reader, int maxLength, CancellationToken cancellationToken)
	{
		StringBuilder result = new StringBuilder(Math.Min(maxLength, 512));
		char[] buffer = new char[256];
		while (result.Length <= maxLength)
		{
			int num = await reader.ReadAsync(buffer.AsMemory(), cancellationToken);
			if (num == 0)
			{
				return (result.Length == 0) ? null : result.ToString();
			}
			int num2 = Array.IndexOf(buffer, '\n', 0, num);
			int num3 = ((num2 >= 0) ? num2 : num);
			if (num3 > 0 && buffer[num3 - 1] == '\r')
			{
				num3--;
			}
			if (result.Length + num3 > maxLength)
			{
				return null;
			}
			result.Append(buffer, 0, num3);
			if (num2 >= 0)
			{
				return result.ToString();
			}
		}
		return null;
	}

	private bool IsAuthorized(string? token)
	{
		if (token == null)
		{
			return false;
		}
		try
		{
			byte[] array = Convert.FromHexString(token);
			return array.Length == _sessionToken.Length && CryptographicOperations.FixedTimeEquals(array, _sessionToken);
		}
		catch (FormatException)
		{
			return false;
		}
	}

	private static byte[] ReadSessionToken()
	{
		try
		{
			string environmentVariable = Environment.GetEnvironmentVariable("FOG_PRIME_SESSION_TOKEN");
			Environment.SetEnvironmentVariable("FOG_PRIME_SESSION_TOKEN", null);
			byte[] array = ((environmentVariable == null) ? Array.Empty<byte>() : Convert.FromHexString(environmentVariable));
			if (array.Length != 32)
			{
				throw new InvalidOperationException("FOG Agent requires a valid session token.");
			}
			return array;
		}
		catch (FormatException innerException)
		{
			throw new InvalidOperationException("FOG Agent requires a valid session token.", innerException);
		}
	}

	private static string ReadPipeName()
	{
		string environmentVariable = Environment.GetEnvironmentVariable("FOG_PRIME_PIPE_NAME");
		Environment.SetEnvironmentVariable("FOG_PRIME_PIPE_NAME", null);
		if (!AgentProtocol.IsSessionPipeName(environmentVariable))
		{
			throw new InvalidOperationException("FOG Agent requires a session-specific pipe.");
		}
		return environmentVariable;
	}

	private async Task<AgentResponse> DispatchAsync(AgentRequest request, CancellationToken cancellationToken)
	{
		_ = 7;
		try
		{
			AgentResponse result;
			switch (request.Command.Trim().ToLowerInvariant())
			{
			case "ping":
				result = new AgentResponse(Ok: true, "ready", "pong", request.CorrelationId);
				break;
			case "check-discord-recovery":
			{
				string correlationId = request.CorrelationId;
				result = new AgentResponse(Ok: true, "diagnostic", "Scoped check completed.", correlationId, null, await supervisor.CheckDiscordRecoveryAsync(cancellationToken));
				break;
			}
			case "status":
			{
				AgentRequest request2 = request;
				result = Success("ready", "Status updated.", request2, await supervisor.GetSnapshotAsync(cancellationToken));
				break;
			}
			case "start":
			{
				AgentRequest request2 = request;
				result = Success("ready", "Automatic connection completed.", request2, await supervisor.StartBestAsync(cancellationToken));
				break;
			}
			case "stop":
			{
				AgentRequest request2 = request;
				result = Success("stopped", "Engine stopped.", request2, await supervisor.StopAsync(cancellationToken));
				break;
			}
			case "game-filter-on":
			{
				AgentRequest request2 = request;
				result = Success("ready", "Game filter enabled.", request2, await supervisor.SetGameFilterAsync(enabled: true, cancellationToken));
				break;
			}
			case "game-filter-off":
			{
				AgentRequest request2 = request;
				result = Success("ready", "Game filter disabled.", request2, await supervisor.SetGameFilterAsync(enabled: false, cancellationToken));
				break;
			}
			case "shutdown":
			{
				AgentRequest request2 = request;
				result = Success("stopped", "Agent stopped.", request2, await supervisor.StopAsync(cancellationToken));
				break;
			}
			case "recheck":
			{
				AgentRequest request2 = request;
				result = Success("ready", "Connection checked.", request2, await supervisor.RefreshHealthAsync(cancellationToken));
				break;
			}
			default:
				result = new AgentResponse(Ok: false, "invalid", "Unsupported command.", request.CorrelationId);
				break;
			}
			return result;
		}
		catch (Exception ex)
		{
			LoggerExtensions.LogWarning((ILogger)(object)logger, ex, "Agent command {Command} failed", new object[1] { request.Command });
			return new AgentResponse(Ok: false, "degraded", "The local runtime is not ready.", request.CorrelationId);
		}
	}

	private static AgentResponse Success(string state, string message, AgentRequest request, AgentSnapshot snapshot)
	{
		return new AgentResponse(Ok: true, (snapshot.State == "ready") ? state : snapshot.State, message, request.CorrelationId, snapshot);
	}
}
