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
    /// <summary>Показувати перелік файлів каталогу, якщо в ньому немає документа за замовчуванням.</summary>
    public bool AllowDirectoryListing { get; set; }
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

/// <summary>Роль користувача адмін-панелі: адміністратор може все, спостерігач – лише переглядати.</summary>
public enum UserRole { Admin, Viewer }

/// <summary>Користувач адмін-панелі. Пароль зберігається лише як хеш PBKDF2 із сіллю.</summary>
public sealed class AdminUser
{
    public int Id { get; set; }
    public string Login { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public UserRole Role { get; set; } = UserRole.Admin;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }

    public override string ToString() => $"#{Id} {Login} ({Role})";
}

/// <summary>Дія правила доступу.</summary>
public enum AccessAction { Allow, Deny }

/// <summary>
/// Правило доступу за IP-адресою клієнта: окрема адреса (10.0.0.5) або підмережа CIDR (192.168.0.0/24).
/// Правила перевіряються за зростанням Priority; перше, що підійшло, вирішує; якщо не підійшло жодне – доступ дозволено.
/// </summary>
public sealed class AccessRule
{
    public int Id { get; set; }
    public string Pattern { get; set; } = "";
    public AccessAction Action { get; set; } = AccessAction.Deny;
    public int Priority { get; set; } = 100;
    public string? Comment { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public override string ToString() => $"#{Id} {Action} {Pattern} (пріоритет {Priority})";
}

/// <summary>Параметр конфігурації сервера (ключ – значення).</summary>
public sealed record ServerSetting(string Key, string Value);
