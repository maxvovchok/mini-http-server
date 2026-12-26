using HttpServer.Core.Admin;

namespace HttpServer.Core.Server.Handlers;

/// <summary>
/// Творець шаблону Factory Method. Process() – загальний алгоритм обробки, що працює з абстрактним
/// продуктом IRequestHandler; який саме обробник створити, вирішують підкласи у фабричному методі
/// CreateHandler(). CanHandle() – чи відповідає творець за цей запит.
/// </summary>
public abstract class HandlerCreator
{
    public abstract bool CanHandle(RequestContext ctx);

    /// <summary>Фабричний метод.</summary>
    protected abstract IRequestHandler CreateHandler();

    public RouteResult Process(RequestContext ctx)
    {
        var handler = CreateHandler();
        return handler.Handle(ctx);
    }
}

public sealed class AdminHandlerCreator(AdminController admin) : HandlerCreator
{
    public override bool CanHandle(RequestContext ctx) =>
        ctx.Request.Path == "/admin" || ctx.Request.Path.StartsWith("/admin/", StringComparison.Ordinal);
    protected override IRequestHandler CreateHandler() => new AdminHandler(admin);
}

public sealed class ServerStatusHandlerCreator(Func<HttpServerHost?> host) : HandlerCreator
{
    public override bool CanHandle(RequestContext ctx) => ctx.Request.Path == "/server-status";
    protected override IRequestHandler CreateHandler() => new ServerStatusHandler(host);
}

public sealed class RedirectHandlerCreator : HandlerCreator
{
    public override bool CanHandle(RequestContext ctx) => ctx.Redirect is not null;
    protected override IRequestHandler CreateHandler() => new RedirectHandler();
}

public sealed class ChtmlHandlerCreator(ChtmlRenderer renderer) : HandlerCreator
{
    public override bool CanHandle(RequestContext ctx) =>
        ctx.FileKind == StaticFiles.Kind.Found && ctx.File!.EndsWith(".chtml", StringComparison.OrdinalIgnoreCase);
    protected override IRequestHandler CreateHandler() => new ChtmlPageHandler(renderer);
}

public sealed class StaticFileHandlerCreator : HandlerCreator
{
    public override bool CanHandle(RequestContext ctx) => ctx.FileKind == StaticFiles.Kind.Found;
    protected override IRequestHandler CreateHandler() => new StaticFileHandler();
}

/// <summary>Курсова: перелік вмісту каталогу – новий вид ресурсу, доданий новим творцем без зміни маршрутизатора.</summary>
public sealed class DirectoryListingHandlerCreator : HandlerCreator
{
    public override bool CanHandle(RequestContext ctx) =>
        ctx.FileKind == StaticFiles.Kind.Directory && ctx.Site is { AllowDirectoryListing: true };
    protected override IRequestHandler CreateHandler() => new DirectoryListingHandler();
}
