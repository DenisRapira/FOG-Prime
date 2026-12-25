using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FOG.Protocol;

namespace FOG.WebView2;

internal sealed class AgentClient
{
	private const string AgentHashResource = "FOG.WebView2.TrustedAgent.sha256";

	internal const int MaxConsecutiveAuthenticationFailures = 3;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly SemaphoreSlim _startupGate = new SemaphoreSlim(1, 1);

	private readonly string _sessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

	private readonly string _pipeName = "fog-prime-session-" + Guid.NewGuid().ToString("N");

	private ProcessLifetimeJob? _processJob;

	private readonly string _agentPath = PackagePaths.Agent(AppContext.BaseDirectory);

	private readonly string _enginePath = PackagePaths.Engine(AppContext.BaseDirectory);

	private Process? _spawnedAgent;

	private bool _sessionPrepared;


    internal static async Task<int> CheckAddressAsync(string host,CancellationToken cancel)
    {
        var path=PackagePaths.Agent(AppContext.BaseDirectory);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        using var verified=await VerifyAgentIntegrityAsync(path,limit.Token);
        var start=new ProcessStartInfo(path){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
        start.ArgumentList.Add("--domain");
        start.ArgumentList.Add("check");
        start.ArgumentList.Add(FOG.Agent.DomainName.Parse(host));
        using var child=Process.Start(start) ?? throw new IOException();
        try {await child.WaitForExitAsync(limit.Token);return child.ExitCode;}
        finally {if(!child.HasExited) child.Kill();}
    }

	public async Task<AgentResponse> SendAsync(string command, CancellationToken cancellationToken)
	{
		await EnsureAvailableAsync(cancellationToken);
		return await SendConnectedAsync(command, cancellationToken);
	}

    internal async Task<ManualNetworkResult> CheckServicesAsync(CancellationToken token)
    {
        // Do not call EnsureAvailableAsync: opening Pulse must not start a helper.
        if (_spawnedAgent == null || _spawnedAgent.HasExited)
            return await ManualNetworkCheck.RunAsync(token);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(16));
        var result=await SendConnectedAsync("recheck",limit.Token);
        if (!result.Ok) throw new InvalidDataException("Check unavailable.");
        if (result.Snapshot?.State=="stopped") return await ManualNetworkCheck.RunAsync(token);
        return ManualNetworkCheck.FromSnapshot(result.Snapshot);
    }

	public Task<AgentResponse> CheckDiscordRecoveryAsync(CancellationToken cancellationToken)
	{
		Process spawnedAgent = _spawnedAgent;
		if (spawnedAgent == null || spawnedAgent.HasExited)
		{
			throw new InvalidOperationException("The current Agent session is unavailable.");
		}
		return SendConnectedAsync("check-discord-recovery", cancellationToken);
	}

	public async Task ShutdownAsync(CancellationToken cancellationToken)
	{
		try
		{
			await SendConnectedAsync("shutdown", cancellationToken);
		}
		catch (Exception exception)
		{
			DiagnosticLog.Write("UI", "Agent did not accept the graceful shutdown request", exception);
		}
		Process spawned = _spawnedAgent;
		if (spawned != null && !spawned.HasExited)
		{
			try
			{
				await spawned.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(5L), cancellationToken);
			}
			catch (Exception ex) when ((ex is TimeoutException || ex is OperationCanceledException) ? true : false)
			{
				TryTerminate(spawned);
			}
		}
		TerminateOwnedProcesses("FOG.Engine", _enginePath);
		TerminateOwnedProcesses("FOG.Agent", _agentPath);
		_spawnedAgent?.Dispose();
		_spawnedAgent = null;
		_processJob?.Dispose();
		_processJob = null;
	}

	private async Task EnsureAvailableAsync(CancellationToken cancellationToken)
	{
		await _startupGate.WaitAsync(cancellationToken);
		try
		{
			// A slow pipe or malformed reply cannot prove the owned process has exited.
			if (_spawnedAgent is { HasExited: false }) return;
			_spawnedAgent?.Dispose();
			_spawnedAgent = null;
			if (!_sessionPrepared)
			{
				_sessionPrepared = true;
				TerminateOwnedProcesses("FOG.Engine", _enginePath);
				TerminateOwnedProcesses("FOG.Agent", _agentPath);
				await Task.Delay(300, cancellationToken);
			}
			using (await VerifyAgentIntegrityAsync(_agentPath, cancellationToken))
			{
				DiagnosticLog.Write("UI", "Agent integrity check passed");
				var spawnedAgent = _spawnedAgent;
				if ((spawnedAgent == null || spawnedAgent.HasExited) ? true : false)
				{
					_spawnedAgent?.Dispose();
					ProcessStartInfo processStartInfo = new ProcessStartInfo
					{
						FileName = _agentPath,
						WorkingDirectory = PackagePaths.BackendDirectory(AppContext.BaseDirectory),
						UseShellExecute = false,
						CreateNoWindow = true,
						WindowStyle = ProcessWindowStyle.Hidden,
						RedirectStandardOutput = true,
						RedirectStandardError = true,
						StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
						StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
					};
					processStartInfo.Environment["FOG_PRIME_SESSION_TOKEN"] = _sessionToken;
					processStartInfo.Environment["FOG_PRIME_PIPE_NAME"] = _pipeName;
					if (_processJob == null)
					{
						_processJob = new ProcessLifetimeJob();
					}
					_spawnedAgent = Process.Start(processStartInfo) ?? throw new InvalidOperationException("FOG Prime Agent could not be started.");
					try
					{
						_processJob.Attach(_spawnedAgent);
					}
					catch
					{
						TryTerminate(_spawnedAgent);
						_spawnedAgent.Dispose();
						_spawnedAgent = null;
						throw;
					}
					AttachDiagnostics(_spawnedAgent);
					DiagnosticLog.Write("UI", $"Agent process started; pid={_spawnedAgent.Id}");
				}
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    for (int attempt=0; attempt<30; attempt++)
                    {
                        if (_spawnedAgent.HasExited)
                        {
                            DiagnosticLog.Write("UI","Agent exited during startup; code="+FormatExitCode(_spawnedAgent.ExitCode));
                            throw new InvalidOperationException($"FOG Prime Agent exited with code {_spawnedAgent.ExitCode}.");
                        }
                        if (await CanAuthenticateAsync(deadline.Token))
                        {
                            DiagnosticLog.Write("UI","Agent handshake confirmed");
                            return;
                        }
                        await Task.Delay(250,deadline.Token);
                    }
                }
                catch(OperationCanceledException) when(!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
                {
                    throw new TimeoutException("Agent handshake timed out.");
                }
				throw new TimeoutException("FOG Prime Agent did not become available.");
			}
		}
		finally
		{
			_startupGate.Release();
		}
	}


	private async Task<bool> CanAuthenticateAsync(CancellationToken cancellationToken)
	{
		try
		{
			AgentResponse agentResponse = await SendConnectedAsync("ping", cancellationToken, 300);
			return agentResponse.Ok && agentResponse.Message == "pong";
		}
		catch (Exception ex) when ((ex is IOException || ex is TimeoutException || ex is OperationCanceledException || ex is InvalidDataException || ex is JsonException) ? true : false)
		{
			return false;
		}
	}

	private Task<AgentResponse> SendConnectedAsync(string command, CancellationToken cancellationToken)
	{
		return SendConnectedAsync(command, cancellationToken, 3000);
	}

	private async Task<AgentResponse> SendConnectedAsync(string command, CancellationToken cancellationToken, int connectTimeoutMs)
	{
		AgentResponse result;
		await using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
		{
			await pipe.ConnectAsync(connectTimeoutMs, cancellationToken);
			Process spawnedAgent = _spawnedAgent;
			if (spawnedAgent == null || spawnedAgent.HasExited)
			{
				throw new InvalidDataException("Agent session is not active.");
			}
			PipeServerIdentity.Verify(pipe, spawnedAgent.Id);
			AgentResponse agentResponse2;
			await using (StreamWriter writer = new StreamWriter(pipe, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), -1, leaveOpen: true)
			{
				AutoFlush = true
			})
			{
				using StreamReader reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, -1, leaveOpen: true);
				AgentRequest request = new AgentRequest(command, Guid.NewGuid().ToString("N"), _sessionToken);
				await writer.WriteLineAsync(JsonSerializer.Serialize(request, Json));
				TimeSpan responseTimeout = GetResponseTimeout(command);
				string text = await reader.ReadLineAsync(cancellationToken).AsTask().WaitAsync(responseTimeout, cancellationToken);
				AgentResponse agentResponse = ((text == null) ? new AgentResponse(Ok: false, "degraded", "Agent did not return a response.", request.CorrelationId) : (JsonSerializer.Deserialize<AgentResponse>(text, Json) ?? new AgentResponse(Ok: false, "degraded", "Agent returned invalid data.", request.CorrelationId)));
				if (!agentResponse.Ok && agentResponse.State == "invalid" && agentResponse.CorrelationId == null)
					throw new UnauthorizedAccessException("Agent rejected the session.");
				if (!string.Equals(agentResponse.CorrelationId, request.CorrelationId, StringComparison.Ordinal))
				{
					throw new InvalidDataException("Agent returned a mismatched response.");
				}
				agentResponse2 = agentResponse;
			}
			result = agentResponse2;
		}
		return result;
	}

	internal static TimeSpan GetResponseTimeout(string command)
	{
        if (command.Equals("ping",StringComparison.OrdinalIgnoreCase)) return TimeSpan.FromSeconds(1);
		if (!command.Equals("check-discord-recovery", StringComparison.OrdinalIgnoreCase))
		{
			if (!command.Equals("start", StringComparison.OrdinalIgnoreCase) && !command.Equals("game-filter-on", StringComparison.OrdinalIgnoreCase) && !command.Equals("game-filter-off", StringComparison.OrdinalIgnoreCase) && !command.Equals("recheck", StringComparison.OrdinalIgnoreCase))
			{
				if (!command.Equals("stop", StringComparison.OrdinalIgnoreCase) && !command.Equals("shutdown", StringComparison.OrdinalIgnoreCase))
				{
					return TimeSpan.FromSeconds(10L);
				}
				return TimeSpan.FromSeconds(30L);
			}
			return TimeSpan.FromSeconds(90L);
		}
		return TimeSpan.FromSeconds(55L);
	}



	private static void AttachDiagnostics(Process process)
	{
		process.EnableRaisingEvents = true;
		process.OutputDataReceived += (object _, DataReceivedEventArgs eventArgs) =>
		{
			if (!string.IsNullOrWhiteSpace(eventArgs.Data))
			{
				DiagnosticLog.AgentLine(eventArgs.Data);
			}
		};
		process.ErrorDataReceived += (object _, DataReceivedEventArgs eventArgs) =>
		{
			if (!string.IsNullOrWhiteSpace(eventArgs.Data))
			{
				DiagnosticLog.AgentLine(eventArgs.Data);
			}
		};
		process.Exited += (object? _, EventArgs _) =>
		{
			DiagnosticLog.Write("UI", "Agent process exited; code=" + FormatExitCode(TryGetExitCode(process)));
		};
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
	}

	private static int? TryGetExitCode(Process process)
	{
		try
		{
			return process.ExitCode;
		}
		catch (InvalidOperationException)
		{
			return null;
		}
	}

	private static string FormatExitCode(int? exitCode)
	{
		if (exitCode.HasValue)
		{
			int valueOrDefault = exitCode.GetValueOrDefault();
			return $"{valueOrDefault} (0x{(uint)valueOrDefault:X8})";
		}
		return "unavailable";
	}

	private static async Task<FileReadLease> VerifyAgentIntegrityAsync(string agentPath, CancellationToken cancellationToken)
	{
		if (!File.Exists(agentPath))
		{
			throw new FileNotFoundException("FOG Prime Agent is not installed.", agentPath);
		}
		FileReadLease result;
		await using (Stream resource = typeof(AgentClient).Assembly.GetManifestResourceStream("FOG.WebView2.TrustedAgent.sha256") ?? throw new InvalidDataException("Trusted Agent hash is missing from this build."))
		{
			using StreamReader reader = new StreamReader(resource, Encoding.ASCII);
			string expected = (await reader.ReadToEndAsync(cancellationToken)).Trim();
			if (expected.Length != 64)
			{
				throw new InvalidDataException("Trusted Agent hash is invalid.");
			}
			FileReadLease lease = FileReadLease.LockDirectories(Path.GetDirectoryName(agentPath));
			try
			{
				if (!Convert.ToHexString(await SHA256.HashDataAsync(lease.OpenRead(agentPath), cancellationToken)).Equals(expected, StringComparison.OrdinalIgnoreCase))
				{
					throw new InvalidDataException("FOG Prime Agent integrity check failed.");
				}
				result = lease;
			}
			catch
			{
				lease.Dispose();
				throw;
			}
		}
		return result;
	}

	private static void TerminateOwnedProcesses(string processName, string expectedPath)
	{
		Process[] processesByName = Process.GetProcessesByName(processName);
		foreach (Process process in processesByName)
		{
			using (process)
			{
				if (HasExecutablePath(process, expectedPath))
				{
					TryTerminate(process);
				}
			}
		}
	}

	private static bool HasExecutablePath(Process process, string expectedPath)
	{
		try
		{
			string text = process.MainModule?.FileName;
			return text != null && Path.GetFullPath(text).Equals(expectedPath, StringComparison.OrdinalIgnoreCase);
		}
		catch (Exception ex) when ((ex is InvalidOperationException || ex is Win32Exception || ex is NotSupportedException) ? true : false)
		{
			return false;
		}
	}

	private static void TryTerminate(Process process)
	{
		try
		{
			if (!process.HasExited)
			{
				process.Kill(entireProcessTree: true);
				process.WaitForExit(3000);
			}
		}
		catch (Exception ex) when ((ex is InvalidOperationException || ex is Win32Exception || ex is NotSupportedException) ? true : false)
		{
		}
	}
}
