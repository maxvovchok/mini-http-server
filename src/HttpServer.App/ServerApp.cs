using HttpServer.Core.Admin;
using HttpServer.Core.Domain;
using HttpServer.Core.Security;
using HttpServer.Core.Server;
using HttpServer.Core.Server.Mediation;
using HttpServer.Data;

namespace HttpServer.App;

/// <summary>
/// Складання застосунку (composition root): БД, репозиторії, далі – ServerFactory (хост, адмін-панель, посередник).
/// Якщо в БД ще немає сайтів, створюється сайт за замовчуванням "*" з каталогом www/main;
/// якщо немає користувачів – адміністратор admin (пароль з параметра або випадковий).
/// </summary>
public sealed class ServerApp
{
    public required ServerServices Services { get; init; }
    public required HttpServerHost Host { get; init; }
    public required AdminController Admin { get; init; }
    public required ServerMediator Mediator { get; init; }

    /// <summary>Пароль адміністратора, створений випадково під час першого запуску (показується в консолі один раз).</summary>
    public string? GeneratedAdminPassword { get; private init; }

    /// <param name="adminPassword">Пароль користувача admin, якщо в БД ще немає користувачів (null – випадковий).</param>
    public static ServerApp Create(string dbFile, string? adminPassword = null)
    {
        var db = new SqliteDatabase(dbFile);
        db.EnsureCreated();
        var services = SqliteServices.Create(db);
        if (services.Sites.GetAll().Count == 0)
        {
            services.Sites.Add(new Site { Name = "Головний сайт", HostName = "*", RootPath = "www/main", AllowDirectoryListing = true });
            services.Sites.Add(new Site { Name = "Документація", HostName = "docs.localhost", RootPath = "www/docs",
                                          DefaultDocument = "index.html" });
        }
        string? generated = null;
        if (services.Users.Count() == 0)
        {
            if (adminPassword is null) generated = adminPassword = PasswordHasher.Generate();
            services.Users.Add(new AdminUser { Login = "admin", PasswordHash = PasswordHasher.Hash(adminPassword), Role = UserRole.Admin });
        }
        var server = ServerFactory.Create(services, Console.Out);
        return new ServerApp { Services = services, Host = server.Host, Admin = server.Admin, Mediator = server.Mediator,
                               GeneratedAdminPassword = generated };
    }
}
