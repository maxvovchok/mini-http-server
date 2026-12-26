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
    /// <summary>Адреса прослуховування: 127.0.0.1 – лише локально, 0.0.0.0 – усі інтерфейси.</summary>
    public string BindAddress { get; set; } = "127.0.0.1";
    public int MaxConnections { get; set; } = 100;
    public ProcessingMode Mode { get; set; } = ProcessingMode.AsyncEvent;
    public int RequestTimeoutMs { get; set; } = 10_000;
    public bool LogRequests { get; set; } = true;
    public string ServerName { get; set; } = "MiniHttpServer/1.0";
    /// <summary>Ім'я вузла в P2P-мережі серверів.</summary>
    public string NodeName { get; set; } = "node-" + Environment.MachineName.ToLowerInvariant();
    /// <summary>TCP-порт для взаємодії з іншими вузлами; 0 – P2P вимкнено.</summary>
    public int PeerPort { get; set; }
    /// <summary>Початкові вузли «адреса:порт» через кому (далі вузли знаходять одне одного самі).</summary>
    public string PeerSeeds { get; set; } = "";
    /// <summary>Скільки чекати наступного запиту в постійному з'єднанні (HTTP keep-alive); 0 – вимкнено.</summary>
    public int KeepAliveTimeoutMs { get; set; } = 5_000;
    /// <summary>Найбільша кількість запитів в одному з'єднанні.</summary>
    public int KeepAliveMaxRequests { get; set; } = 100;
    /// <summary>Обмеження частоти: запитів за хвилину з однієї IP-адреси; 0 – без обмеження.</summary>
    public int RateLimitPerMinute { get; set; } = 600;
    /// <summary>Скільки запитів поспіль дозволено понад середню частоту (місткість «відра»).</summary>
    public int RateLimitBurst { get; set; } = 100;
    /// <summary>Скільки днів зберігати журнал запитів; 0 – без обмеження.</summary>
    public int LogRetentionDays { get; set; } = 30;
    /// <summary>Тривалість сесії адмін-панелі без активності, хв.</summary>
    public int SessionTimeoutMinutes { get; set; } = 30;

    public static ServerSettings FromPairs(IReadOnlyDictionary<string, string> p)
    {
        var s = new ServerSettings();
        if (p.TryGetValue("port", out var v) && int.TryParse(v, out var port)) s.Port = port;
        if (p.TryGetValue("bind_address", out v) && v.Length > 0) s.BindAddress = v;
        if (p.TryGetValue("max_connections", out v) && int.TryParse(v, out var max)) s.MaxConnections = max;
        if (p.TryGetValue("mode", out v) && Enum.TryParse<ProcessingMode>(v, out var mode)) s.Mode = mode;
        if (p.TryGetValue("request_timeout_ms", out v) && int.TryParse(v, out var t)) s.RequestTimeoutMs = t;
        if (p.TryGetValue("log_requests", out v) && bool.TryParse(v, out var log)) s.LogRequests = log;
        if (p.TryGetValue("server_name", out v) && v.Length > 0) s.ServerName = v;
        if (p.TryGetValue("node_name", out v) && v.Length > 0) s.NodeName = v;
        if (p.TryGetValue("peer_port", out v) && int.TryParse(v, out var pp)) s.PeerPort = pp;
        if (p.TryGetValue("peer_seeds", out v)) s.PeerSeeds = v;
        if (p.TryGetValue("keep_alive_timeout_ms", out v) && int.TryParse(v, out var ka)) s.KeepAliveTimeoutMs = ka;
        if (p.TryGetValue("keep_alive_max_requests", out v) && int.TryParse(v, out var km)) s.KeepAliveMaxRequests = km;
        if (p.TryGetValue("rate_limit_per_minute", out v) && int.TryParse(v, out var rl)) s.RateLimitPerMinute = rl;
        if (p.TryGetValue("rate_limit_burst", out v) && int.TryParse(v, out var rb)) s.RateLimitBurst = rb;
        if (p.TryGetValue("log_retention_days", out v) && int.TryParse(v, out var lr)) s.LogRetentionDays = lr;
        if (p.TryGetValue("session_timeout_minutes", out v) && int.TryParse(v, out var st)) s.SessionTimeoutMinutes = st;
        return s;
    }

    public IEnumerable<ServerSetting> ToPairs() =>
    [
        new("port", Port.ToString()),
        new("bind_address", BindAddress),
        new("max_connections", MaxConnections.ToString()),
        new("mode", Mode.ToString()),
        new("request_timeout_ms", RequestTimeoutMs.ToString()),
        new("log_requests", LogRequests.ToString()),
        new("server_name", ServerName),
        new("node_name", NodeName),
        new("peer_port", PeerPort.ToString()),
        new("peer_seeds", PeerSeeds),
        new("keep_alive_timeout_ms", KeepAliveTimeoutMs.ToString()),
        new("keep_alive_max_requests", KeepAliveMaxRequests.ToString()),
        new("rate_limit_per_minute", RateLimitPerMinute.ToString()),
        new("rate_limit_burst", RateLimitBurst.ToString()),
        new("log_retention_days", LogRetentionDays.ToString()),
        new("session_timeout_minutes", SessionTimeoutMinutes.ToString()),
    ];
}
