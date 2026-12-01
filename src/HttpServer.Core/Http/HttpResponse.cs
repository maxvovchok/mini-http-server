using System.Globalization;
using System.Net;
using System.Text;

namespace HttpServer.Core.Http;

/// <summary>HTTP-відповідь: код стану, заголовки, тіло; запис у потік з'єднання.</summary>
public sealed class HttpResponse
{
    public int StatusCode { get; set; } = 200;
    public string ReasonPhrase { get; set; } = "OK";
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public byte[] Body { get; set; } = [];

    public async Task WriteToAsync(Stream stream, bool includeBody, CancellationToken ct = default)
    {
        Headers["Content-Length"] = Body.Length.ToString(CultureInfo.InvariantCulture);
        var head = new StringBuilder();
        head.Append("HTTP/1.1 ").Append(StatusCode).Append(' ').Append(ReasonPhrase).Append("\r\n");
        foreach (var (k, v) in Headers) head.Append(k).Append(": ").Append(v).Append("\r\n");
        head.Append("\r\n");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(head.ToString()), ct);
        if (includeBody && Body.Length > 0) await stream.WriteAsync(Body, ct);
        await stream.FlushAsync(ct);
    }

    // ---------------------------------------------------------------- типові відповіді
    public static HttpResponse Create(int code, byte[] body, string contentType)
    {
        var r = new HttpResponse { StatusCode = code, ReasonPhrase = StatusCodes.Reason(code), Body = body };
        r.Headers["Content-Type"] = contentType;
        return r;
    }

    public static HttpResponse Html(string html, int code = 200) =>
        Create(code, Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8");

    public static HttpResponse Text(string text, int code = 200) =>
        Create(code, Encoding.UTF8.GetBytes(text), "text/plain; charset=utf-8");

    public static HttpResponse File(byte[] data, string contentType, DateTime lastModifiedUtc)
    {
        var r = Create(200, data, contentType);
        r.Headers["Last-Modified"] = lastModifiedUtc.ToString("R", CultureInfo.InvariantCulture);
        return r;
    }

    public static HttpResponse Redirect(string location, int code = 302)
    {
        var r = Html($"<p>Перенаправлення на <a href=\"{WebUtility.HtmlEncode(location)}\">{WebUtility.HtmlEncode(location)}</a></p>", code);
        r.Headers["Location"] = location;
        return r;
    }

    public static HttpResponse Error(int code, string? details = null)
    {
        var reason = StatusCodes.Reason(code);
        var html = $$"""
            <!DOCTYPE html><html lang="uk"><head><meta charset="utf-8"><title>{{code}} {{reason}}</title>
            <style>body{font-family:sans-serif;margin:4em;color:#333}h1{color:#a33}</style></head>
            <body><h1>{{code}} {{reason}}</h1><p>{{WebUtility.HtmlEncode(details ?? StatusCodes.Description(code))}}</p>
            <hr><small>MiniHttpServer</small></body></html>
            """;
        return Html(html, code);
    }
}
