using System.Globalization;
using System.Net;

namespace HttpServer.Core.Http.Building;

/// <summary>
/// Розпорядник (Director) шаблону Builder: знає, які кроки і в якому порядку потрібні для кожного
/// типового виду відповіді сервера. Для кожної відповіді бере новий будівельник з фабрики,
/// тому один розпорядник безпечно використовують усі потоки сервера.
/// </summary>
public sealed class ResponseDirector(Func<IResponseBuilder> newBuilder)
{
    public static ResponseDirector Default { get; } = new(() => new HttpResponseBuilder());

    /// <summary>HTML-сторінка (динамічна – без кешування).</summary>
    public HttpResponse Html(string html, int status = 200, HttpRequest? request = null) =>
        newBuilder().Status(status).ContentType("text/html; charset=utf-8").Body(html).NoCache()
            .CompressFor(request?.Headers.GetValueOrDefault("Accept-Encoding")).Build();

    public HttpResponse Text(string text, int status = 200) =>
        newBuilder().Status(status).ContentType("text/plain; charset=utf-8").Body(text).Build();

    public HttpResponse Json(string json, int status = 200) =>
        newBuilder().Status(status).ContentType("application/json; charset=utf-8").Body(json).NoCache().Build();

    /// <summary>
    /// Статичний файл: Last-Modified, ETag, Cache-Control, стиснення; умовний запит
    /// (If-None-Match / If-Modified-Since) отримує 304 Not Modified без тіла.
    /// </summary>
    public HttpResponse File(byte[] data, string contentType, DateTime lastModifiedUtc, HttpRequest? request = null)
    {
        var etag = HttpResponseBuilder.ETagOf(data);
        var lastModified = lastModifiedUtc.ToUniversalTime();
        lastModified = lastModified.AddTicks(-(lastModified.Ticks % TimeSpan.TicksPerSecond));   // точність HTTP-дати – секунда
        if (request is not null && NotModified(request, etag, lastModified))
            return newBuilder().Status(304).Header("ETag", etag).LastModified(lastModified)
                .CacheFor(TimeSpan.FromMinutes(10)).Build();
        return newBuilder().Status(200).ContentType(contentType).Body(data).LastModified(lastModified).WithETag()
            .CacheFor(TimeSpan.FromMinutes(10)).CompressFor(request?.Headers.GetValueOrDefault("Accept-Encoding")).Build();
    }

    public HttpResponse Redirect(string location, int status = 302)
    {
        var href = WebUtility.HtmlEncode(location);
        return newBuilder().Status(status).Header("Location", location).ContentType("text/html; charset=utf-8")
            .Body($"<p>Перенаправлення на <a href=\"{href}\">{href}</a></p>").Build();
    }

    public HttpResponse Error(int status, string? details = null)
    {
        var reason = StatusCodes.Reason(status);
        var html = $$"""
            <!DOCTYPE html><html lang="uk"><head><meta charset="utf-8"><title>{{status}} {{reason}}</title>
            <style>body{font-family:sans-serif;margin:4em;color:#333}h1{color:#a33}</style></head>
            <body><h1>{{status}} {{reason}}</h1><p>{{WebUtility.HtmlEncode(details ?? StatusCodes.Description(status))}}</p>
            <hr><small>MiniHttpServer</small></body></html>
            """;
        return newBuilder().Status(status).ContentType("text/html; charset=utf-8").Body(html).NoCache().Build();
    }

    public HttpResponse MethodNotAllowed(params string[] allowed)
    {
        var r = Error(405);
        r.Headers["Allow"] = string.Join(", ", allowed);
        return r;
    }

    public HttpResponse ServiceUnavailable(string details, int retryAfterSeconds)
    {
        var r = Error(503, details);
        r.Headers["Retry-After"] = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        return r;
    }

    private static bool NotModified(HttpRequest r, string etag, DateTime lastModified)
    {
        if (r.Headers.TryGetValue("If-None-Match", out var inm))
            return inm.Split(',').Any(t => t.Trim() == etag || t.Trim() == "*");
        return r.Headers.TryGetValue("If-Modified-Since", out var ims) &&
               DateTime.TryParse(ims, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var since) &&
               lastModified <= since;
    }
}
