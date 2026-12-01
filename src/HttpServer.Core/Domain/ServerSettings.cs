namespace HttpServer.Core.Domain;

/// <summary>Режим обробки з'єднань: окремий потік на з'єднання або асинхронна (подієва) обробка.</summary>
public enum ProcessingMode { ThreadPerConnection, AsyncEvent }

/// <summary>
/// Типізовані налаштування сервера. У БД зберігаються як пари ключ – значення (таблиця settings),
/// перетворення виконують методи FromPairs / ToPairs.
/// </summary>
public sealed class ServerSettings
{
    public int Port { get; set; } = 8080;
    public int MaxConnections { get; set; } = 100;
    public ProcessingMode Mode { get; set; } = ProcessingMode.AsyncEvent;
    public int RequestTimeoutMs { get; set; } = 10_000;
    public bool LogRequests { get; set; } = true;
    public string ServerName { get; set; } = "MiniHttpServer/1.0";

    public static ServerSettings FromPairs(IReadOnlyDictionary<string, string> p)
    {
        var s = new ServerSettings();
        if (p.TryGetValue("port", out var v) && int.TryParse(v, out var port)) s.Port = port;
        if (p.TryGetValue("max_connections", out v) && int.TryParse(v, out var max)) s.MaxConnections = max;
        if (p.TryGetValue("mode", out v) && Enum.TryParse<ProcessingMode>(v, out var mode)) s.Mode = mode;
        if (p.TryGetValue("request_timeout_ms", out v) && int.TryParse(v, out var t)) s.RequestTimeoutMs = t;
        if (p.TryGetValue("log_requests", out v) && bool.TryParse(v, out var log)) s.LogRequests = log;
        if (p.TryGetValue("server_name", out v) && v.Length > 0) s.ServerName = v;
        return s;
    }

    public IEnumerable<ServerSetting> ToPairs() =>
    [
        new("port", Port.ToString()),
        new("max_connections", MaxConnections.ToString()),
        new("mode", Mode.ToString()),
        new("request_timeout_ms", RequestTimeoutMs.ToString()),
        new("log_requests", LogRequests.ToString()),
        new("server_name", ServerName),
    ];
}
