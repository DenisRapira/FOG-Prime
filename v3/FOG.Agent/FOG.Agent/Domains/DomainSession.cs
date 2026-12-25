#nullable enable
using System;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.Agent;

// An in-process outbound handler. The caller still owns TLS/SNI, certificate
// validation, method, content checks and cancellation. Never listens on a port.
internal sealed class DomainSessions(DomainRules rules,IDomainPath path,TimeProvider clock)
{
    internal static DomainRules UserRules() => new(Path.Combine(new AgentOptions().ResolveDataDirectory(),"domains-v1"));

    internal DomainSession? Begin(string host, int port=443)
    {
        if (port!=443) return null;
        try
        {
            var rule=rules.Read(host);
            if (rule==null) return null;
            _=path.Context();
            return new DomainSession(rule,new DomainConnector(rules,path,clock));
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    internal static bool Unavailable(Exception ex) => ex is IOException or InvalidDataException or
        UnauthorizedAccessException or JsonException or NetworkInformationException or InvalidOperationException or ArgumentException;
}

internal sealed class DomainSession : IDisposable
{
    private readonly SavedRule _rule;
    private readonly DomainConnector _connector;
    private Flow? _flow;
    private int _started;
    internal string? Family => _flow?.Family;
    internal SocketsHttpHandler Handler { get; }
    internal HttpClient Client { get; }

    internal DomainSession(SavedRule rule,DomainConnector connector)
    {
        _rule=rule;
        _connector=connector;
        Handler=new SocketsHttpHandler
        {
            UseProxy=false, AllowAutoRedirect=false, UseCookies=false,
            ConnectCallback=OpenAsync
        };
        Client=new HttpClient(Handler) { Timeout=Timeout.InfiniteTimeSpan };
    }

    private async ValueTask<Stream> OpenAsync(SocketsHttpConnectionContext context,CancellationToken cancel)
    {
        var destination=context.DnsEndPoint;
        if (destination.Port!=443 || DomainName.Parse(destination.Host)!=_rule.Domain ||
            Interlocked.Exchange(ref _started,1)!=0)
            throw new InvalidOperationException("Handler is bound to one exact connection.");
        _flow=await _connector.OpenAsync(_rule.Domain,_rule.Id,cancel);
        return _flow.Stream;
    }

    internal Decision? Finish(bool accepted,string? stage=null,int? delay=null)
    {
        // A storage error must not turn a successful service check into an outage.
        try
        {
            string? neutral=!accepted && stage!=null && !FOG.Protocol.HttpProbePolicy.Retryable(stage) ? stage : null;
            return _flow?.Finish(accepted,neutral,delay);
        }
        catch (Exception ex) when (DomainSessions.Unavailable(ex)) { return null; }
    }

    public void Dispose() => Client.Dispose();
}
