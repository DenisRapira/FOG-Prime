using FOG.Agent;
using FOG.Protocol;
using System.IO;
using System.Text;
using System.Text.Json;

internal static partial class Home47
{
    private static async Task ReportTests()
    {
        var folder = Directory.CreateTempSubdirectory("FOG-47-report-");
        string path = Path.Combine(folder.FullName, "state.json");
        var clock = new Clock();
        var now = clock.GetUtcNow();
        const string secret = "private.example/watch?token=SECRET";

        async Task<JsonElement> Run(int expected, params string[] extra)
        {
            using var output = new StringWriter();
            int code = await HomeReport.RunAsync(["--home-report", .. extra], path, output, clock);
            using var document = JsonDocument.Parse(output.ToString());
            var json = document.RootElement;
            Check(code == expected && (code == 0 || (json.EnumerateObject().Count() == 1 &&
                json.GetProperty("error").GetString() == (code == 2 ? "invalid-arguments" : "state-unavailable"))),
                "report: one JSON response, exit " + expected);
            return json.Clone();
        }

        try
        {
            await Run(2, secret);
            await Run(2, "youtube-stall", path);
            await Run(3);
            Check(!folder.EnumerateFileSystemInfos().Any(), "report: no state or configuration created");

            var snapshot = new AgentSnapshot("private-state", true, false, "profile-SECRET", now.AddSeconds(-1),
                [new("www.youtube.com", true, 23, secret), new(secret, true, 9919, "192.0.2.11"),
                 new("gateway", false, 342, "Discord fragment SECRET")], ActiveTunnel: "private-SSID")
            {
                EngineChanged = false,
                Connectivity = new("partial", "gateway", now.AddSeconds(-37).ToOffset(TimeSpan.FromHours(3)),
                    [new("youtube", "ok", "ok", 1, 0, "probe") { Family = "ipv6" },
                     new(secret, "ok", "ok", 1, 0, "probe"),
                     new("gateway", "persistent", "tcp", 2, 3, secret) { Family = "ipv4" }], "private-id"),
                LastRecoveryAt = now.AddSeconds(-92),
                LastRecovery = TargetedRecovery.Report("rollback-unconfirmed", secret,
                    before: [new(secret, false, 8832, now)], pid: 987654)
            };
            string input = JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web);
            await File.WriteAllTextAsync(path, input);
            var marked = await Run(0, "youtube-stall");
            var expected = JsonSerializer.SerializeToElement(new
            {
                exportedAt = now.UtcDateTime, manual = "youtube-stall", snapshotAt = now.AddSeconds(-1).UtcDateTime,
                measuredAt = now.AddSeconds(-37).UtcDateTime, ageSeconds = 37, fresh = true, engineChanged = false,
                result = "partial", reason = "gateway", context = "unknown",
                components = new[]
                {
                    new { platform = "discord", service = "gateway", stage = "tcp", result = "persistent", durationMs = 342, family = "ipv4", source = (string?)null, series = 3, attempts = 2 },
                    new { platform = "youtube", service = "youtube", stage = "ok", result = "ok", durationMs = 23, family = "ipv6", source = (string?)"probe", series = 0, attempts = 1 }
                },
                lastRecovery = new { at = now.AddSeconds(-92).UtcDateTime, ageSeconds = 92, result = "rollback-unconfirmed" }
            });
            Check(JsonElement.DeepEquals(marked, expected), "report: only allowed facts, manual stall independent of YouTube success");
            clock.Seconds += 113;
            Check((await Run(0)).GetProperty("fresh").GetBoolean(), "report: measurement still fresh at 150 seconds");
            clock.Seconds++;
            var plain = await Run(0);
            Check(plain.GetProperty("manual").ValueKind == JsonValueKind.Null &&
                plain.GetProperty("ageSeconds").GetInt32() == 151 && !plain.GetProperty("fresh").GetBoolean() &&
                await File.ReadAllTextAsync(path) == input && folder.EnumerateFileSystemInfos().Count() == 1,
                "report: stale measurement, marker not persisted, state untouched");

            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
            {
                updatedAt = now, engineChanged = true,
                connectivity = new { measuredAt = now, status = secret, reason = secret, components = new object?[]
                {
                    null, new { service = "api", status = "failed", stage = secret, family = "2001:db8::1" },
                    new { service = "cdn", status = "ok", stage = "ok" },
                    new { service = "client", status = secret, stage = 42, family = secret },
                    new { service = "youtube", status = "ok", stage = "ok", family = "ipv4" },
                    new { service = "youtube." + secret, status = "ok" }
                }},
                probes = new object[] { new { name = "discord.com", latencyMs = -1 },
                    new { name = "cdn.discordapp.com", latencyMs = 123456789 },
                    new { name = "www.youtube.com", latencyMs = "333" } },
                lastRecovery = new { status = secret, enginePid = 887766, evidence = secret }
            }));
            var hostile = await Run(0);
            var rows = hostile.GetProperty("components");
            Check(hostile.GetProperty("engineChanged").GetBoolean() && hostile.GetProperty("result").GetString() == "unknown" &&
                hostile.GetProperty("reason").GetString() == "unknown" && rows.GetArrayLength() == 4 &&
                rows[0].GetProperty("stage").GetString() == "unknown" && rows[0].GetProperty("family").ValueKind == JsonValueKind.Null &&
                rows[2].GetProperty("result").GetString() == "unknown" &&
                rows.EnumerateArray().All(r => r.GetProperty("durationMs").ValueKind == JsonValueKind.Null) &&
                hostile.GetProperty("lastRecovery").GetProperty("result").GetString() == "unknown" &&
                !hostile.GetRawText().Contains("SECRET") && !hostile.GetRawText().Contains("887766"),
                "report: reject arbitrary codes, IP, PID, invalid and missing latencies");

            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { updatedAt = now, engineRunning = true,
                probes = new[] { new { name = "gateway", ok = true, latencyMs = 55 } } }));
            var incomplete = await Run(0);
            Check(incomplete.GetProperty("ageSeconds").ValueKind == JsonValueKind.Null &&
                incomplete.GetProperty("engineChanged").ValueKind == JsonValueKind.Null &&
                incomplete.GetProperty("components").GetArrayLength() == 0 &&
                incomplete.GetProperty("result").GetString() == "unknown" && !incomplete.GetProperty("fresh").GetBoolean(),
                "report: snapshot time, raw probes and running flag cannot replace missing measurements");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { updatedAt = now, engineChanged = "false",
                connectivity = new { measuredAt = now.AddDays(1), status = "healthy", reason = "ok" } }));
            var future = await Run(0);
            Check(future.GetProperty("engineChanged").ValueKind == JsonValueKind.Null &&
                future.GetProperty("measuredAt").ValueKind == JsonValueKind.Null &&
                future.GetProperty("result").GetString() == "unknown", "report: no future success or coerced booleans");

            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { updatedAt = now, engineChanged = (bool?)null,
                connectivity = new { measuredAt = now, status = "healthy", reason = "ok",
                    components = new[] { new { service = secret, status = "ok" } } } }));
            var empty = await Run(0);
            Check(empty.GetProperty("engineChanged").ValueKind == JsonValueKind.Null &&
                empty.GetProperty("result").GetString() == "unknown" && !empty.GetProperty("fresh").GetBoolean() &&
                empty.GetProperty("components").GetArrayLength() == 0, "report: no healthy claim for an empty allowed batch");

            var invalidUtf8 = Encoding.UTF8.GetBytes(input);
            invalidUtf8[Array.IndexOf(invalidUtf8, (byte)'S')] = 0xff;
            await File.WriteAllBytesAsync(path, invalidUtf8);
            await Run(3);
            await File.WriteAllTextAsync(path, input.PadRight(65536));
            await Run(0);
            foreach (string broken in new[]
            {
                "", "{", "[]", "{}", """{"updatedAt":"SECRET"}""",
                """{"updatedAt":"2020-01-01T00:00:00Z","engineChanged":true,"engineChanged":false}""",
                JsonSerializer.Serialize(new { updatedAt = now, connectivity = new { measuredAt = now,
                    components = Enumerable.Repeat(new { service = "gateway" }, 2) } }),
                JsonSerializer.Serialize(new { updatedAt = now, connectivity = new { measuredAt = now, components = new int[17] } }),
                JsonSerializer.Serialize(new { updatedAt = now, probes = new int[17] }),
                """{"updatedAt":"2020-01-01T00:00:00Z","extra":""" + new string('[', 13) + new string(']', 13) + "}",
                input.PadRight(65537)
            })
            {
                await File.WriteAllTextAsync(path, broken);
                await Run(3);
            }
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }
}
