using System.Text;

namespace HttpServer.Core.Http;

/// <summary>Розібраний HTTP-запит: стартовий рядок, заголовки, тіло, параметри рядка запиту та форми.</summary>
public sealed class HttpRequest
{
    public string Method { get; init; } = "GET";
    /// <summary>Ціль запиту як у стартовому рядку, напр. "/admin/log?status=404".</summary>
    public string Target { get; init; } = "/";
    public string Path { get; init; } = "/";
    public string QueryString { get; init; } = "";
    public string Version { get; init; } = "HTTP/1.1";
    public IReadOnlyDictionary<string, string> Headers { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public byte[] Body { get; init; } = [];
    public string RemoteAddress { get; init; } = "";

    public IReadOnlyDictionary<string, string> Query { get; init; } = new Dictionary<string, string>();

    /// <summary>Поля форми (application/x-www-form-urlencoded) з тіла POST-запиту.</summary>
    public IReadOnlyDictionary<string, string> Form { get; init; } = new Dictionary<string, string>();

    /// <summary>Дані, які фільтри конвеєра передають далі (напр. сесія користувача адмін-панелі).</summary>
    public Dictionary<string, object> Items { get; } = new();

    /// <summary>Значення cookie з заголовка Cookie.</summary>
    public string? Cookie(string name)
    {
        if (!Headers.TryGetValue("Cookie", out var header)) return null;
        foreach (var part in header.Split(';'))
        {
            int eq = part.IndexOf('=');
            if (eq > 0 && part[..eq].Trim() == name) return part[(eq + 1)..].Trim();
        }
        return null;
    }

    /// <summary>Чи хоче клієнт залишити з'єднання відкритим (HTTP/1.1 – так, якщо не Connection: close).</summary>
    public bool WantsKeepAlive
    {
        get
        {
            var c = Headers.TryGetValue("Connection", out var v) ? v.ToLowerInvariant() : "";
            return Version == "HTTP/1.1" ? !c.Contains("close") : c.Contains("keep-alive");
        }
    }

    public string Host => Headers.TryGetValue("Host", out var h) ? h : "";
    public string? UserAgent => Headers.TryGetValue("User-Agent", out var u) ? u : null;
    public string BodyText => Encoding.UTF8.GetString(Body);

    /// <summary>Параметр із форми або рядка запиту (форма має пріоритет).</summary>
    public string? Param(string name) =>
        Form.TryGetValue(name, out var v) ? v : Query.TryGetValue(name, out v) ? v : null;

    public override string ToString() => $"{Method} {Target} {Version}";
}

/// <summary>Помилка формату запиту – сервер відповідає 400 Bad Request.</summary>
public sealed class HttpParseException(string message, int statusCode = 400) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
