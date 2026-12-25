#nullable enable
using System.Linq;
using FOG.Protocol;

namespace FOG.WebView2;

internal static class ServiceText
{
    internal static string Summary(ConnectivityReport report)
    {
        if (report.Context is not ("home" or "tunnel")) return report.Context switch
        {
            "nolink" => "Подключите Wi-Fi или кабель.",
            "noroute" => "Проверьте подключение к роутеру.",
            "managed" => "Действуют параметры организации.",
            "proxy" => "Обнаружен системный прокси.",
            "ambiguous" => "Активны несколько сетей.",
            _ => "Сеть пока не определена."
        };
        bool Fails(string name) => report.Components.Any(x=>x.Service==name && x.Status is "persistent" or "failed");
        if (Fails("gateway") && Fails("youtube"))
            return report.Status=="partial" ? "Часть узлов отвечает. Проверьте другой сайт." : "Ответов пока нет. Ждём сеть.";
        if (Fails("client") && !Fails("gateway")) return "Gateway отвечает. Проверьте вход в Discord.";
        if (Fails("gateway") && report.Components.Any(x=>x.Service=="client" && x.Status=="ok"))
            return "Клиент подключён. Проверьте новый вход.";
        if (report.Components.FirstOrDefault(x=>x.Service==report.Reason) is {} service)
        {
            if (service.Stage=="tls-rejected") return "TLS отклонён. Проверьте дату и время.";
            if (service.Stage is "rate-limit" or "server" or "retry-later") return "Пауза сервиса. Повторите позже.";
            if (service.Stage is "auth" or "redirect") return "Возможен вход в сеть. Проверьте в браузере.";
            if (service.Stage=="forbidden") return "Сервис отказал в доступе. Проверьте вход.";
            if (service.Stage.StartsWith("dns")) return "Нет ответа DNS. Проверьте это имя.";
        }
        return report.Reason switch
        {
            "gateway" => "Проверяем подключение Discord.",
            "api" => "API Discord не отвечает. Проверьте вход.",
            "cdn" => "Проверьте вложения в Discord.",
            "youtube" => "Проверьте YouTube в браузере.",
            "dns" => "Сервисы отвечают. Перепроверяем DNS.",
            "voice" => "Проверьте голос в Discord.",
            "no-service-response" => "Ответов пока нет. Ждём сеть.",
            _ => "Нет свежих данных."
        };
    }

    internal static string Label(ServiceHealth? service) => service?.Status switch
    {
        "ok" => "Отвечает",
        "retry-ok" => "После повтора",
        "unknown" or null => "Нет данных",
        _ => service.Stage switch
        {
            "tls-rejected" => "TLS отклонён",
            "auth" or "redirect" => "Проверьте вход",
            "forbidden" => "Доступ отклонён",
            "server" => "Ошибка сервера",
            "method" => "Метод отклонён",
            "rate-limit" or "retry-later" => "Пауза сервиса",
            "dns-missing" => "Нет записи DNS",
            "dns-refused" => "Отказ DNS",
            "dns" or "dns-timeout" => "Нет ответа DNS",
            "tls" => "Таймаут TLS",
            "tcp" => "Нет связи TCP",
            "response" => "Другой ответ",
            _ => service.Status=="persistent" ? "Нет ответа" : "Не ответил"
        }
    };

    internal static string Client(ConnectivityReport report) =>
        report.Components.FirstOrDefault(p=>p.Service=="client")?.Status switch
        {
            "ok" => "Получен READY клиента.",
            "failed" or "persistent" => "Клиент сообщил об ошибке.",
            _ => "Клиент не подтверждён."
        };
}
