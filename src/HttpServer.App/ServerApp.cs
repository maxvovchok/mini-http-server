using HttpServer.Core.Admin;
using HttpServer.Core.Domain;
using HttpServer.Core.Server;
using HttpServer.Core.Server.Mediation;
using HttpServer.Data;

namespace HttpServer.App;

/// <summary>
/// Складання застосунку (composition root): БД, репозиторії, далі – ServerFactory (хост, адмін-панель, посередник).
/// Якщо в БД ще немає сайтів, створюється сайт за замовчуванням "*" з каталогом www/main.
/// </summary>
public sealed class ServerApp
{
    public required ServerServices Services { get; init; }
    public required HttpServerHost Host { get; init; }
    public required AdminController Admin { get; init; }
    public required ServerMediator Mediator { get; init; }

    public static ServerApp Create(string dbFile)
    {
        var db = new SqliteDatabase(dbFile);
        db.EnsureCreated();
        var services = new ServerServices(new SqliteSiteRepository(db), new SqliteRedirectRuleRepository(db),
            new SqliteRequestLogRepository(db), new SqlitePeerRepository(db), new SqliteSettingsRepository(db));
        if (services.Sites.GetAll().Count == 0)
        {
            services.Sites.Add(new Site { Name = "Головний сайт", HostName = "*", RootPath = "www/main" });
            services.Sites.Add(new Site { Name = "Документація", HostName = "docs.localhost", RootPath = "www/docs",
                                          DefaultDocument = "index.html" });
        }
        var server = ServerFactory.Create(services, Console.Out);
        return new ServerApp { Services = services, Host = server.Host, Admin = server.Admin, Mediator = server.Mediator };
    }
}
