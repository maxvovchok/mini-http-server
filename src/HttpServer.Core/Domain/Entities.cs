namespace HttpServer.Core.Domain;

/// <summary>
/// Сайт (віртуальний хост): за значенням заголовка Host сервер обирає кореневий каталог,
/// з якого віддаються статичні файли та chtml-сторінки.
/// </summary>
public sealed class Site
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Ім'я хоста без порту, напр. "localhost" або "docs.local"; "*" – сайт за замовчуванням.</summary>
    public string HostName { get; set; } = "*";
    public string RootPath { get; set; } = "wwwroot";
    public string DefaultDocument { get; set; } = "index.chtml";
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public override string ToString() => $"#{Id} {Name} ({HostName} -> {RootPath})";
}

/// <summary>Правило перенаправлення: запит на FromPath отримує відповідь 301/302 з Location = ToUrl.</summary>
public sealed class RedirectRule
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public string FromPath { get; set; } = "/";
    public string ToUrl { get; set; } = "/";
    public int StatusCode { get; set; } = 301;

    public override string ToString() => $"#{Id} [{SiteId}] {FromPath} -> {ToUrl} ({StatusCode})";
}

/// <summary>Запис журналу: один оброблений HTTP-запит (основа статистики сервера).</summary>
public sealed class RequestLogEntry
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public int? SiteId { get; set; }
    public string Method { get; set; } = "GET";
    public string Path { get; set; } = "/";
    public string? Query { get; set; }
    public int StatusCode { get; set; }
    public long BytesSent { get; set; }
    public double DurationMs { get; set; }
    public string ClientAddress { get; set; } = "";
    public string? UserAgent { get; set; }
    /// <summary>Який обробник сформував відповідь (static, chtml, redirect, admin, error...).</summary>
    public string Handler { get; set; } = "";

    public override string ToString() =>
        $"{Timestamp:yyyy-MM-dd HH:mm:ss} {Method} {Path} -> {StatusCode} {BytesSent} B {DurationMs:0.0} ms [{Handler}]";
}

/// <summary>Інший вузол мережі серверів (для однорангової взаємодії, ЛР9).</summary>
public sealed class PeerNode
{
    public int Id { get; set; }
    public string Address { get; set; } = "127.0.0.1";
    public int Port { get; set; }
    public string? NodeName { get; set; }
    public DateTime? LastSeen { get; set; }
    public bool IsActive { get; set; } = true;

    public override string ToString() => $"#{Id} {NodeName ?? "?"} {Address}:{Port}";
}

/// <summary>Параметр конфігурації сервера (ключ – значення).</summary>
public sealed record ServerSetting(string Key, string Value);
