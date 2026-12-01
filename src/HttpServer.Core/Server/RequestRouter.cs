using System.Text;
using HttpServer.Core.Admin;
using HttpServer.Core.Http;
using HttpServer.Core.Http.Building;

namespace HttpServer.Core.Server;

/// <summary>
/// Вибір способу обробки запиту: адмін-панель, перенаправлення, chtml-сторінка, статичний файл або помилка.
/// </summary>
public sealed class RequestRouter(ServerServices services, AdminController admin)
{
    private readonly ChtmlRenderer _chtml = new(services);
    private static readonly ResponseDirector R = ResponseDirector.Default;

    public RouteResult Route(HttpRequest req)
    {
        if (req.Path == "/admin" || req.Path.StartsWith("/admin/", StringComparison.Ordinal))
            return new(admin.Handle(req), "admin", null);

        var site = services.Sites.FindByHost(req.Host);
        if (site is null)
            return new(R.Error(404, $"Для хоста '{req.Host}' не налаштовано жодного сайту."), "error", null);

        if (req.Method is not ("GET" or "HEAD"))
        {
            return new(R.MethodNotAllowed("GET", "HEAD"), "error", site.Id);
        }

        var rule = services.Redirects.Find(site.Id, req.Path);
        if (rule is not null) return new(R.Redirect(rule.ToUrl, rule.StatusCode), "redirect", site.Id);

        var (kind, file) = StaticFiles.Resolve(site, req.Path);
        switch (kind)
        {
            case StaticFiles.Kind.Forbidden: return new(R.Error(403), "error", site.Id);
            case StaticFiles.Kind.NotFound: return new(R.Error(404, $"Ресурс {req.Path} не знайдено."), "error", site.Id);
        }

        if (file!.EndsWith(".chtml", StringComparison.OrdinalIgnoreCase))
        {
            var html = _chtml.Render(File.ReadAllText(file, Encoding.UTF8), req, site);
            return new(R.Html(html, 200, req), "chtml", site.Id);
        }
        return new(R.File(File.ReadAllBytes(file), MimeTypes.For(file), File.GetLastWriteTimeUtc(file), req),
                   "static", site.Id);
    }
}
