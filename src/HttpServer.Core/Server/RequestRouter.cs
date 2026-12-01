using System.Text;
using HttpServer.Core.Admin;
using HttpServer.Core.Http;

namespace HttpServer.Core.Server;

/// <summary>
/// Вибір способу обробки запиту: адмін-панель, перенаправлення, chtml-сторінка, статичний файл або помилка.
/// </summary>
public sealed class RequestRouter(ServerServices services, AdminController admin)
{
    private readonly ChtmlRenderer _chtml = new(services);

    public RouteResult Route(HttpRequest req)
    {
        if (req.Path == "/admin" || req.Path.StartsWith("/admin/", StringComparison.Ordinal))
            return new(admin.Handle(req), "admin", null);

        var site = services.Sites.FindByHost(req.Host);
        if (site is null)
            return new(HttpResponse.Error(404, $"Для хоста '{req.Host}' не налаштовано жодного сайту."), "error", null);

        if (req.Method is not ("GET" or "HEAD"))
        {
            var r = HttpResponse.Error(405);
            r.Headers["Allow"] = "GET, HEAD";
            return new(r, "error", site.Id);
        }

        var rule = services.Redirects.Find(site.Id, req.Path);
        if (rule is not null) return new(HttpResponse.Redirect(rule.ToUrl, rule.StatusCode), "redirect", site.Id);

        var (kind, file) = StaticFiles.Resolve(site, req.Path);
        switch (kind)
        {
            case StaticFiles.Kind.Forbidden: return new(HttpResponse.Error(403), "error", site.Id);
            case StaticFiles.Kind.NotFound: return new(HttpResponse.Error(404, $"Ресурс {req.Path} не знайдено."), "error", site.Id);
        }

        if (file!.EndsWith(".chtml", StringComparison.OrdinalIgnoreCase))
        {
            var html = _chtml.Render(File.ReadAllText(file, Encoding.UTF8), req, site);
            return new(HttpResponse.Html(html), "chtml", site.Id);
        }
        return new(HttpResponse.File(File.ReadAllBytes(file), MimeTypes.For(file), File.GetLastWriteTimeUtc(file)),
                   "static", site.Id);
    }
}
