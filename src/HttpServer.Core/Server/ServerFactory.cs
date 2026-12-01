using HttpServer.Core.Admin;
using HttpServer.Core.Server.Mediation;

namespace HttpServer.Core.Server;

/// <summary>Зібраний сервер: хост, адмін-панель, маршрутизатор і посередник з колегами.</summary>
public sealed record ServerInstance(ServerServices Services, HttpServerHost Host, AdminController Admin,
                                    RequestRouter Router, ServerMediator Mediator);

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
        return new ServerInstance(services, host, admin, router, mediator);
    }
}
