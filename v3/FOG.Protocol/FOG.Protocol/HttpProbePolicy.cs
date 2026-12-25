#nullable enable
using System;
using System.Net;
using System.Net.Http;

namespace FOG.Protocol;

public static class HttpProbePolicy
{
    public static string Failure(HttpStatusCode code) => (int)code switch
    {
        >=300 and <400 => "redirect",
        401 or 407 or 511 => "auth",
        403 => "forbidden",
        405 => "method",
        429 => "rate-limit",
        >=500 and <600 => "server",
        >=200 and <300 => "response",
        _ => "http"
    };

    public static int? Delay(HttpResponseMessage response, DateTimeOffset now)
        => Delay(response.StatusCode,response.Headers.RetryAfter,now);

    public static int? Delay(HttpStatusCode status,System.Net.Http.Headers.RetryConditionHeaderValue? retry,DateTimeOffset now)
    {
        if ((int)status is not (429 or 503)) return null;
        double? seconds = retry?.Delta?.TotalSeconds ?? (retry?.Date-now)?.TotalSeconds;
        return (int)Math.Clamp(Math.Ceiling(seconds ?? 60),1,86400);
    }

    public static bool Retryable(string? stage) => stage is "dns" or "dns-missing" or "dns-timeout" or
        "dns-refused" or "timeout" or "tcp" or "tls" or "gateway";
}
