using System.Text;

namespace HttpServer.Core.Http;

/// <summary>
/// Читання HTTP/1.x-запиту з потоку з'єднання: стартовий рядок, заголовки до порожнього рядка,
/// тіло – за заголовком Content-Length. Обмеження розмірів захищають сервер від надто великих запитів.
/// </summary>
public static class HttpRequestParser
{
    public const int MaxHeaderBytes = 32 * 1024;
    public const int MaxBodyBytes = 10 * 1024 * 1024;
    private static readonly byte[] HeaderEnd = "\r\n\r\n"u8.ToArray();
    private static readonly string[] KnownMethods = ["GET", "HEAD", "POST", "PUT", "DELETE", "OPTIONS", "PATCH"];

    /// <summary>Читання одного запиту з потоку (з'єднання без keep-alive). Null – клієнт закрив з'єднання без запиту.</summary>
    public static Task<HttpRequest?> ReadAsync(Stream stream, string remoteAddress, CancellationToken ct) =>
        new HttpConnectionReader(stream).ReadAsync(remoteAddress, ct);

    /// <summary>Перевірки заголовків, що впливають на тіло; повертає довжину тіла.</summary>
    internal static int BodyLength(IReadOnlyDictionary<string, string> headers)
    {
        if (headers.ContainsKey("Transfer-Encoding"))
            throw new HttpParseException("Transfer-Encoding у запитах не підтримується, вкажіть Content-Length", 501);
        int contentLength = 0;
        if (headers.TryGetValue("Content-Length", out var cl) && (!int.TryParse(cl, out contentLength) || contentLength < 0))
            throw new HttpParseException("Некоректний Content-Length");
        if (contentLength > MaxBodyBytes) throw new HttpParseException("Тіло запиту занадто велике", 413);
        return contentLength;
    }

    internal static (string, string, string, Dictionary<string, string>) ParseHeadText(string text) => ParseHead(text);
    internal static HttpRequest BuildRequest(string method, string target, string version, Dictionary<string, string> headers,
                                             byte[] body, string remote) => Build(method, target, version, headers, body, remote);
    internal static int Find(byte[] data, int length, byte[] pattern) => IndexOf(data, length, pattern);
    internal static ReadOnlySpan<byte> HeaderTerminator => HeaderEnd;

    /// <summary>Розбір запиту з тексту (для тестів і утиліт).</summary>
    public static HttpRequest Parse(string raw, string remoteAddress = "127.0.0.1")
    {
        int end = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (end < 0) throw new HttpParseException("Немає порожнього рядка після заголовків");
        var (method, target, version, headers) = ParseHead(raw[..end]);
        return Build(method, target, version, headers, Encoding.UTF8.GetBytes(raw[(end + 4)..]), remoteAddress);
    }

    private static (string, string, string, Dictionary<string, string>) ParseHead(string text)
    {
        var lines = text.Split("\r\n");
        var start = lines[0].Split(' ');
        if (start.Length != 3) throw new HttpParseException($"Некоректний стартовий рядок: '{lines[0]}'");
        var (method, target, version) = (start[0], start[1], start[2]);
        if (!KnownMethods.Contains(method)) throw new HttpParseException($"Метод {method} не підтримується", 501);
        if (version is not ("HTTP/1.1" or "HTTP/1.0")) throw new HttpParseException($"Версія {version} не підтримується", 505);
        if (!target.StartsWith('/')) throw new HttpParseException("Ціль запиту має починатися з '/'");

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) throw new HttpParseException($"Некоректний заголовок: '{line}'");
            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            headers[name] = headers.TryGetValue(name, out var prev) ? prev + ", " + value : value;
        }
        if (version == "HTTP/1.1" && !headers.ContainsKey("Host")) throw new HttpParseException("HTTP/1.1 вимагає заголовок Host");
        return (method, target, version, headers);
    }

    private static HttpRequest Build(string method, string target, string version, Dictionary<string, string> headers,
                                     byte[] body, string remote)
    {
        int q = target.IndexOf('?');
        var path = UrlEncoding.Decode(q < 0 ? target : target[..q]);
        var queryString = q < 0 ? "" : target[(q + 1)..];
        var form = new Dictionary<string, string>();
        if (headers.TryGetValue("Content-Type", out var ct) &&
            ct.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
            form = UrlEncoding.ParseQuery(Encoding.UTF8.GetString(body));
        return new HttpRequest
        {
            Method = method, Target = target, Path = path, QueryString = queryString, Version = version,
            Headers = headers, Body = body, RemoteAddress = remote,
            Query = UrlEncoding.ParseQuery(queryString), Form = form,
        };
    }

    private static int IndexOf(byte[] data, int length, byte[] pattern)
    {
        for (int i = 0; i <= length - pattern.Length; i++)
        {
            int j = 0;
            while (j < pattern.Length && data[i + j] == pattern[j]) j++;
            if (j == pattern.Length) return i;
        }
        return -1;
    }
}

/// <summary>Декодування %XX і '+' та розбір пар name=value&amp;...</summary>
public static class UrlEncoding
{
    public static string Decode(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));

    public static Dictionary<string, string> ParseQuery(string query)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            var key = Decode(eq < 0 ? part : part[..eq]);
            d[key] = eq < 0 ? "" : Decode(part[(eq + 1)..]);
        }
        return d;
    }
}
