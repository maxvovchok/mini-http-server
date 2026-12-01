using HttpServer.Core.Admin;
using HttpServer.Core.Http;
using HttpServer.Core.Server.Handlers;

namespace HttpServer.Core.Server;

/// <summary>
/// Маршрутизатор – клієнт шаблону Factory Method: збирає контекст запиту (сайт, правило, файл) і
/// передає його першому творцю, що погодився обробити запит. Про конкретні класи обробників не знає;
/// новий вид ресурсу додається новим творцем у списку, без зміни цього коду.
/// </summary>
public sealed class RequestRouter
{
    private readonly ServerServices _services;
    private readonly IReadOnlyList<HandlerCreator> _global;     // не залежать від сайту
    private readonly List<HandlerCreator> _site;                // працюють у межах сайту

    public RequestRouter(ServerServices services, AdminController admin)
    {
        _services = services;
        _global = [new AdminHandlerCreator(admin), new ServerStatusHandlerCreator(() => admin.Host)];
        _site = [new RedirectHandlerCreator(), new ChtmlHandlerCreator(new ChtmlRenderer(services)), new StaticFileHandlerCreator()];
    }

    /// <summary>Підключення нового творця (перевіряється раніше за вбудованих) – розширення без зміни маршрутизатора.</summary>
    public void Register(HandlerCreator creator) => _site.Insert(0, creator);

    /// <summary>Творці в порядку перевірки (для звіту та діагностики).</summary>
    public IEnumerable<string> Creators => _global.Concat(_site).Select(c => c.GetType().Name);

    public RouteResult Route(HttpRequest req)
    {
        var bare = new RequestContext { Request = req, Services = _services };
        foreach (var creator in _global)
            if (creator.CanHandle(bare)) return creator.Process(bare);

        var site = _services.Sites.FindByHost(req.Host);
        if (site is null)
            return new ErrorHandler(404, $"Для хоста '{req.Host}' не налаштовано жодного сайту.").Handle(bare);
        if (req.Method is not ("GET" or "HEAD"))
            return new ErrorHandler(405).Handle(new RequestContext { Request = req, Services = _services, Site = site });

        var (kind, file) = StaticFiles.Resolve(site, req.Path);
        var ctx = new RequestContext
        {
            Request = req, Services = _services, Site = site,
            Redirect = _services.Redirects.Find(site.Id, req.Path), FileKind = kind, File = file,
        };
        foreach (var creator in _site)
            if (creator.CanHandle(ctx)) return creator.Process(ctx);

        return kind == StaticFiles.Kind.Forbidden
            ? new ErrorHandler(403).Handle(ctx)
            : new ErrorHandler(404, $"Ресурс {req.Path} не знайдено.").Handle(ctx);
    }
}
