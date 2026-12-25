#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace FOG.WebView2;

internal sealed class ConnectionRecovery(IRecoveryPlatform platform)
{
    internal static bool Stable(RecoverySnapshot expected, RecoverySnapshot actual) =>
        expected.Safe && actual.Safe && expected.AdapterId == actual.AdapterId &&
        expected.Attachment == actual.Attachment && expected.Dns.Matches(actual.Dns);

    internal async Task<string> RunAsync(AdapterView adapter, bool clear, Func<string,bool> confirm, CancellationToken token)
    {
        const string changed = "Сеть изменилась. Повторите попытку.";
        var initial = await platform.CaptureAsync(adapter, token);
        if (!initial.Safe) return "Недоступно: " + initial.Reason;
        token.ThrowIfCancellationRequested();
        if (!clear)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            var answers = await Task.WhenAll(platform.ResolveAsync(false,timeout.Token), platform.ResolveAsync(true,timeout.Token));
            if (!Stable(initial,await platform.CaptureAsync(adapter, token))) return changed;
            static string Label(DnsObservation result) => result.Answer switch {
                DnsAnswer.Ok => "адрес найден", DnsAnswer.NameError => "нет адреса", _ => "нет ответа"
            };
            return $"Discord: {Label(answers[0])}   ·   YouTube: {Label(answers[1])}";
        }

        long start = Environment.TickCount64;
        if (!confirm("Очистить кэш DNS Windows один раз?\n\nЭто затронет все приложения на компьютере. Адреса будут запрошены заново. DNS-серверы и маршруты не изменятся."))
            return "Очистка отменена.";
        token.ThrowIfCancellationRequested();
        var current = await platform.CaptureAsync(adapter,token);
        if (Environment.TickCount64-start > 30000 || !Stable(initial,current)) return changed;
        token.ThrowIfCancellationRequested();
        try
        {
            await platform.ClearCacheAsync(current,token);
            return "Кэш DNS Windows очищен.";
        }
        catch (InvalidOperationException) { return changed; }
        catch (Exception) { return "Результат очистки неизвестен. Повтора не было."; }
    }
}
