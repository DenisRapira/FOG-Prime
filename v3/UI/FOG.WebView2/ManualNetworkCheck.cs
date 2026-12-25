using System;
using System.IO;
using System.Linq;
using FOG.Protocol;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.WebView2;

internal static class ManualNetworkCheck
{
    internal static ManualNetworkResult FromSnapshot(AgentSnapshot? snapshot)
    {
        if(snapshot?.Connectivity is not {} report || !report.Fresh(DateTimeOffset.UtcNow))
            throw new InvalidDataException("No fresh measurements.");
        ManualEndpointResult Read(string name)
        {
            var result=snapshot.Probes.FirstOrDefault(x=>x.Name==name);
            return new(result?.Ok==true,result?.LatencyMs??0,report.MeasuredAt)
            {
                GatewayRttMs = result is { Ok:true, Name:"gateway" } ? result.GatewayRttMs : null
            };
        }
        return new(Read("gateway"),Read("www.youtube.com")){Report=report};
    }

	internal static async Task<ManualNetworkResult> RunAsync(CancellationToken cancellationToken)
	{
		Task<ManualEndpointResult> discord = MeasureAsync(async (CancellationToken ct) =>
		{
			using ClientWebSocket socket = new ClientWebSocket();
			using var channel=new HttpMessageInvoker(new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false});
            await socket.ConnectAsync(new Uri("wss://gateway.discord.gg/?v=10&encoding=json"), channel, ct);
			int? rtt = await GatewayHandshake.MeasureHeartbeatAsync(socket,ct);
            socket.Abort();
            return (rtt.HasValue, rtt);
		}, cancellationToken);
		Task<ManualEndpointResult> youtube = MeasureAsync(async (CancellationToken ct) =>
		{
			using HttpClient client = new HttpClient(new HttpClientHandler
			{
				AllowAutoRedirect = false,
				UseCookies = false
			});
			using HttpResponseMessage httpResponseMessage = await client.GetAsync("https://www.youtube.com/generate_204", HttpCompletionOption.ResponseHeadersRead, ct);
			return (httpResponseMessage.StatusCode == HttpStatusCode.NoContent, null);
		}, cancellationToken);
		InlineArray2<Task<ManualEndpointResult>> buffer = default;
		buffer[0] = discord;
		buffer[1] = youtube;
		await Task.WhenAll<ManualEndpointResult>(buffer);
		return new ManualNetworkResult(await discord, await youtube);
	}

	private static async Task<ManualEndpointResult> MeasureAsync(Func<CancellationToken, Task<(bool Ok, int? GatewayRttMs)>> probe, CancellationToken cancellationToken)
	{
		using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		budget.CancelAfter(TimeSpan.FromSeconds(6L));
		Stopwatch timer = Stopwatch.StartNew();
		bool ok;
        int? rtt=null;
		try
		{
			(ok,rtt) = await probe(budget.Token).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (Exception ex) when ((ex is HttpRequestException || ex is WebSocketException || ex is OperationCanceledException) ? true : false)
		{
			cancellationToken.ThrowIfCancellationRequested();
			ok = false;
		}
		return new ManualEndpointResult(ok, timer.ElapsedMilliseconds, DateTimeOffset.UtcNow) {GatewayRttMs = rtt};
	}
}
