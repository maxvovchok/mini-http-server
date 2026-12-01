using System.Globalization;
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

public sealed class ErrorHandler(int status, string? details = null) : IRequestHandler
{
    public string Name => "error";
    public RouteResult Handle(RequestContext ctx) =>
        new(status == 405 ? ResponseDirector.Default.MethodNotAllowed("GET", "HEAD") : ResponseDirector.Default.Error(status, details),
            Name, ctx.Site?.Id);
}
