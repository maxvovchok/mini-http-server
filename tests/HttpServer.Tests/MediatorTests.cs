using System.Net;
using HttpServer.Core.Domain;
using HttpServer.Core.Repositories;
using HttpServer.Core.Server;
using HttpServer.Core.Server.Mediation;
using HttpServer.Data;

namespace HttpServer.Tests;

/// <summary>ЛР7: шаблон Mediator – взаємодія компонентів сервера через посередника.</summary>
public sealed class MediatorTests : IAsyncLifetime
{
    private readonly string _dbFile = Path.Combine(Path.GetTempPath(), $"med_{Guid.NewGuid():N}.db");
    private ServerServices _services = null!;
    private ServerInstance _server = null!;
    private readonly StringWriter _console = new();
    private HttpClient _http = null!;

    public Task InitializeAsync()
    {
        var db = new SqliteDatabase(_dbFile);
        db.EnsureCreated();
        _services = new ServerServices(new SqliteSiteRepository(db), new SqliteRedirectRuleRepository(db),
            new SqliteRequestLogRepository(db), new SqlitePeerRepository(db), new SqliteSettingsRepository(db));
        var root = Directory.CreateTempSubdirectory("med").FullName;
        File.WriteAllText(Path.Combine(root, "index.html"), "ok");
        _services.Sites.Add(new Site { Name = "S", HostName = "*", RootPath = root, DefaultDocument = "index.html" });
        _services.Settings.Port = ServerEndToEndTests.FreePort();
        _server = ServerFactory.Create(_services, _console, TimeSpan.FromHours(1));   // таймер не заважає: скидання лише явне
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_services.Settings.Port}") };
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _server.Host.StopAsync();
        _server.Mediator.Logger.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private static RequestLogEntry Entry(int status) =>
        new() { Path = "/x", StatusCode = status, ClientAddress = "t", Handler = "test" };

    [Fact]
    public void RequestCompleted_IsRoutedTo_Logger_Statistics_Console()
    {
        var m = _server.Mediator;
        m.Notify(this, new RequestCompleted(Entry(200)));
        m.Notify(this, new RequestCompleted(Entry(404)));
        Assert.Equal(2, m.Logger.Pending);                       // у черзі, ще не в БД
        Assert.Empty(_services.Log.GetAll());
        Assert.Equal((2L, 1L), (m.Statistics.Snapshot().Total, m.Statistics.Snapshot().Errors));
        Assert.Contains("/x", _console.ToString());
        m.Notify(this, new FlushLogRequested());
        Assert.Equal(2, _services.Log.GetAll().Count);
    }

    [Fact]
    public void LogRequestsOff_SkipsLogger_ButKeepsStatistics()
    {
        _services.Settings.LogRequests = false;
        _server.Mediator.Notify(this, new RequestCompleted(Entry(200)));
        Assert.Equal(0, _server.Mediator.Logger.Pending);
        Assert.Equal(1, _server.Mediator.Statistics.Snapshot().Total);
    }

    [Fact]
    public void ErrorBurst_RaisesAlert_ThroughMediator_AndClears()
    {
        var m = _server.Mediator;
        for (int i = 0; i < 20; i++) m.Notify(this, new RequestCompleted(Entry(i % 2 == 0 ? 500 : 200)));
        Assert.True(m.Watcher.Alarm);
        Assert.Contains(m.Journal.Recent(5), e => e.Kind == "тривога");
        Assert.Contains("! Частка помилок 50%", _console.ToString());
        for (int i = 0; i < 20; i++) m.Notify(this, new RequestCompleted(Entry(200)));
        Assert.False(m.Watcher.Alarm);
        Assert.Equal("норма", m.Journal.Recent(1)[0].Kind);
    }

    [Fact]
    public async Task Stop_FlushesBufferedLog()
    {
        _server.Host.Start();
        await _http.GetAsync("/");
        await _http.GetAsync("/missing");
        Assert.Empty(_services.Log.GetAll());                    // буфер не скинуто (таймер – 1 год)
        await _server.Host.StopAsync();                          // StateChanged → посередник → Logger.Flush
        Assert.Equal(2, _services.Log.GetAll().Count);
        Assert.Contains(_server.Mediator.Journal.Recent(5), e => e.Text == "працює → зупинено");
    }

    [Fact]
    public async Task AdminForms_NotifyMediator()
    {
        _server.Host.Start();
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["port"] = "9999", ["bind_address"] = "127.0.0.1", ["mode"] = "AsyncEvent", ["max_connections"] = "10",
            ["request_timeout_ms"] = "5000", ["server_name"] = "X", ["log_requests"] = "1",
        });
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsync("/admin/settings", form)).StatusCode);
        Assert.Contains(_server.Mediator.Journal.Recent(5), e => e.Kind == "налаштування" && e.Text.Contains("9999"));
        Assert.Equal(9999, _services.SettingsRepository.LoadServerSettings().Port);
        var html = await _http.GetStringAsync("/admin");
        Assert.Contains("Події сервера", html);
        Assert.Contains("за останню хвилину", html);
    }
}
