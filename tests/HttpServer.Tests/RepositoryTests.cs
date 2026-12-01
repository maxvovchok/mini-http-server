using HttpServer.Core.Domain;
using HttpServer.Core.Repositories;
using HttpServer.Data;

namespace HttpServer.Tests;

/// <summary>Перевірка SQLite-репозиторіїв на тимчасовій БД.</summary>
public sealed class RepositoryTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"httpserver_test_{Guid.NewGuid():N}.db");
    private readonly SqliteDatabase _db;

    public RepositoryTests()
    {
        _db = new SqliteDatabase(_file);
        _db.EnsureCreated();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _file, _file + "-wal", _file + "-shm" }) if (File.Exists(f)) File.Delete(f);
    }

    [Fact]
    public void Site_Crud_And_FindByHost()
    {
        ISiteRepository repo = new SqliteSiteRepository(_db);
        var any = new Site { Name = "За замовчуванням", HostName = "*", RootPath = "www" };
        var docs = new Site { Name = "Docs", HostName = "Docs.Local", RootPath = "docs" };
        repo.Add(any);
        repo.Add(docs);
        Assert.True(docs.Id > any.Id);

        Assert.Equal("Docs", repo.FindByHost("docs.local:8080")?.Name);   // регістр і порт не важливі
        Assert.Equal("За замовчуванням", repo.FindByHost("other.host")?.Name);

        docs.IsEnabled = false;
        Assert.True(repo.Update(docs));
        Assert.Equal("За замовчуванням", repo.FindByHost("docs.local")?.Name);   // вимкнений сайт не обирається

        Assert.True(repo.Delete(any.Id));
        Assert.Null(repo.GetById(any.Id));
        Assert.Single(repo.GetAll());
    }

    [Fact]
    public void Redirects_AreDeletedWithSite()
    {
        var sites = new SqliteSiteRepository(_db);
        var rules = new SqliteRedirectRuleRepository(_db);
        var s = new Site { Name = "A", HostName = "a", RootPath = "a" };
        sites.Add(s);
        rules.Add(new RedirectRule { SiteId = s.Id, FromPath = "/old", ToUrl = "/new" });
        Assert.Equal("/new", rules.Find(s.Id, "/old")?.ToUrl);
        sites.Delete(s.Id);
        Assert.Empty(rules.GetAll());
    }

    [Fact]
    public void RequestLog_FilterAndStatistics()
    {
        IRequestLogRepository log = new SqliteRequestLogRepository(_db);
        var t = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        log.Add(new RequestLogEntry { Timestamp = t, Path = "/", StatusCode = 200, BytesSent = 100, DurationMs = 2, ClientAddress = "x" });
        log.Add(new RequestLogEntry { Timestamp = t.AddMinutes(1), Path = "/a", StatusCode = 404, DurationMs = 4, ClientAddress = "x" });
        log.Add(new RequestLogEntry { Timestamp = t.AddMinutes(2), Method = "POST", Path = "/a", StatusCode = 200, BytesSent = 50, DurationMs = 6, ClientAddress = "x" });

        Assert.Equal(2, log.Query(new RequestLogFilter { PathContains = "/a" }).Count);
        Assert.Single(log.Query(new RequestLogFilter { Method = "post" }));
        Assert.Equal(2, log.Query(new RequestLogFilter { From = t.AddSeconds(30) }).Count);

        var st = log.GetStatistics();
        Assert.Equal(3, st.TotalRequests);
        Assert.Equal(150, st.TotalBytes);
        Assert.Equal(4, st.AverageDurationMs, 6);
        Assert.Equal(2, st.ByStatus[200]);
        Assert.Equal(1.0 / 3, st.ErrorRate, 6);
        Assert.Equal(("/a", 2L), st.TopPaths[0]);
        Assert.Equal(1, log.DeleteOlderThan(t.AddSeconds(30)));
    }

    [Fact]
    public void Settings_RoundTrip()
    {
        ISettingsRepository repo = new SqliteSettingsRepository(_db);
        repo.SaveServerSettings(new ServerSettings { Port = 9000, Mode = ProcessingMode.ThreadPerConnection });
        repo.Set("port", "9001");
        var s = repo.LoadServerSettings();
        Assert.Equal(9001, s.Port);
        Assert.Equal(ProcessingMode.ThreadPerConnection, s.Mode);
    }

    [Fact]
    public void Peers_UniqueAddress()
    {
        IPeerRepository repo = new SqlitePeerRepository(_db);
        repo.Add(new PeerNode { Address = "10.0.0.2", Port = 9091 });
        Assert.NotNull(repo.Find("10.0.0.2", 9091));
        Assert.ThrowsAny<Exception>(() => repo.Add(new PeerNode { Address = "10.0.0.2", Port = 9091 }));
    }
}
