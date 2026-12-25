#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Unicode;
using System.Threading.Tasks;
using FOG.Protocol;

namespace FOG.Agent;

internal static class HomeReport
{
    private const int MaxBytes = 64 * 1024;
    private static readonly (string Platform, string Service, string? Probe)[] Services =
    [
        ("discord", "gateway", "gateway"),
        ("discord", "api", "discord.com"),
        ("discord", "cdn", "cdn.discordapp.com"),
        ("discord", "client", null),
        ("discord", "voice", null),
        ("youtube", "youtube", "www.youtube.com"),
        ("network", "dns", "dns")
    ];

    internal static async Task<int> RunAsync(string[] args, string statePath, TextWriter output, TimeProvider? clock = null)
    {
        if (args is not (["--home-report"] or ["--home-report", "youtube-stall"]))
        {
            await output.WriteLineAsync("""{"error":"invalid-arguments"}""");
            return 2;
        }

        string json;
        try
        {
            byte[] data = await ReadStateAsync(statePath);
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions
            {
                MaxDepth = 12, AllowDuplicateProperties = false
            });
            json = Export(document.RootElement, (clock ?? TimeProvider.System).GetUtcNow(), args.Length == 2);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or JsonException or InvalidOperationException)
        {
            await output.WriteLineAsync("""{"error":"state-unavailable"}""");
            return 3;
        }
        await output.WriteLineAsync(json);
        return 0;
    }

    private static async Task<byte[]> ReadStateAsync(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path[1] != ':' ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            throw new InvalidDataException();

        using var directories = FileReadLease.LockDirectories(Path.GetDirectoryName(path)!);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
        // AgentStateStore replaces state.json atomically. Keep the old handle readable without blocking the rename.
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            bufferSize: 1, FileOptions.Asynchronous);
        long length = file.Length;
        if (length is <= 0 or > MaxBytes) throw new InvalidDataException();
        var data = new byte[(int)length];
        await file.ReadExactlyAsync(data);
        if (!Utf8.IsValid(data)) throw new InvalidDataException();
        return data;
    }

    private static JsonElement Field(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;

    // Return the catalog literal, never a string taken from the snapshot.
    private static string? Code(JsonElement value, params ReadOnlySpan<string> allowed)
    {
        if (value.ValueKind == JsonValueKind.String)
            foreach (string code in allowed)
                if (value.ValueEquals(code)) return code;
        return null;
    }

    private static JsonElement Rows(JsonElement obj, string name)
    {
        var rows = Field(obj, name);
        if (rows.ValueKind != JsonValueKind.Array) return default;
        if (rows.GetArrayLength() > 16) throw new InvalidDataException();
        return rows;
    }

    private static JsonElement Find(JsonElement rows, string key, string code)
    {
        if (rows.ValueKind != JsonValueKind.Array) return default;
        JsonElement match = default;
        foreach (var row in rows.EnumerateArray())
        {
            if (Code(Field(row, key), code) == null) continue;
            if (match.ValueKind != JsonValueKind.Undefined) throw new InvalidDataException();
            match = row;
        }
        return match;
    }

    private static DateTimeOffset? ReadTime(JsonElement value, DateTimeOffset now) =>
        value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var time) &&
        time >= DateTimeOffset.UnixEpoch && time <= now ? time : null;

    private static string? Utc(DateTimeOffset? time) =>
        time?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string? ServiceResult(JsonElement value) =>
        Code(value, "ok", "retry-ok", "failed", "persistent", "unknown");

    private static int? Number(JsonElement value, int max) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) && n >= 0 && n <= max ? n : null;

    private static bool? Changed(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false, _ => null
    };

    private static bool TryDuration(JsonElement value, out int? ms)
    {
        ms = Number(value, 60000);
        return ms != null || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
    }

    private static object? Boost(JsonElement sample)
    {
        var boost=Field(sample,"boost");
        if (boost.ValueKind!=JsonValueKind.Object ||
            Code(Field(boost,"state"),"insufficient","pressure","watch","idle","busy","normal") is not {} state ||
            Number(Field(boost,"downKbps"),int.MaxValue) is not int downKbps ||
            Number(Field(boost,"upKbps"),int.MaxValue) is not int upKbps) return null;
        return new { state,downKbps,upKbps,linkMbps=Number(Field(boost,"linkMbps"),1000000),
            sharedDelayMs=Number(Field(boost,"sharedDelayMs"),120000) };
    }

    private static object? Stability(JsonElement row)
    {
        var sample = Field(row,"stability");
        if (sample.ValueKind != JsonValueKind.Object || Number(Field(sample,"windowMs"),330000) is not > 0) return null;
        int? Count(string key, int max = int.MaxValue) => Number(Field(sample,key),max);
        return new {
            windowMs=Count("windowMs"), rxDiscarded=Count("rxDiscarded"), txDiscarded=Count("txDiscarded"),
            rxErrors=Count("rxErrors"), txErrors=Count("txErrors"),
            hostTcp4Resent=Count("hostTcp4Resent"), hostTcp6Resent=Count("hostTcp6Resent"),
            gatewayVariationMs=Count("gatewayVariationMs",120000), youtubeVariationMs=Count("youtubeVariationMs",120000),
            guarded=Changed(Field(sample,"guarded")), boost=Boost(sample)
        };
    }

    private static List<object>? History(JsonElement rows, DateTimeOffset now, DateTimeOffset measured,
        DateTimeOffset? networkChange)
    {
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() is 0 or > 40) return null;
        var points = new List<object>(rows.GetArrayLength());
        DateTimeOffset? previous = null;
        foreach (var row in rows.EnumerateArray())
        {
            var stamp = Field(row, "at");
            var changed = Field(row, "engineChanged");
            if (ReadTime(stamp, measured) is not { } at || at.Offset != TimeSpan.Zero ||
                !stamp.TryGetDateTime(out var date) || date.Kind == DateTimeKind.Unspecified || at <= previous ||
                ServiceResult(Field(row, "gateway")) is not { } gateway ||
                ServiceResult(Field(row, "youtube")) is not { } youtube ||
                !TryDuration(Field(row, "gatewayMs"), out var gatewayMs) ||
                !TryDuration(Field(row, "youtubeMs"), out var youtubeMs) ||
                changed.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null or JsonValueKind.Undefined))
                return null;
            previous = at;
            if (now - at > TimeSpan.FromMinutes(20) || at <= networkChange) continue;
            points.Add(new { at = at.UtcDateTime, gateway, youtube, gatewayMs, youtubeMs,
                engineChanged = Changed(changed), stability = Stability(row) });
        }
        // A detached history can belong to the previous home network. The writer resets it on topology changes.
        return previous == measured && points.Count != 0 ? points : null;
    }

    private static string Export(JsonElement root, DateTimeOffset now, bool stall)
    {
        var summary = Field(root, "connectivity");
        var snapshot = ReadTime(Field(root, "updatedAt"), now);
        var measured = ReadTime(Field(summary, "measuredAt"), now);
        if (snapshot == null && measured == null) throw new InvalidDataException();
        if (measured == null) summary = default;
        var services = Rows(summary, "components");
        var probes = Rows(root, "probes");
        var components = new List<object>(Services.Length);
        foreach (var (platform, service, probe) in Services)
        {
            var row = Find(services, "service", service);
            if (row.ValueKind == JsonValueKind.Undefined) continue;
            var result = ServiceResult(Field(row, "status")) ?? "unknown";
            var stage = Code(Field(row, "stage"), "dns", "dns-missing", "dns-timeout", "dns-refused", "tcp",
                "tls", "tls-rejected", "certificate", "http", "response", "gateway", "timeout", "redirect",
                "forbidden", "method", "rate-limit", "server", "auth", "retry-later", "offline", "ok") ?? "unknown";
            int? durationMs = null;
            if (probe != null && result != "unknown" && stage != "retry-later")
            {
                var latency = Field(Find(probes, "name", probe), "latencyMs");
                durationMs = Number(latency, 60000);
            }
            components.Add(new { platform, service, stage, result, durationMs,
                source = Code(Field(row, "source"), "probe", "client"),
                series = Number(Field(row, "series"), 61), attempts = Number(Field(row, "attempts"), 2),
                family = Code(Field(row, "family"), "ipv4", "ipv6") });
        }

        if (components.Count == 0) summary = default;
        var context = Code(Field(summary, "context"), "home", "tunnel", "managed", "proxy", "ambiguous",
            "unknown", "nolink", "noroute") ?? "unknown";
        bool fresh = components.Count != 0 && measured is { } t && now - t <= TimeSpan.FromSeconds(150);
        var recovery = Field(root, "lastRecovery");
        var recoveryAt = ReadTime(Field(root, "lastRecoveryAt"), now);
        var recoveryResult = Code(Field(recovery, "status"), "busy", "skipped", "failed", "inconclusive", "reachable",
            "unsupported", "rolled-back", "client-ready", "network-changed", "cancelled", "revoked",
            "rollback-unconfirmed") ?? "unknown";
        long? Age(DateTimeOffset? time) => time is { } instant ? (long)(now - instant).TotalSeconds : null;
        var report = new Dictionary<string, object?>
        {
            ["exportedAt"] = Utc(now),
            ["manual"] = stall ? "youtube-stall" : null,
            ["snapshotAt"] = Utc(snapshot),
            ["measuredAt"] = Utc(measured),
            ["ageSeconds"] = Age(measured),
            ["fresh"] = fresh,
            ["context"] = context,
            ["engineChanged"] = Changed(Field(root, "engineChanged")),
            ["result"] = Code(Field(summary, "status"), "healthy", "partial", "offline", "unreachable") ?? "unknown",
            ["reason"] = Code(Field(summary, "reason"), "ok", "no-link", "no-route", "no-service-response", "incomplete",
                "gateway", "api", "cdn", "youtube", "dns", "client", "voice") ?? "unknown",
            ["components"] = components,
            ["lastRecovery"] = recovery.ValueKind != JsonValueKind.Object ? null : new
            {
                at = Utc(recoveryAt), ageSeconds = Age(recoveryAt), result = recoveryResult
            }
        };
        if (context == "home" && fresh && measured is { } current && snapshot >= current &&
            (recoveryResult != "network-changed" || recoveryAt != null) &&
            History(Field(root, "history"), now, current, recoveryResult == "network-changed" ? recoveryAt : null) is { } history)
            report["history"] = history;
        return JsonSerializer.Serialize(report);
    }
}
