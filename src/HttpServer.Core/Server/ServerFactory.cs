using HttpServer.Core.Admin;
using HttpServer.Core.Server.Mediation;

namespace HttpServer.Core.Server;

/// <summary>Зібраний сервер: хост, адмін-панель, маршрутизатор і посередник з колегами.</summary>
public sealed record ServerInstance(ServerServices Services, HttpServerHost Host, AdminController Admin,
                                    RequestRouter Router, ServerMediator Mediator, P2P.PeerNodeService Peers,
                                    Security.SessionStore Sessions, Filters.RequestFilter Pipeline);

/// <summary>Складання об'єктів сервера в одному місці (використовують застосунок і тести).</summary>
public static class ServerFactory
{
    public static ServerInstance Create(ServerServices services, TextWriter? console = null, TimeSpan? logFlushInterval = null)
    {
        var admin = new AdminController(services);
        var router = new RequestRouter(services, admin);
        var host = new HttpServerHost(services, router);
        admin.Host = host;
        var mediator = new ServerMediator(services,
            new RequestLogWriter(services.Log, logFlushInterval ?? TimeSpan.FromMilliseconds(250)),
            new LiveStatistics(), new ErrorRateWatcher(), new EventJournal(),
            console is null ? null : new ConsoleMonitor(console));
        mediator.Attach(host);
        mediator.Attach(admin);
        admin.Live = mediator.Statistics;
        admin.Events = mediator.Journal;

        // ЛР9: вузол P2P – колега посередника; працює, якщо задано peer_port
        var peers = new P2P.PeerNodeService(services, () =>
        {
            var live = mediator.Statistics.Snapshot();
            return new P2P.NodeStats(host.State.Name,
                host.StartedAt is { } t ? Math.Round((DateTime.UtcNow - t).TotalSeconds) : 0,
                live.Total, live.Errors, live.Bytes, live.LastMinute,
                services.Sites.GetAll().Count, services.Peers.GetAll().Count(p => p.IsActive));
        });
        mediator.Attach(peers);
        mediator.Peers = peers;
        admin.P2P = peers;
        router.Register(new Handlers.PeerFileHandlerCreator(peers));
        router.Register(new Handlers.DirectoryListingHandlerCreator());

        // Конвеєр обробки запиту (Chain of Responsibility): IP-правила → ліміт частоти → автентифікація → стан сервера
        var sessions = new Security.SessionStore(() => TimeSpan.FromMinutes(Math.Max(1, services.Settings.SessionTimeoutMinutes)));
        var access = new Filters.IpAccessFilter(services.AccessRules);
        var rate = new Filters.RateLimitFilter(new Security.RateLimiter(() => (services.Settings.RateLimitPerMinute, services.Settings.RateLimitBurst)));
        var auth = new Filters.AdminAuthFilter(services.Users, sessions);
        foreach (var f in new Filters.RequestFilter[] { access, rate, auth }) mediator.Attach(f);
        host.UseFilters(access, rate, auth);
        mediator.AccessFilter = access;
        admin.Sessions = sessions;
        admin.RateLimiter = rate.Limiter;
        return new ServerInstance(services, host, admin, router, mediator, peers, sessions, host.Pipeline);
    }
}
