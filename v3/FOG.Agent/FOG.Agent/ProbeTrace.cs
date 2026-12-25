#nullable enable
using System;
using System.Diagnostics.Tracing;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;

namespace FOG.Agent;

// One process-wide listener; correlate only events flowing with this probe.
// Never read event payloads (addresses, URLs or header values).
internal sealed class ProbeTrace : IDisposable
{
    private static readonly AsyncLocal<ProbeTrace?> Active = new();
    private static readonly Lazy<Events> Listener = new(() => new Events());
    private readonly ProbeTrace? _previous;
    private volatile string? _stage;

    public ProbeTrace()
    {
        _ = Listener.Value;
        _previous = Active.Value;
        Active.Value = this;
    }

    internal static void MarkCurrent(string stage) => Active.Value?.Mark(stage);

    public void Mark(string stage) => _stage = stage;
    public void Dispose() => Active.Value = _previous;

    public string Failure(Exception error)
    {
        if (_stage is "gateway" or "response") return _stage;
        bool dns = _stage=="dns";
        for (Exception? ex = error; ex != null; ex = ex.InnerException)
        {
            switch (ex)
            {
                case AuthenticationException:
                case HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }:
                    // May be trust, host-name or TLS negotiation. Never retry as a transport timeout.
                    return "tls-rejected";
                case HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError }:
                    dns=true;
                    break;
                case HttpRequestException { HttpRequestError: HttpRequestError.HttpProtocolError or HttpRequestError.InvalidResponse }:
                    return "http";
                case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData }:
                    return "dns-missing";
                case SocketException { SocketErrorCode: SocketError.TryAgain }:
                    return "dns";
                case SocketException socket:
                    return dns ? DnsFailure(socket) : _stage ?? "tcp";
            }
        }
        if (dns) return DnsFailure(error);
        return _stage ?? (error is OperationCanceledException ? "timeout" : "unknown");
    }

    internal static string DnsFailure(Exception ex) => ex switch
    {
        SocketException {SocketErrorCode: SocketError.HostNotFound or SocketError.NoData} => "dns-missing",
        SocketException {SocketErrorCode: SocketError.ConnectionRefused} => "dns-refused",
        SocketException {SocketErrorCode: SocketError.TimedOut} or TimeoutException or OperationCanceledException => "dns-timeout",
        _ => "dns"
    };

    private sealed class Events : EventListener
    {
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name is "System.Net.NameResolution" or "System.Net.Sockets" or "System.Net.Security" or "System.Net.Http")
                EnableEvents(source, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs args)
        {
            if (Active.Value is not { } trace) return;
            switch (args.EventName)
            {
                case "ResolutionStart": trace.Mark("dns"); break;
                case "ConnectStart": trace.Mark("tcp"); break;
                case "HandshakeStart": trace.Mark("tls"); break;
                case "RequestHeadersStart":
                case "ResponseHeadersStart": trace.Mark("http"); break;
            }
        }
    }
}
