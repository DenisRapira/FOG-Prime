#nullable enable
using System;
using FOG.Protocol;

namespace FOG.WebView2;

public sealed class ConnectionPresentation(TimeProvider? clock = null)
{
	private readonly TimeProvider _clock = clock ?? TimeProvider.System;

	private long? _unavailableSince;

	private bool _wasReady;
    private bool _commandFailed;

	public void Reset()
	{
		_unavailableSince = null;
		_wasReady = false;
        _commandFailed = false;
	}

    internal static string PrerequisiteMessage(string? name) => name switch
    {
        "Privileges" => "Для запуска нужны права администратора.",
        "WebView2" => "Не найден Microsoft Edge WebView2 Runtime.",
        "FOG Agent" => "Нет FOG.Agent.exe. Распакуйте всю папку.",
        "FOG Engine" => "Нет FOG.Engine.exe. Распакуйте всю папку.",
        "Runtime manifest" => "Нет манифеста. Распакуйте всю папку.",
        _ => "Запустите приложение из полной папки FOG Prime."
    };

    internal ConnectionView CommandFailed()
    {
        _commandFailed=true;
        return new("needsAttention","Нет ответа от FOG","Не удалось подтвердить запуск. Повторите попытку.",0);
    }

    internal static bool HasSnapshot(AgentResponse response) => response is {Ok:true,Snapshot:not null};

    internal static string TransportSummary(AgentSnapshot snapshot)
    {
        static string Known(string? code) => code switch
        {
            "home" or "tunnel" or "managed" or "proxy" or "unknown" or "ambiguous" or "nolink" or "noroute" or
            "healthy" or "partial" or "unreachable" or "offline" or "incomplete" or "no-service-response" or
            "no-link" or "no-route" or "ok" or "gateway" or "api" or "cdn" or "youtube" or "dns" or "client" or
            "voice" or "ready" or "recovering" or "stopped" or "degraded" or "driverRecovery" or "externalTunnel" => code,
            null => "none",
            _ => "other"
        };
        var health = snapshot.Connectivity;
        return $"state={Known(snapshot.State)}; engine={snapshot.EngineRunning}; direct={snapshot.TransportMode=="direct"}; " +
            $"tunnel={snapshot.ActiveTunnel!=null}; profile={(snapshot.ActiveProfile==null?"none":"selected")}; games={snapshot.GameFilterEnabled}; " +
            $"context={Known(health?.Context)}; health={Known(health?.Status)}; reason={Known(health?.Reason)}; compatibility={Known(snapshot.Compatibility?.Reason)}";
    }

    public ConnectionView Present(AgentSnapshot? snapshot)
	{
        bool active = snapshot is {EngineRunning:true} or {TransportMode:"direct"};
        if (!active && snapshot?.Compatibility is {Reason:"driverRecovery",RetryAt:{} retry} && retry>_clock.GetUtcNow())
            return new("needsAttention","Драйвер занят",$"Следующая попытка в {retry.ToLocalTime():HH:mm:ss}.",0);
        // An idle heartbeat isn't evidence that a previously rejected start succeeded.
        if (_commandFailed && !active && snapshot?.Connectivity==null) return CommandFailed();
        _commandFailed=false;
        if (snapshot?.Connectivity is {} health)
        {
            if (active) _unavailableSince=null;
            else _unavailableSince ??= _clock.GetTimestamp();
            if (snapshot.State=="stopped")
                return new("needsAttention","Режим не запущен",health.Fresh(_clock.GetUtcNow())
                    ? ServiceText.Summary(health) : "Нет свежих данных.",0);
            if (!active && health.Fresh(_clock.GetUtcNow()) &&
                health.Context is "managed" or "proxy" or "ambiguous" or "unknown")
                return new("needsAttention","Режим не запущен",ServiceText.Summary(health),0);
            if (!active && _unavailableSince is long start && _clock.GetElapsedTime(start)>=TimeSpan.FromMinutes(1)
                && (health.Status!="offline" || !health.Fresh(_clock.GetUtcNow())))
                return new("needsAttention","Режим не запущен","Проверьте сеть и повторите запуск.",0);
            if (!health.Fresh(_clock.GetUtcNow()))
                return new("recovering","Проверяем сеть","Нет свежих данных.",0);
            if (health.Status=="partial" && active)
            {
                _wasReady=true;
                return new("partial","Частичный доступ",ServiceText.Summary(health),0);
            }
            if (health.Status=="offline")
                return new("needsAttention","Нет подключения",ServiceText.Summary(health),0);
            if (health.Status!="healthy" || !snapshot.ConnectionHealthy || !active)
                return new(health.Context is "managed" or "ambiguous" or "unknown" or "proxy" ?
                    "needsAttention" : "recovering", "Проверяем сеть",ServiceText.Summary(health),0);
            _wasReady=true;
            return health.Context=="tunnel"
                ? new("vpnReady","Через VPN","Ответы получены через VPN.",100)
                : new("ready","Активен","Сервисы отвечают.",100);
        }
        if (snapshot is not null && snapshot.State == "ready" && snapshot.ConnectionHealthy && (snapshot.EngineRunning || !string.IsNullOrWhiteSpace(snapshot.ActiveTunnel)))
		{
			_unavailableSince = null;
			_wasReady = true;
			bool flag = !string.IsNullOrWhiteSpace(snapshot.ActiveTunnel);
			return new ConnectionView(flag ? "vpnReady" : "ready", flag ? "Подключено через VPN" : "Подключено", "Discord и YouTube доступны.", 100);
		}
		long valueOrDefault = _unavailableSince.GetValueOrDefault();
		if (!_unavailableSince.HasValue)
		{
			valueOrDefault = _clock.GetTimestamp();
			_unavailableSince = valueOrDefault;
		}
		if (_clock.GetElapsedTime(_unavailableSince.Value) >= TimeSpan.FromMinutes(1L))
		{
			return new ConnectionView("needsAttention", "Не удалось подключиться", "Соединение пока недоступно.", 0);
		}
		if (!_wasReady && !(snapshot?.State == "recovering"))
		{
			return new ConnectionView("starting", "Подключаемся", "Это займёт немного времени.", 0);
		}
		return new ConnectionView("recovering", "Восстанавливаем соединение", "Повторяем подключение.", 0);
	}
}
