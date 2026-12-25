using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FOG.Protocol;

namespace FOG.Agent;

public sealed class ConnectionHealthChecker : IDisposable
{
	internal sealed record ProbeAttempt(bool Ok, int LatencyMs, string Detail, string? FailureStage = null, int? RetryAfterSeconds = null, string? Family=null, int? GatewayRttMs=null);

	internal static readonly TimeSpan StartupAttemptTimeout = TimeSpan.FromSeconds(2L);

	internal static readonly TimeSpan ConfirmationTimeout = TimeSpan.FromSeconds(6L);

	internal static readonly TimeSpan DirectFailureConfirmationDelay = TimeSpan.FromMilliseconds(250L);

	private static readonly string[] GatewayHosts = new string[1] { "gateway.discord.gg" };

	private static readonly string[] DiscordApiEndpoints = new string[1] { "https://discord.com/api/v10/gateway" };

	private static readonly string[] DiscordCdnEndpoints = new string[1] { "https://cdn.discordapp.com/embed/avatars/0.png" };

	private static readonly string[] YouTubeEndpoints = new string[1] { "https://www.youtube.com/generate_204" };

	private readonly HttpClient _httpClient;
    private readonly Func<HttpMessageHandler>? _newHandler;
    private readonly TimeProvider _clock;
    private readonly Func<string,CancellationToken,Task<IPAddress[]>> _resolve;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,DateTimeOffset> _retryAt = new();
    private long _probeEpoch;
	private readonly Func<string,int,DomainSession?>? _domainSession;

	private long _evidenceSinceTicks = DateTimeOffset.UtcNow.Ticks;

	private readonly bool _observeDesktop;

	private readonly Func<string, int, CancellationToken, TimeSpan?, Task<ProbeAttempt>> _tcpProbe;

	private int _gatewayOffset;

	private int _discordApiOffset;

	private int _discordCdnOffset;

	private int _youtubeOffset;

	private static HttpMessageHandler NewHandler() => new HttpClientHandler
    {
        UseProxy = false, AllowAutoRedirect = false, UseCookies = false
    };

    public ConnectionHealthChecker()
        : this(NewHandler(), observeDesktop: true,
            domainSession: new DomainSessions(DomainSessions.UserRules(), new PublicDomainPath(), TimeProvider.System).Begin,
            newHandler: NewHandler)
    {
    }

    internal ConnectionHealthChecker(HttpMessageHandler handler, Func<string, int, CancellationToken, TimeSpan?, Task<ProbeAttempt>>? tcpProbe = null, bool observeDesktop = false, Func<string,int,DomainSession?>? domainSession = null,
        Func<HttpMessageHandler>? newHandler = null, TimeProvider? clock = null,
        Func<string,CancellationToken,Task<IPAddress[]>>? resolve = null)
	{
		_httpClient = new HttpClient(handler)
		{
			Timeout = Timeout.InfiniteTimeSpan
		};
		_tcpProbe = tcpProbe ?? ((host,port,token,timeout) => CheckGatewayAttemptAsync(host,port,token,timeout));
		_observeDesktop = observeDesktop;
		_domainSession = domainSession;
        _newHandler = newHandler;
        _clock = clock ?? TimeProvider.System;
        _resolve = resolve ?? ((host,token) => Dns.GetHostAddressesAsync(host,token));
	}

	// Only recurring checks use domain preferences. Initial qualification, direct
	// VPN handoff and explicit recovery probes must still test the original path.
	internal async Task<ProbeAttempt> RegularHttpAsync(string uri, CancellationToken token, bool confirm=false)
	{
		var target = new Uri(uri);
		using var session = _domainSession?.Invoke(target.IdnHost,target.Port);
		var result = await CheckHttpAttemptAsync(uri,token,client:session?.Client,fresh:confirm);
		token.ThrowIfCancellationRequested();
		session?.Finish(result.Ok,result.FailureStage,result.RetryAfterSeconds);
		return result with {Family=session?.Family};
	}

	internal async Task<ProbeAttempt> RegularGatewayAsync(string host, CancellationToken token)
	{
        using var session = _domainSession?.Invoke(host,443);
        var result=await FreshGatewayAsync(host,token,ConfirmationTimeout,session?.Client);
        token.ThrowIfCancellationRequested();
        session?.Finish(result.Ok,result.FailureStage,result.RetryAfterSeconds);
        return result with {Family=session?.Family};
    }

    private ProbeAttempt? Cooldown(string host)
    {
        var now=_clock.GetUtcNow();
        return _retryAt.TryGetValue(host,out var until) && until>now
            ? new(false,0,"Deferred by Retry-After","retry-later",(int)Math.Ceiling((until-now).TotalSeconds))
            : null;
    }

    internal async Task<ProbeAttempt> FreshGatewayAsync(string host,CancellationToken cancel,TimeSpan timeout,
        HttpMessageInvoker? channel=null)
    {
        cancel.ThrowIfCancellationRequested();
        long epoch=Interlocked.Read(ref _probeEpoch);
        if (Cooldown(host) is {} later) return later;
        var result=channel==null ? await _tcpProbe(host,443,cancel,timeout)
            : await CheckGatewayAttemptAsync(host,443,cancel,timeout,channel);
        cancel.ThrowIfCancellationRequested();
        if (result.RetryAfterSeconds is int delay && epoch==Interlocked.Read(ref _probeEpoch))
            _retryAt[host]=_clock.GetUtcNow().AddSeconds(delay);
        return result;
    }

    public async Task<IReadOnlyList<ProbeResult>> CheckAsync(CancellationToken cancellationToken)
	{
		Task<ProbeResult>[] first = new Task<ProbeResult>[3]
		{
			CheckStableAsync("gateway", (int attempt) => RegularGatewayAsync(Select(GatewayHosts, Volatile.Read(in _gatewayOffset) + attempt), cancellationToken)),
			CheckStableAsync("discord.com", (int attempt) => RegularHttpAsync(Select(DiscordApiEndpoints, Volatile.Read(in _discordApiOffset) + attempt), cancellationToken,attempt>0)),
			CheckStableAsync("cdn.discordapp.com", (int attempt) => RegularHttpAsync(Select(DiscordCdnEndpoints, Volatile.Read(in _discordCdnOffset) + attempt), cancellationToken,attempt>0))
		};
		Task<ProbeResult>[] second = new Task<ProbeResult>[2]
		{
			CheckStableAsync("dns", (int attempt) => CheckDnsAttemptAsync("discord.com", cancellationToken)),
			CheckStableAsync("www.youtube.com", (int attempt) => RegularHttpAsync(Select(YouTubeEndpoints, Volatile.Read(in _youtubeOffset) + attempt), cancellationToken,attempt>0))
		};
		ProbeResult[] results = await Task.WhenAll(first.Concat(second));
		Interlocked.Increment(ref _gatewayOffset);
		Interlocked.Increment(ref _discordApiOffset);
		Interlocked.Increment(ref _discordCdnOffset);
		Interlocked.Increment(ref _youtubeOffset);
		return WithDesktopEvidence(results);
	}

	public async Task<IReadOnlyList<ProbeResult>> CheckStartupAsync(CancellationToken cancellationToken, bool confirm = false, IReadOnlyList<ProbeResult>? previous = null)
	{
		async Task<ProbeResult> Probe(string name, Func<Task<ProbeAttempt>> attempt)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prior = confirm ? previous?.FirstOrDefault(p => p.Name == name) : null;
            if (prior != null && (prior.Ok || !HttpProbePolicy.Retryable(prior.FailureStage))) return prior;
            var result = await CheckOnceAsync(name, attempt);
            if (prior == null || result.Attempts == 0) return result;
            return result with { Attempts = Math.Min(2, prior.Attempts + result.Attempts),
                FailureStage = result.Ok ? prior.FailureStage : result.FailureStage };
        }
        TimeSpan timeout = (confirm ? ConfirmationTimeout : StartupAttemptTimeout);
		ProbeResult[] results = await Task.WhenAll(new Task<ProbeResult>[4]
		{
			Probe("gateway", () => FreshGatewayAsync(Select(GatewayHosts, Volatile.Read(in _gatewayOffset)), cancellationToken, timeout)),
			Probe("discord.com", () => CheckHttpAttemptAsync(Select(DiscordApiEndpoints, Volatile.Read(in _discordApiOffset)), cancellationToken, timeout,fresh:confirm)),
			Probe("cdn.discordapp.com", () => CheckHttpAttemptAsync(Select(DiscordCdnEndpoints, Volatile.Read(in _discordCdnOffset)), cancellationToken, timeout,fresh:confirm)),
			Probe("www.youtube.com", () => CheckHttpAttemptAsync(Select(YouTubeEndpoints, Volatile.Read(in _youtubeOffset)), cancellationToken, timeout,fresh:confirm))
		});
		Interlocked.Increment(ref _gatewayOffset);
		Interlocked.Increment(ref _discordApiOffset);
		Interlocked.Increment(ref _discordCdnOffset);
		Interlocked.Increment(ref _youtubeOffset);
		return WithDesktopEvidence(results);
	}

	private IReadOnlyList<ProbeResult> WithDesktopEvidence(ProbeResult[] results)
	{
		DateTimeOffset since = new DateTimeOffset(Interlocked.Read(in _evidenceSinceTicks), TimeSpan.Zero);
		if (!_observeDesktop)
		{
			return results;
		}
		(bool?, bool?, bool) tuple = DiscordGatewayEvidence.Read(since);
		List<ProbeResult> list = results.ToList();
		bool? flag;
		(flag, _, _) = tuple;
		if (flag.HasValue)
		{
			bool valueOrDefault = flag == true;
			list.Add(new ProbeResult("discord-client", valueOrDefault, 0, valueOrDefault ? "Recent desktop Gateway READY observed" : "Desktop Gateway did not receive OP_HELLO"));
		}
		if (tuple.Item3)
		{
			list.Add(new ProbeResult("discord-voice-idle", Ok: true, 0, "Desktop voice channel closed"));
		}
		else
		{
			flag = tuple.Item2;
			if (flag.HasValue)
			{
				bool valueOrDefault2 = flag == true;
				list.Add(new ProbeResult("discord-voice", valueOrDefault2, 0, valueOrDefault2 ? "Desktop RTC_CONNECTED observed; audibility not verified" : "Voice WebSocket HELLO timed out"));
			}
		}
		return list;
	}

	internal void BeginProfileObservation()
	{
		Interlocked.Exchange(ref _evidenceSinceTicks, DateTimeOffset.UtcNow.Ticks);
        Interlocked.Increment(ref _probeEpoch);
        _retryAt.Clear();
	}

	public async Task<IReadOnlyList<ProbeResult>> CheckDirectAsync(CancellationToken cancellationToken)
	{
		IReadOnlyList<ProbeResult> readOnlyList = await CheckStartupAsync(cancellationToken);
		if (!readOnlyList.Any(result=>!result.Ok && HttpProbePolicy.Retryable(result.FailureStage)))
		{
			return readOnlyList;
		}
		await Task.Delay(DirectFailureConfirmationDelay, cancellationToken);
		return await CheckStartupAsync(cancellationToken, confirm: true, previous: readOnlyList);
	}

	private static async Task<ProbeResult> CheckOnceAsync(string name, Func<Task<ProbeAttempt>> attemptFactory)
	{
		ProbeAttempt probeAttempt = await attemptFactory();
		return new ProbeResult(name, probeAttempt.Ok, probeAttempt.LatencyMs, $"{(probeAttempt.Ok ? 1 : 0)}/1; {probeAttempt.Detail}") { FailureStage = probeAttempt.FailureStage, RetryAfterSeconds = probeAttempt.RetryAfterSeconds,
                GatewayRttMs=probeAttempt.Ok ? probeAttempt.GatewayRttMs : null,
                Family=probeAttempt.Family, Attempts=probeAttempt.FailureStage=="retry-later" ? 0 : 1 };
	}

	internal static async Task<ProbeResult> CheckStableAsync(string name, Func<int, Task<ProbeAttempt>> attemptFactory)
	{
		var first = await attemptFactory(0);
        bool repeat = !first.Ok && HttpProbePolicy.Retryable(first.FailureStage);
        var last = repeat ? await attemptFactory(1) : first;
        int attempts = (repeat ? 2 : 1) - (last.FailureStage=="retry-later" ? 1 : 0);
        int elapsed = repeat ? (first.LatencyMs+last.LatencyMs)/2 : last.LatencyMs;
        return new ProbeResult(name,last.Ok,elapsed,$"{(last.Ok?1:0)}/{attempts}; {last.Detail}")
        {
            Attempts=attempts, RetryAfterSeconds=last.RetryAfterSeconds, Family=last.Family,
            GatewayRttMs=last.Ok ? last.GatewayRttMs : null,
            FailureStage=last.Ok ? first.FailureStage : last.FailureStage
        };
    }

    internal async Task<IReadOnlyList<ProbeResult>> CheckManualAsync(CancellationToken token)
    {
        // Original paths, no user-domain preference and no learning on a manual check.
        var services = CheckStartupAsync(token,confirm:true);
        var dns = CheckOnceAsync("dns",()=>CheckDnsAttemptAsync("discord.com",token));
        await Task.WhenAll(services,dns);
        return (await services).Append(await dns).ToArray();
    }

    internal async Task<ProbeAttempt> CheckDnsAttemptAsync(string host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Stopwatch watch = Stopwatch.StartNew();
		try
		{
			using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			deadline.CancelAfter(TimeSpan.FromSeconds(3L));
			IPAddress[] array = await _resolve(host, deadline.Token);
			return new ProbeAttempt(array.Length != 0, (int)watch.ElapsedMilliseconds, $"{host}: {array.Length} addresses", array.Length == 0 ? "dns-missing" : null);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex2)
		{
			return new ProbeAttempt(Ok: false, (int)watch.ElapsedMilliseconds, host + ": " + ex2.GetType().Name, ProbeTrace.DnsFailure(ex2));
		}
	}

	internal static async Task<ProbeAttempt> CheckGatewayAttemptAsync(string host, int port, CancellationToken cancellationToken, TimeSpan? timeout = null, HttpMessageInvoker? channel = null)
	{
		Stopwatch watch = Stopwatch.StartNew();
		using var trace = new ProbeTrace();
        using var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails=true;
        using var original=channel==null ? new HttpMessageInvoker(NewHandler()) : null;
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout ?? ConfirmationTimeout);
            var endpoint=new Uri($"wss://{host}:{port}/?v=10&encoding=json");
            await socket.ConnectAsync(endpoint,channel ?? original!,deadline.Token);
            trace.Mark("gateway");
			int? rtt = await GatewayHandshake.MeasureHeartbeatAsync(socket, deadline.Token);
            bool flag = rtt.HasValue;
			socket.Abort();
			return new ProbeAttempt(flag, (int)watch.ElapsedMilliseconds, $"{host}: WebSocket HELLO + heartbeat ACK valid={flag}; synthetic session only", flag ? null : "gateway", GatewayRttMs:rtt);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex2)
		{
			if ((int)socket.HttpStatusCode>=200)
            {
                System.Net.Http.Headers.RetryConditionHeaderValue? retry=null;
                if (socket.HttpResponseHeaders?.TryGetValue("Retry-After",out var values)==true)
                    System.Net.Http.Headers.RetryConditionHeaderValue.TryParse(values.FirstOrDefault(),out retry);
                return new ProbeAttempt(false,(int)watch.ElapsedMilliseconds,"WebSocket upgrade refused",
                    HttpProbePolicy.Failure(socket.HttpStatusCode),
                    HttpProbePolicy.Delay(socket.HttpStatusCode,retry,DateTimeOffset.UtcNow));
            }
            return new ProbeAttempt(Ok: false, (int)watch.ElapsedMilliseconds, host + ": " + ex2.GetType().Name, trace.Failure(ex2));
		}
	}


	internal async Task<ProbeAttempt> CheckHttpAttemptAsync(string uri, CancellationToken cancellationToken, TimeSpan? timeout = null, HttpClient? client = null, bool fresh=false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var endpoint=new Uri(uri);
        long epoch=Interlocked.Read(ref _probeEpoch);
        if (Cooldown(endpoint.IdnHost) is {} later) return later;
        using var cold = fresh && client==null && _newHandler!=null ?
            new HttpClient(_newHandler()){Timeout=Timeout.InfiniteTimeSpan} : null;
        Stopwatch watch = Stopwatch.StartNew();
		using var trace = new ProbeTrace();
		try
		{
			using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri);
			request.Headers.UserAgent.ParseAdd("FOG-Prime-Agent/1.0");
			using CancellationTokenSource timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeoutSource.CancelAfter(timeout ?? ConfirmationTimeout);
			using HttpResponseMessage response = await (client ?? cold ?? _httpClient).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token);
			trace.Mark("response");
			int status = (int)response.StatusCode;
			var delay=HttpProbePolicy.Delay(response,_clock.GetUtcNow());
            if (delay.HasValue && epoch==Interlocked.Read(ref _probeEpoch) && !cancellationToken.IsCancellationRequested)
                _retryAt[endpoint.IdnHost]=_clock.GetUtcNow().AddSeconds(delay.Value);
			bool ok = IsExpectedHttpStatus(endpoint, response.StatusCode);
			if (ok && endpoint.AbsolutePath == "/api/v10/gateway")
			{
				await using Stream body = await response.Content.ReadAsStreamAsync(timeoutSource.Token);
				byte[] bytes = new byte[4097];
				int count;
				int num;
				for (count = 0; count < bytes.Length; count += num)
				{
					num = await body.ReadAsync(bytes.AsMemory(count), timeoutSource.Token);
					if (num == 0)
					{
						break;
					}
				}
				ok = count <= 4096 && IsGatewayResponse(bytes.AsMemory(0, count));
			}
			if (ok && endpoint.Host == "cdn.discordapp.com")
			{
				await using Stream body = await response.Content.ReadAsStreamAsync(timeoutSource.Token);
				byte[] bytes = new byte[8];
				await body.ReadExactlyAsync(bytes, timeoutSource.Token);
				ok = ((ReadOnlySpan<byte>)bytes.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)new byte[8] { 137, 80, 78, 71, 13, 10, 26, 10 });
			}
			return new ProbeAttempt(ok, (int)watch.ElapsedMilliseconds, $"{endpoint.Host}: HTTP {status}; expected response={ok}", ok ? null : HttpProbePolicy.Failure(response.StatusCode),delay);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex3)
		{
			return new ProbeAttempt(Ok: false, (int)watch.ElapsedMilliseconds, new Uri(uri).Host + ": " + ex3.GetType().Name, trace.Failure(ex3));
		}
	}

	internal static bool IsExpectedHttpStatus(Uri endpoint, HttpStatusCode status)
	{
		if (endpoint.AbsolutePath == "/generate_204")
		{
			return status == HttpStatusCode.NoContent;
		}
		if (endpoint.AbsolutePath == "/api/v10/gateway")
		{
			return status == HttpStatusCode.OK;
		}
		if (endpoint.Host == "cdn.discordapp.com" && endpoint.AbsolutePath == "/embed/avatars/0.png")
		{
			return status == HttpStatusCode.OK;
		}
		return false;
	}

	internal static bool IsGatewayResponse(ReadOnlyMemory<byte> bytes)
	{
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(bytes);
			JsonElement value;
			Uri result;
			return jsonDocument.RootElement.ValueKind == JsonValueKind.Object && jsonDocument.RootElement.TryGetProperty("url", out value) && value.ValueKind == JsonValueKind.String && Uri.TryCreate(value.GetString(), UriKind.Absolute, out result) && result.Scheme == "wss" && result.Host == "gateway.discord.gg" && result.IsDefaultPort && result.UserInfo.Length == 0;
		}
		catch (JsonException)
		{
			return false;
		}
	}

    internal static bool IsGatewayHello(ReadOnlyMemory<byte> bytes) => GatewayHandshake.IsGatewayHello(bytes);

	private static string Select(IReadOnlyList<string> values, int index)
	{
		return values[Math.Abs(index % values.Count)];
	}

	public void Dispose()
	{
		_httpClient.Dispose();
	}
}
