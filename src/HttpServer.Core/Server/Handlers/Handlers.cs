using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using HttpServer.Core.Admin;
using HttpServer.Core.Domain;
using HttpServer.Core.Http;
using HttpServer.Core.Http.Building;

namespace HttpServer.Core.Server.Handlers;

/// <summary>Усе, що відомо про запит перед обробкою: сайт, правило перенаправлення, файл.</summary>
public sealed class RequestContext
{
    public required HttpRequest Request { get; init; }
    public required ServerServices Services { get; init; }
    public Site? Site { get; init; }
    public RedirectRule? Redirect { get; init; }
    public StaticFiles.Kind FileKind { get; init; } = StaticFiles.Kind.NotFound;
    public string? File { get; init; }
}

/// <summary>Продукт шаблону Factory Method: обробник одного виду ресурсу.</summary>
public interface IRequestHandler
{
    string Name { get; }
    RouteResult Handle(RequestContext ctx);
}

// ==================================================================== конкретні продукти
public sealed class AdminHandler(AdminController admin) : IRequestHandler
{
    public string Name => "admin";
    public RouteResult Handle(RequestContext ctx) => new(admin.Handle(ctx.Request), Name, null);
}

public sealed class RedirectHandler : IRequestHandler
{
    public string Name => "redirect";
    public RouteResult Handle(RequestContext ctx) =>
        new(ResponseDirector.Default.Redirect(ctx.Redirect!.ToUrl, ctx.Redirect.StatusCode), Name, ctx.Site?.Id);
}

public sealed class ChtmlPageHandler(ChtmlRenderer renderer) : IRequestHandler
{
    public string Name => "chtml";
    public RouteResult Handle(RequestContext ctx)
    {
        try
        {
            var html = renderer.RenderFile(ctx.File!, ctx.Request, ctx.Site!);
            return new(ResponseDirector.Default.Html(html, 200, ctx.Request), Name, ctx.Site!.Id);
        }
        catch (Chtml.ChtmlException e)
        {
            return new(ResponseDirector.Default.Error(500, $"Помилка в {Path.GetFileName(ctx.File)}: {e.Message}"), Name, ctx.Site!.Id);
        }
    }
}

public sealed class StaticFileHandler : IRequestHandler
{
    public string Name => "static";
    public RouteResult Handle(RequestContext ctx)
    {
        var f = ctx.File!;
        return new(ResponseDirector.Default.File(System.IO.File.ReadAllBytes(f), MimeTypes.For(f),
            System.IO.File.GetLastWriteTimeUtc(f), ctx.Request), Name, ctx.Site!.Id);
    }
}

/// <summary>Машиночитаний стан сервера у JSON (аналог mod_status): /server-status.</summary>
public sealed class ServerStatusHandler(Func<HttpServerHost?> host) : IRequestHandler
{
    public string Name => "status";
    public RouteResult Handle(RequestContext ctx)
    {
        var h = host();
        var st = ctx.Services.Log.GetStatistics(DateTime.UtcNow.AddHours(-1));
        var json = JsonSerializer.Serialize(new
        {
            server = ctx.Services.Settings.ServerName,
            state = h?.State.Name,
            startedAt = h?.StartedAt?.ToString("o", CultureInfo.InvariantCulture),
            activeConnections = h?.ActiveConnections ?? 0,
            mode = ctx.Services.Settings.Mode.ToString(),
            lastHour = new
            {
                requests = st.TotalRequests, errorRate = Math.Round(st.ErrorRate, 4),
                avgMs = Math.Round(st.AverageDurationMs, 3), bytes = st.TotalBytes,
                byStatus = st.ByStatus.ToDictionary(p => p.Key.ToString(), p => p.Value),
            },
            sites = ctx.Services.Sites.GetAll().Select(s => new { s.Id, s.Name, s.HostName, s.IsEnabled }),
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return new(ResponseDirector.Default.Json(json), Name, null);
    }
}

/// <summary>
/// Сторінка помилки. Якщо в кореневому каталозі сайту є errors/{код}.html – віддається вона (власний дизайн сайту),
/// інакше – стандартна сторінка сервера.
/// </summary>
public sealed class ErrorHandler(int status, string? details = null) : IRequestHandler
{
    public string Name => "error";
    public RouteResult Handle(RequestContext ctx)
    {
        if (ctx.Site is { } site && CustomPage(site, status) is { } page)
        {
            var r = ResponseDirector.Default.Html(page, status, ctx.Request);
            if (status == 405) r.Headers["Allow"] = "GET, HEAD";
            return new(r, Name, site.Id);
        }
        return new(status == 405 ? ResponseDirector.Default.MethodNotAllowed("GET", "HEAD") : ResponseDirector.Default.Error(status, details),
                   Name, ctx.Site?.Id);
    }

    public static string? CustomPage(Site site, int status)
    {
        var file = Path.Combine(site.RootPath, "errors", $"{status}.html");
        return System.IO.File.Exists(file) ? System.IO.File.ReadAllText(file) : null;
    }
}

/// <summary>Перелік файлів і підкаталогів (як autoindex у nginx): імена, розміри, дати зміни.</summary>
public sealed class DirectoryListingHandler : IRequestHandler
{
    public string Name => "listing";

    public RouteResult Handle(RequestContext ctx)
    {
        var dir = new DirectoryInfo(ctx.File!);
        var basePath = ctx.Request.Path.EndsWith('/') ? ctx.Request.Path : ctx.Request.Path + "/";
        string Href(string name) => string.Join("/", (basePath + name).Split('/').Select(Uri.EscapeDataString));
        var rows = new StringBuilder();
        if (basePath != "/") rows.Append("<tr><td><a href=\"../\">../</a></td><td></td><td></td></tr>");
        foreach (var d in dir.EnumerateDirectories().Where(d => !d.Name.StartsWith('.')).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            rows.Append($"<tr><td><a href=\"{Href(d.Name)}/\">{WebUtility.HtmlEncode(d.Name)}/</a></td><td>–</td><td>{d.LastWriteTime:dd.MM.yyyy HH:mm}</td></tr>");
        foreach (var f in dir.EnumerateFiles().Where(f => !f.Name.StartsWith('.')).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            rows.Append($"<tr><td><a href=\"{Href(f.Name)}\">{WebUtility.HtmlEncode(f.Name)}</a></td><td class=\"n\">{Size(f.Length)}</td><td>{f.LastWriteTime:dd.MM.yyyy HH:mm}</td></tr>");
        var title = WebUtility.HtmlEncode("Вміст " + basePath);
        var html = $$"""
            <!DOCTYPE html><html lang="uk"><head><meta charset="utf-8"><title>{{title}}</title>
            <style>body{font-family:sans-serif;margin:2em}table{border-collapse:collapse}td,th{padding:3px 14px;text-align:left}
            td.n{text-align:right}tr:nth-child(even){background:#f3f5f8}</style></head>
            <body><h1>{{title}}</h1><table><tr><th>Ім'я</th><th>Розмір</th><th>Змінено</th></tr>{{rows}}</table>
            <hr><small>{{WebUtility.HtmlEncode(ctx.Services.Settings.ServerName)}}</small></body></html>
            """;
        return new(ResponseDirector.Default.Html(html, 200, ctx.Request), Name, ctx.Site!.Id);
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Б",
        < 1024 * 1024 => $"{bytes / 1024.0:0.0} КБ",
        _ => $"{bytes / 1024.0 / 1024.0:0.0} МБ",
    };
}
