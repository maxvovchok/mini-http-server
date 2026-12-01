using System.Net;
using HttpServer.Core.Admin;
using HttpServer.Core.Domain;
using HttpServer.Core.Repositories;
using HttpServer.Core.Server;
using HttpServer.Core.Server.States;
using HttpServer.Data;

namespace HttpServer.Tests;

/// <summary>ЛР4: шаблон State – життєвий цикл сервера.</summary>
public sealed class StateTests : IAsyncLifetime
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"state_{Guid.NewGuid():N}.db");
    private HttpServerHost _host = null!;
    private ServerServices _services = null!;
    private HttpClient _http = null!;

    public Task InitializeAsync()
    {
        var db = new SqliteDatabase(_db);
        db.EnsureCreated();
        _services = new ServerServices(new SqliteSiteRepository(db), new SqliteRedirectRuleRepository(db),
            new SqliteRequestLogRepository(db), new SqlitePeerRepository(db), new SqliteSettingsRepository(db));
        var root = Directory.CreateTempSubdirectory("st").FullName;
        File.WriteAllText(Path.Combine(root, "index.html"), "ok");
        _services.Sites.Add(new Site { Name = "S", HostName = "*", RootPath = root, DefaultDocument = "index.html" });
        _services.Settings.Port = ServerEndToEndTests.FreePort();
        var admin = new AdminController(_services);
        _host = new HttpServerHost(_services, new RequestRouter(_services, admin));
        admin.Host = _host;
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_services.Settings.Port}") };
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _host.StopAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task Lifecycle_Transitions()
    {
        var changes = new List<string>();
        _host.StateChanged += (a, b) => changes.Add($"{a.Name}->{b.Name}");

        Assert.IsType<StoppedState>(_host.State);
        _host.Start();
        Assert.IsType<RunningState>(_host.State);
        _host.Pause();
        Assert.IsType<PausedState>(_host.State);
        _host.Resume();
        await _host.StopAsync();
        Assert.IsType<StoppedState>(_host.State);
        Assert.Equal(["зупинено->працює", "працює->призупинено", "призупинено->працює", "працює->зупинено"], changes);
    }

    [Fact]
    public async Task InvalidTransitions_Throw()
    {
        Assert.Throws<InvalidOperationException>(() => _host.Pause());      // не можна призупинити зупинений
        Assert.Throws<InvalidOperationException>(() => _host.Resume());
        _host.Start();
        var e = Assert.Throws<InvalidOperationException>(() => _host.Start());   // повторний запуск
        Assert.Contains("працює", e.Message);
        Assert.Throws<InvalidOperationException>(() => _host.Resume());     // не призупинено
        await _host.StopAsync();
        await _host.StopAsync();                                            // зупинка зупиненого – без помилки
    }

    [Fact]
    public async Task Paused_SitesReturn503_AdminWorks()
    {
        _host.Start();
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/")).StatusCode);
        _host.Pause();
        var r = await _http.GetAsync("/");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("60", r.Headers.RetryAfter!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/admin")).StatusCode);
        // відновлення через форму адмін-панелі
        var resume = await _http.PostAsync("/admin/server/resume", new StringContent(""));
        Assert.Equal(HttpStatusCode.OK, resume.StatusCode);                 // 303 -> /admin
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Restart_AppliesSavedSettings()
    {
        _host.Start();
        var newPort = ServerEndToEndTests.FreePort();
        var saved = _services.SettingsRepository.LoadServerSettings();
        saved.Port = newPort;
        _services.SettingsRepository.SaveServerSettings(saved);
        await _host.RestartAsync();
        Assert.IsType<RunningState>(_host.State);
        Assert.Equal(newPort, _host.Port);
        using var c = new HttpClient();
        Assert.Equal("ok", await c.GetStringAsync($"http://127.0.0.1:{newPort}/"));
    }
}
