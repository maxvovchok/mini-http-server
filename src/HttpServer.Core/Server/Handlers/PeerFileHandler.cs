using HttpServer.Core.Http.Building;
using HttpServer.Core.P2P;

namespace HttpServer.Core.Server.Handlers;

/// <summary>
/// Обробник (ЛР9): файлу немає на цьому сервері – запитуємо його в інших вузлів мережі.
/// Відповідь позначається заголовком X-Served-By з іменем вузла, що віддав файл.
/// </summary>
public sealed class PeerFileHandler(PeerNodeService peers) : IRequestHandler
{
    public string Name => "p2p";

    public RouteResult Handle(RequestContext ctx)
    {
        var host = ctx.Request.Host.Split(':')[0];
        var found = peers.FetchFileAsync(host, ctx.Request.Path).GetAwaiter().GetResult();
        if (found is not { } f)
            return new(ResponseDirector.Default.Error(404, $"Ресурс {ctx.Request.Path} не знайдено ні тут, ні на інших вузлах."),
                       Name, ctx.Site?.Id);
        var r = ResponseDirector.Default.File(Convert.FromBase64String(f.File.Data!), f.File.ContentType ?? "application/octet-stream",
                                              DateTime.UtcNow, ctx.Request);
        r.Headers["X-Served-By"] = $"{f.Peer.NodeName} ({f.Peer.Address}:{f.Peer.Port})";
        return new(r, Name, ctx.Site?.Id);
    }
}

/// <summary>Творець для PeerFileHandler: лише коли файл не знайдено локально, правила немає і є активні вузли.</summary>
public sealed class PeerFileHandlerCreator(PeerNodeService peers) : HandlerCreator
{
    public override bool CanHandle(RequestContext ctx) =>
        peers.IsRunning && ctx.FileKind == StaticFiles.Kind.NotFound && ctx.Redirect is null &&
        !ctx.Request.Path.EndsWith(".chtml", StringComparison.OrdinalIgnoreCase) &&
        ctx.Services.Peers.GetAll().Any(p => p.IsActive);

    protected override IRequestHandler CreateHandler() => new PeerFileHandler(peers);
}
