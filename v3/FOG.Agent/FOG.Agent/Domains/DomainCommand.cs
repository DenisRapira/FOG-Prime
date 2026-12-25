#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using FOG.Protocol;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

internal static class DomainCommand
{
    internal static async Task<int> RunAsync(string[] args, DomainRules rules, TextWriter output, CancellationToken token,
        Func<string,int,DomainSession?>? begin = null)
    {
        if (args.Length != 3 || args[0] != "--domain")
            return Usage(output);
        try
        {
            token.ThrowIfCancellationRequested();
            string host = DomainName.Parse(args[2]);
            switch (args[1])
            {
                case "add":
                    var rule = rules.Add(host);
                    output.WriteLine($"Saved {rule.Domain}; revision={rule.Revision}.");
                    break;
                case "remove":
                    output.WriteLine(rules.Remove(host) ? "Rule removed." : "No rule.");
                    break;
                case "show":
                    var saved = rules.Read(host);
                    if (saved==null) { output.WriteLine("No rule."); return 3; }
                    output.WriteLine($"{host}: {saved.State.Mode}; revision={saved.Revision}");
                    foreach (var e in saved.Recent)
                        output.WriteLine(JsonSerializer.Serialize(e, new JsonSerializerOptions
                        { Converters = {new System.Text.Json.Serialization.JsonStringEnumConverter()} }));
                    break;
                case "check":
                    if (Deferred(rules.Read(host),DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
                    {
                        output.WriteLine("Waiting for Retry-After.");
                        return (int)AddressCheck.Later;
                    }
                    begin ??= new DomainSessions(rules,new PublicDomainPath(),TimeProvider.System).Begin;
                    using (var session = begin(host,443))
                    {
                        if (session==null)
                        {
                            output.WriteLine("No usable rule, network unavailable or VPN active. No request sent.");
                            return 3;
                        }
                        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(10));
                        bool telegram=host=="web.telegram.org";
                        using var request=CreateRequest(host);
                        using var trace=new ProbeTrace();
                        try
                        {
                            using var response=await session.Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
                            trace.Mark("response");
                            int status=(int)response.StatusCode;
                            bool ok=telegram ? await IsStartPage(response,timeout.Token) : status is >=200 and <300;
                            var failure=ok?null:HttpProbePolicy.Failure(response.StatusCode);
                            var delay=HttpProbePolicy.Delay(response,DateTimeOffset.UtcNow);
                            token.ThrowIfCancellationRequested();
                            var decision=session.Finish(ok,failure,delay);
                            output.WriteLine($"HTTP {status}; {decision?.Reason ?? "unrecorded"}; {decision?.Action}");
                            if (!ok) return (int)Code(failure);
                            if (decision==null) return (int)AddressCheck.Inconclusive;
                            return (int)(telegram?AddressCheck.Page:AddressCheck.Responded);
                        }
                        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
                        {
                            token.ThrowIfCancellationRequested();
                            var stage=trace.Failure(ex);
                            session.Finish(false,stage);
                            output.WriteLine("HTTPS stage: "+ConnectivityTracker.Stage(stage));
                            return (int)Code(stage);
                        }
                    }
                default:
                    return Usage(output);
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or JsonException or InvalidOperationException or System.Net.Sockets.SocketException
            or System.Net.NetworkInformation.NetworkInformationException)
        {
            output.WriteLine("Domain operation rejected: "+ex.GetType().Name);
            return 2;
        }
    }

    internal static HttpRequestMessage CreateRequest(string host)
    {
        host=DomainName.Parse(host);
        return new(host=="web.telegram.org"?HttpMethod.Get:HttpMethod.Head,new Uri("https://"+host+"/"));
    }

    internal static bool Deferred(SavedRule? rule,long now)
    {
        if (rule?.Recent.LastOrDefault() is not {} last || last.At>now ||
            !last.Verification.StartsWith("defer:",StringComparison.Ordinal)) return false;
        return int.TryParse(last.Verification.AsSpan(6),out int seconds) && seconds is >0 and <=86400 &&
            now-last.At < 1000L*seconds;
    }

    internal static AddressCheck Code(string? stage)=>stage switch
    {
        "dns-missing"=>AddressCheck.MissingName, "dns-refused"=>AddressCheck.Refused,
        "dns-timeout"=>AddressCheck.DnsTimeout, "dns"=>AddressCheck.Dns,
        "tcp"=>AddressCheck.Tcp, "tls-rejected"=>AddressCheck.TlsRejected, "tls"=>AddressCheck.Tls,
        "auth"=>AddressCheck.Login, "redirect"=>AddressCheck.Redirect, "forbidden"=>AddressCheck.Forbidden,
        "method"=>AddressCheck.Unsupported, "rate-limit" or "retry-later"=>AddressCheck.Later,
        "server"=>AddressCheck.Server, "response"=>AddressCheck.Unexpected,
        "timeout"=>AddressCheck.TimedOut, _=>AddressCheck.Inconclusive
    };

    internal static async Task<bool> IsStartPage(HttpResponseMessage response,CancellationToken cancel)
    {
        if ((int)response.StatusCode!=200 ||
            !string.Equals(response.Content.Headers.ContentType?.MediaType,"text/html",StringComparison.OrdinalIgnoreCase))
            return false;
        await using var body=await response.Content.ReadAsStreamAsync(cancel);
        var bytes=new byte[8192];
        int offset=0;
        while (offset<bytes.Length)
        {
            int read=await body.ReadAsync(bytes.AsMemory(offset),cancel);
            if (read==0) break;
            offset+=read;
        }
        var html=Encoding.UTF8.GetString(bytes,0,offset);
        int start=html.IndexOf("<title",StringComparison.OrdinalIgnoreCase);
        if (!html.Contains("<html",StringComparison.OrdinalIgnoreCase) || start<0) return false;
        int end=html.IndexOf("</title>",start,StringComparison.OrdinalIgnoreCase);
        return end>start && html.AsSpan(start,end-start).Contains("Telegram",StringComparison.OrdinalIgnoreCase);
    }

    private static int Usage(TextWriter output)
    {
        output.WriteLine("FOG.Agent --domain add|show|check|remove <exact-domain>");
        return 2;
    }
}
