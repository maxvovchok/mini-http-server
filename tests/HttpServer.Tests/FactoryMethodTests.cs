using HttpServer.Core.Admin;
using HttpServer.Core.Domain;
using HttpServer.Core.Http;
using HttpServer.Core.Http.Building;
using HttpServer.Core.Server;
using HttpServer.Core.Server.Handlers;
using HttpServer.Data;

namespace HttpServer.Tests;

/// <summary>ЛР6: шаблон Factory Method – творці обробників запитів.</summary>
public sealed class FactoryMethodTests : IDisposable
{
    private readonly string _dbFile = Path.Combine(Path.GetTempPath(), $"fm_{Guid.NewGuid():N}.db");
    private readonly ServerServices _services;
    private readonly RequestRouter _router;
    private readonly string _root = Directory.CreateTempSubdirectory("fm").FullName;

    public FactoryMethodTests()
    {
        var db = new SqliteDatabase(_dbFile);
        db.EnsureCreated();
        _services = new ServerServices(new SqliteSiteRepository(db), new SqliteRedirectRuleRepository(db),
            new SqliteRequestLogRepository(db), new SqlitePeerRepository(db), new SqliteSettingsRepository(db));
        File.WriteAllText(Path.Combine(_root, "index.chtml"), "<b>@Request.Path</b>");
        File.WriteAllText(Path.Combine(_root, "app.js"), "let x = 1;");
        var site = new Site { Name = "S", HostName = "*", RootPath = _root };
        _services.Sites.Add(site);
        _services.Redirects.Add(new RedirectRule { SiteId = site.Id, FromPath = "/go", ToUrl = "https://kpi.ua", StatusCode = 302 });
        _router = new RequestRouter(_services, new AdminController(_services));
    }

    public void Dispose() => Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

    private RouteResult Get(string path, string method = "GET") =>
        _router.Route(HttpRequestParser.Parse($"{method} {path} HTTP/1.1\r\nHost: localhost\r\n\r\n"));

    [Theory]
    [InlineData("/admin", "admin", 200)]
    [InlineData("/server-status", "status", 200)]
    [InlineData("/go", "redirect", 302)]
    [InlineData("/", "chtml", 200)]
    [InlineData("/app.js", "static", 200)]
    [InlineData("/nope", "error", 404)]
    [InlineData("/../x", "error", 403)]
    public void EachRequest_GetsHandlerFromProperCreator(string path, string handler, int status)
    {
        var r = Get(path);
        Assert.Equal(handler, r.Handler);
        Assert.Equal(status, r.Response.StatusCode);
    }

    [Fact]
    public void ServerStatus_IsJson()
    {
        var r = Get("/server-status");
        Assert.StartsWith("application/json", r.Response.Headers["Content-Type"]);
        var doc = System.Text.Json.JsonDocument.Parse(r.Response.Body);
        Assert.Equal("S", doc.RootElement.GetProperty("sites")[0].GetProperty("Name").GetString());
    }

    /// <summary>Новий вид ресурсу – новий творець; маршрутизатор не змінюється.</summary>
    private sealed class HealthCreator : HandlerCreator
    {
        public override bool CanHandle(RequestContext ctx) => ctx.Request.Path == "/health";
        protected override IRequestHandler CreateHandler() => new HealthHandler();

        private sealed class HealthHandler : IRequestHandler
        {
            public string Name => "health";
            public RouteResult Handle(RequestContext ctx) => new(ResponseDirector.Default.Text("OK"), Name, ctx.Site?.Id);
        }
    }

    [Fact]
    public void NewCreator_ExtendsRouter_WithoutChangingIt()
    {
        Assert.Equal(404, Get("/health").Response.StatusCode);
        _router.Register(new HealthCreator());
        var r = Get("/health");
        Assert.Equal(("health", 200), (r.Handler, r.Response.StatusCode));
        Assert.Equal("HealthCreator", _router.Creators.ElementAt(2));
    }
}
