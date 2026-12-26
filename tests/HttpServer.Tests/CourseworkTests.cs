using System.Net;
using System.Net.Sockets;
using System.Text;
using HttpServer.Core.Domain;
using HttpServer.Core.Http;
using HttpServer.Core.Http.Building;
using HttpServer.Core.Security;
using HttpServer.Core.Server;
using HttpServer.Core.Server.Connections;
using HttpServer.Core.Server.Filters;
using HttpServer.Core.Server.Mediation;
using HttpServer.Data;

namespace HttpServer.Tests;

// ======================================================================== модульні тести курсової
public class PasswordHasherTests
{
    [Fact]
    public void Hash_IsSalted_AndVerifies()
    {
        var a = PasswordHasher.Hash("secret123");
        var b = PasswordHasher.Hash("secret123");
        Assert.NotEqual(a, b);                                   // різна сіль – різні хеші
        Assert.StartsWith("pbkdf2-sha256$100000$", a);
        Assert.DoesNotContain("secret123", a);
        Assert.True(PasswordHasher.Verify("secret123", a));
        Assert.False(PasswordHasher.Verify("secret124", a));
        Assert.False(PasswordHasher.Verify("secret123", "md5$xxx"));
        Assert.False(PasswordHasher.Verify("secret123", "pbkdf2-sha256$100000$!!!$???"));
    }

    [Theory]
    [InlineData("short1", false)]
    [InlineData("onlyletters", false)]
    [InlineData("12345678", false)]
    [InlineData("letters123", true)]
    public void Validate_Policy(string pwd, bool ok) => Assert.Equal(ok, PasswordHasher.Validate(pwd) is null);

    [Fact]
    public void Generate_SatisfiesPolicy() => Assert.Null(PasswordHasher.Validate(PasswordHasher.Generate()));
}

public class SessionStoreTests
{
    private DateTime _now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
    private SessionStore Store() => new(() => TimeSpan.FromMinutes(30), () => _now);
    private static AdminUser User(int id, UserRole role = UserRole.Admin) => new() { Id = id, Login = "u" + id, Role = role };

    [Fact]
    public void Session_SlidingExpiry()
    {
        var store = Store();
        var s = store.Create(User(1));
        Assert.Equal(43, s.Token.Length);                       // 256 біт у base64url
        _now = _now.AddMinutes(20);
        Assert.NotNull(store.Get(s.Token));                      // продовжено до +30 хв від цього моменту
        _now = _now.AddMinutes(25);
        Assert.NotNull(store.Get(s.Token));
        _now = _now.AddMinutes(31);
        Assert.Null(store.Get(s.Token));                         // минуло більше 30 хв без дій
        Assert.Null(store.Get("підроблений"));
    }

    [Fact]
    public void RemoveUser_EndsAllHisSessions()
    {
        var store = Store();
        var a1 = store.Create(User(1));
        var a2 = store.Create(User(1));
        var b = store.Create(User(2));
        store.RemoveUser(1);
        Assert.Null(store.Get(a1.Token));
        Assert.Null(store.Get(a2.Token));
        Assert.NotNull(store.Get(b.Token));
    }

    [Fact]
    public void Lockout_AfterFiveFailures_ForOneMinute()
    {
        var store = Store();
        for (int i = 0; i < 4; i++) store.RegisterFailure("1.2.3.4");
        Assert.False(store.IsLockedOut("1.2.3.4"));
        store.RegisterFailure("1.2.3.4");
        Assert.True(store.IsLockedOut("1.2.3.4"));
        Assert.False(store.IsLockedOut("5.6.7.8"));             // інші адреси не страждають
        _now = _now.AddMinutes(1.5);
        Assert.False(store.IsLockedOut("1.2.3.4"));
    }
}

public class IpMatcherTests
{
    [Theory]
    [InlineData("10.0.0.5", "10.0.0.5", true)]
    [InlineData("10.0.0.5", "10.0.0.6", false)]
    [InlineData("192.168.1.0/24", "192.168.1.200", true)]
    [InlineData("192.168.1.0/24", "192.168.2.1", false)]
    [InlineData("172.16.0.0/12", "172.31.255.255", true)]
    [InlineData("172.16.0.0/12", "172.32.0.1", false)]
    [InlineData("0.0.0.0/0", "8.8.8.8", true)]
    [InlineData("*", "::1", true)]
    [InlineData("::1", "::1", true)]
    [InlineData("2001:db8::/32", "2001:db8:1::5", true)]
    [InlineData("127.0.0.1", "::ffff:127.0.0.1", true)]      // IPv4, відображена в IPv6
    [InlineData("10.0.0.0/8", "::1", false)]                 // різні сімейства адрес
    [InlineData("bad", "10.0.0.1", false)]
    public void Matches(string pattern, string ip, bool expected) => Assert.Equal(expected, IpMatcher.Matches(pattern, ip));

    [Theory]
    [InlineData("10.0.0.0/33", false)]
    [InlineData("10.0.0.1/8", true)]
    [InlineData("abc", false)]
    [InlineData("*", true)]
    public void IsValidPattern(string p, bool ok) => Assert.Equal(ok, IpMatcher.IsValidPattern(p));
}

public class RateLimiterTests
{
    [Fact]
    public void TokenBucket_BurstThenRefill()
    {
        var now = DateTime.UtcNow;
        var limiter = new RateLimiter(() => (60, 3), () => now);      // 1 запит/с, сплеск 3
        Assert.True(limiter.TryAcquire("a", out _));
        Assert.True(limiter.TryAcquire("a", out _));
        Assert.True(limiter.TryAcquire("a", out _));
        Assert.False(limiter.TryAcquire("a", out var retry));
        Assert.Equal(1, retry);
        Assert.True(limiter.TryAcquire("b", out _));                  // у кожної адреси своє відро
        now = now.AddSeconds(1.01);
        Assert.True(limiter.TryAcquire("a", out _));                  // за секунду з'явився жетон
        Assert.False(limiter.TryAcquire("a", out _));
    }

    [Fact]
    public void ZeroLimit_MeansUnlimited()
    {
        var limiter = new RateLimiter(() => (0, 1));
        Assert.All(Enumerable.Range(0, 1000), _ => Assert.True(limiter.TryAcquire("a", out _)));
    }
}

public class RangeTests
{
    private static HttpRequest Req(string range, string? ifRange = null) =>
        HttpRequestParser.Parse($"GET /f HTTP/1.1\r\nHost: h\r\nRange: {range}\r\n" + (ifRange is null ? "" : $"If-Range: {ifRange}\r\n") + "\r\n");

    [Theory]
    [InlineData("bytes=0-3", 0, 3)]
    [InlineData("bytes=4-", 4, 9)]
    [InlineData("bytes=-3", 7, 9)]
    [InlineData("bytes=8-100", 8, 9)]                         // кінець обрізається до розміру файлу
    [InlineData("bytes=10-12", -1, -1)]                       // поза файлом → 416
    public void RangeOf_Parses(string header, long start, long end) =>
        Assert.Equal((start, end), ResponseDirector.RangeOf(Req(header), "\"e\"", 10));

    [Theory]
    [InlineData("bytes=0-1,4-5")]                             // кілька діапазонів – файл цілком
    [InlineData("items=0-1")]
    [InlineData("bytes=5-2")]
    public void RangeOf_Ignored(string header) => Assert.Null(ResponseDirector.RangeOf(Req(header), "\"e\"", 10));

    [Fact]
    public void File_Returns206_416_OrFullOnIfRangeMismatch()
    {
        var data = Encoding.ASCII.GetBytes("0123456789");
        var etag = HttpResponseBuilder.ETagOf(data);
        var d = ResponseDirector.Default;

        var part = d.File(data, "text/plain", DateTime.UtcNow, Req("bytes=2-5"));
        Assert.Equal(206, part.StatusCode);
        Assert.Equal("2345", Encoding.ASCII.GetString(part.Body));
        Assert.Equal("bytes 2-5/10", part.Headers["Content-Range"]);

        var bad = d.File(data, "text/plain", DateTime.UtcNow, Req("bytes=50-"));
        Assert.Equal(416, bad.StatusCode);
        Assert.Equal("bytes */10", bad.Headers["Content-Range"]);

        Assert.Equal(206, d.File(data, "text/plain", DateTime.UtcNow, Req("bytes=0-0", etag)).StatusCode);
        var changed = d.File(data, "text/plain", DateTime.UtcNow, Req("bytes=0-0", "\"old\""));
        Assert.Equal(200, changed.StatusCode);                  // файл змінився – віддаємо цілком
        Assert.Equal("bytes", changed.Headers["Accept-Ranges"]);
    }
}

public class ChainAndStrategyTests
{
    /// <summary>Тестова ланка: запам'ятовує, що до неї дійшов запит.</summary>
    private sealed class Probe : RequestFilter
    {
        public int Calls;
        public override string Name => "probe";
        public override RouteResult Handle(HttpRequest request)
        {
            Calls++;
            return new(ResponseDirector.Default.Text("ok"), Name, null);
        }
    }

    private sealed class FakeRules(params AccessRule[] rules) : Core.Repositories.IAccessRuleRepository
    {
        public IReadOnlyList<AccessRule> GetOrdered() => rules.OrderBy(r => r.Priority).ToList();
        public AccessRule? GetById(int id) => null;
        public IReadOnlyList<AccessRule> GetAll() => rules;
        public int Add(AccessRule e) => 0;
        public bool Update(AccessRule e) => false;
        public bool Delete(int id) => false;
    }

    private static HttpRequest From(string ip) => HttpRequestParser.Parse("GET / HTTP/1.1\r\nHost: h\r\n\r\n", ip);

    [Fact]
    public void DenyingLink_StopsTheChain()
    {
        var probe = new Probe();
        var access = new IpAccessFilter(new FakeRules(
            new AccessRule { Id = 1, Pattern = "10.0.0.0/8", Action = AccessAction.Allow, Priority = 10 },
            new AccessRule { Id = 2, Pattern = "*", Action = AccessAction.Deny, Priority = 1000 }));
        access.SetNext(probe);

        Assert.Equal(200, access.Handle(From("10.1.2.3")).Response.StatusCode);    // дозволено – далі по ланцюжку
        Assert.Equal(1, probe.Calls);
        var denied = access.Handle(From("8.8.8.8"));
        Assert.Equal(403, denied.Response.StatusCode);
        Assert.Equal("access", denied.Handler);
        Assert.Equal(1, probe.Calls);                                              // наступна ланка не викликалась
    }

    [Fact]
    public void RateLimitLink_Answers429_WithRetryAfter()
    {
        var probe = new Probe();
        var rate = new RateLimitFilter(new RateLimiter(() => (60, 1)));
        rate.SetNext(probe);
        Assert.Equal(200, rate.Handle(From("1.1.1.1")).Response.StatusCode);
        var r = rate.Handle(From("1.1.1.1")).Response;
        Assert.Equal(429, r.StatusCode);
        Assert.Equal("1", r.Headers["Retry-After"]);
    }

    [Fact]
    public void Factory_BuildsChain_InOrder()
    {
        var db = new SqliteDatabase($"Data Source=chain{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        using var keep = db.Open();
        db.EnsureCreated();
        var server = ServerFactory.Create(SqliteServices.Create(db));
        Assert.Equal(["access", "rate-limit", "auth", "state"], server.Pipeline.Chain());
        Assert.Same(server.Pipeline, server.Host.Pipeline);
    }

    [Fact]
    public void Strategy_ChosenByMode()
    {
        Assert.IsType<ThreadPerConnectionStrategy>(ConnectionStrategies.For(ProcessingMode.ThreadPerConnection));
        Assert.IsType<AsyncTaskStrategy>(ConnectionStrategies.For(ProcessingMode.AsyncEvent));
        var done = new ManualResetEventSlim();
        int threadId = -1;
        new ThreadPerConnectionStrategy().Run(() => { threadId = Environment.CurrentManagedThreadId; done.Set(); return Task.CompletedTask; });
        Assert.True(done.Wait(2000));
        Assert.NotEqual(Environment.CurrentManagedThreadId, threadId);
    }

    [Fact]
    public void Migration_AddsMissingColumn_ToOldDatabase()
    {
        var file = Path.Combine(Path.GetTempPath(), $"old_{Guid.NewGuid():N}.db");
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE sites (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, host_name TEXT NOT NULL UNIQUE, " +
                              "root_path TEXT NOT NULL, default_document TEXT NOT NULL DEFAULT 'index.chtml', is_enabled INTEGER NOT NULL DEFAULT 1, " +
                              "created_at TEXT NOT NULL); INSERT INTO sites(name, host_name, root_path, created_at) VALUES ('old', '*', 'www', '2025-12-01T00:00:00.000Z');";
            cmd.ExecuteNonQuery();
        }
        var db = new SqliteDatabase(file);
        db.EnsureCreated();
        var site = new SqliteSiteRepository(db).GetAll().Single();      // стара БД читається після міграції
        Assert.Equal("old", site.Name);
        Assert.False(site.AllowDirectoryListing);
        Assert.Equal(0, new SqliteUserRepository(db).Count());
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}

// ======================================================================== наскрізні тести курсової
public sealed class CourseworkEndToEndTests : IAsyncLifetime
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"kp_{Guid.NewGuid():N}.db");
    private readonly string _root = Directory.CreateTempSubdirectory("kpwww").FullName;
    private ServerServices _services = null!;
    private ServerInstance _server = null!;
    private HttpClient _http = null!;
    private int Port => _server.Host.Port;

    public Task InitializeAsync()
    {
        var db = new SqliteDatabase(_db);
        db.EnsureCreated();
        _services = SqliteServices.Create(db);
        _services.Settings.Port = ServerEndToEndTests.FreePort();
        File.WriteAllText(Path.Combine(_root, "index.html"), "<p>home</p>");
        File.WriteAllText(Path.Combine(_root, "data.txt"), "0123456789");
        Directory.CreateDirectory(Path.Combine(_root, "files", "docs"));
        File.WriteAllText(Path.Combine(_root, "files", "a b.txt"), "x");
        Directory.CreateDirectory(Path.Combine(_root, "errors"));
        File.WriteAllText(Path.Combine(_root, "errors", "404.html"), "<h1>Свою сторінку не знайдено</h1>");
        _services.Sites.Add(new Site { Name = "KP", HostName = "*", RootPath = _root, DefaultDocument = "index.html" });
        _server = ServerFactory.Create(_services, logFlushInterval: TimeSpan.FromMilliseconds(50));
        _server.Host.Start();
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { BaseAddress = new Uri($"http://127.0.0.1:{Port}") };
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _server.Host.StopAsync();
        _server.Mediator.Logger.Dispose();
        _http.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    // ---------------------------------------------------------------- допоміжне
    private async Task<string> Raw(string requests, bool waitClose = true)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, Port);
        var s = tcp.GetStream();
        await s.WriteAsync(Encoding.ASCII.GetBytes(requests));
        if (!waitClose) { await Task.Delay(300); var buf = new byte[65536]; int n = s.Read(buf); return Encoding.UTF8.GetString(buf, 0, n); }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await new StreamReader(s).ReadToEndAsync(cts.Token);
    }

    private static int Count(string text, string what) => (text.Length - text.Replace(what, "").Length) / what.Length;

    private AdminUser AddUser(string login, string password, UserRole role)
    {
        var u = new AdminUser { Login = login, PasswordHash = PasswordHasher.Hash(password), Role = role };
        _services.Users.Add(u);
        return u;
    }

    private async Task<HttpResponseMessage> Post(string url, Dictionary<string, string> form, string? cookie = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        if (cookie is not null) req.Headers.Add("Cookie", cookie);
        return await _http.SendAsync(req);
    }

    private async Task<HttpResponseMessage> Get(string url, string? cookie = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (cookie is not null) req.Headers.Add("Cookie", cookie);
        return await _http.SendAsync(req);
    }

    private async Task<string> LoginCookie(string login, string password)
    {
        var r = await Post("/admin/login", new() { ["login"] = login, ["password"] = password, ["return"] = "/admin" });
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
        var set = r.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("HttpOnly", set);
        Assert.Contains("SameSite=Strict", set);
        return set.Split(';')[0];
    }

    // ---------------------------------------------------------------- keep-alive
    [Fact]
    public async Task KeepAlive_PipelinedRequests_OnOneConnection()
    {
        var two = "GET /data.txt HTTP/1.1\r\nHost: h\r\n\r\nGET /index.html HTTP/1.1\r\nHost: h\r\nConnection: close\r\n\r\n";
        var answer = await Raw(two);
        Assert.Equal(2, Count(answer, "HTTP/1.1 200 OK"));
        Assert.Contains("Connection: keep-alive", answer);
        Assert.Contains("Keep-Alive: timeout=5, max=99", answer);
        Assert.Contains("0123456789", answer);
        Assert.Contains("<p>home</p>", answer);
        Assert.EndsWith("<p>home</p>", answer);                  // після Connection: close сервер закрив з'єднання
        Assert.Equal(1, _server.Mediator.Statistics.Connections);
    }

    [Fact]
    public async Task KeepAlive_Http10_And_MaxRequests()
    {
        var http10 = await Raw("GET /data.txt HTTP/1.0\r\n\r\n");          // HTTP/1.0 без keep-alive – одразу закрити
        Assert.Contains("Connection: close", http10);

        _services.Settings.KeepAliveMaxRequests = 2;
        var three = string.Concat(Enumerable.Repeat("GET /data.txt HTTP/1.1\r\nHost: h\r\n\r\n", 3));
        var answer = await Raw(three);
        Assert.Equal(2, Count(answer, "HTTP/1.1 200 OK"));      // третій запит уже не обслуговується
        Assert.Contains("Connection: close", answer);
    }

    [Fact]
    public async Task KeepAlive_IdleConnection_IsClosedByTimeout()
    {
        _services.Settings.KeepAliveTimeoutMs = 300;
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, Port);
        var s = tcp.GetStream();
        await s.WriteAsync("GET /data.txt HTTP/1.1\r\nHost: h\r\n\r\n"u8.ToArray());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var text = await new StreamReader(s).ReadToEndAsync(cts.Token);   // завершується, бо сервер закрив з'єднання
        Assert.Contains("200 OK", text);
        Assert.DoesNotContain("408", text);                              // простій – не помилка клієнта
    }

    // ---------------------------------------------------------------- Range, перелік каталогу, сторінки помилок
    [Fact]
    public async Task Range_PartialContent()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/data.txt");
        req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(3, 5);
        var r = await _http.SendAsync(req);
        Assert.Equal(HttpStatusCode.PartialContent, r.StatusCode);
        Assert.Equal("345", await r.Content.ReadAsStringAsync());
        Assert.Equal("bytes 3-5/10", r.Content.Headers.ContentRange!.ToString());
    }

    [Fact]
    public async Task DirectoryListing_OnlyWhenEnabled()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/files/")).StatusCode);
        var site = _services.Sites.GetAll().Single();
        site.AllowDirectoryListing = true;
        _services.Sites.Update(site);
        var html = await _http.GetStringAsync("/files/");
        Assert.Contains("href=\"/files/docs/\"", html);
        Assert.Contains("href=\"/files/a%20b.txt\"", html);
        Assert.Contains("a b.txt", html);
    }

    [Fact]
    public async Task CustomErrorPage_FromSite()
    {
        var r = await _http.GetAsync("/nope");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Contains("Свою сторінку не знайдено", await r.Content.ReadAsStringAsync());
    }

    // ---------------------------------------------------------------- автентифікація і ролі
    [Fact]
    public async Task FirstRun_PanelOpen_UntilAdminCreated()
    {
        var open = await _http.GetStringAsync("/admin");
        Assert.Contains("Користувачів ще немає", open);
        var create = await Post("/admin/users/save", new() { ["login"] = "root", ["password"] = "rootpass1", ["role"] = "Viewer" });
        Assert.Equal(HttpStatusCode.SeeOther, create.StatusCode);
        Assert.Contains("MHS_SESSION=", create.Headers.GetValues("Set-Cookie").Single());   // одразу вхід
        Assert.Equal(UserRole.Admin, _services.Users.FindByLogin("root")!.Role);           // перший – завжди адміністратор
        Assert.Equal(HttpStatusCode.Found, (await Get("/admin")).StatusCode);               // анонімно вже не можна
    }

    [Fact]
    public async Task Login_Session_Roles_Logout()
    {
        AddUser("admin", "adminpass1", UserRole.Admin);
        AddUser("guest", "guestpass1", UserRole.Viewer);

        var anon = await Get("/admin/log?status=404");
        Assert.Equal(HttpStatusCode.Found, anon.StatusCode);
        Assert.Equal("/admin/login?return=%2Fadmin%2Flog%3Fstatus%3D404", anon.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await Get("/admin/login")).StatusCode);

        var wrong = await Post("/admin/login", new() { ["login"] = "admin", ["password"] = "nope" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Contains("Неправильний логін або пароль", await wrong.Content.ReadAsStringAsync());

        var admin = await LoginCookie("admin", "adminpass1");
        var dash = await (await Get("/admin", admin)).Content.ReadAsStringAsync();
        Assert.Contains("admin (адміністратор)", dash);
        Assert.NotNull(_services.Users.FindByLogin("admin")!.LastLoginAt);

        var guest = await LoginCookie("guest", "guestpass1");
        Assert.Equal(HttpStatusCode.OK, (await Get("/admin/stats", guest)).StatusCode);              // перегляд дозволено
        Assert.Equal(HttpStatusCode.Forbidden, (await Get("/admin/users", guest)).StatusCode);       // користувачі – лише адмін
        var change = await Post("/admin/sites/delete", new() { ["id"] = "1" }, guest);
        Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode);                                  // зміни – лише адмін
        Assert.Single(_services.Sites.GetAll());

        var logout = await Post("/admin/logout", new(), admin);
        Assert.Contains("Max-Age=0", logout.Headers.GetValues("Set-Cookie").Single());
        Assert.Equal(HttpStatusCode.Found, (await Get("/admin", admin)).StatusCode);                // сесію завершено
        await Task.Delay(100);
        Assert.Contains(_server.Mediator.Journal.Recent(20), e => e.Kind == "користувачі" && e.Text.Contains("невдала"));
    }

    [Fact]
    public async Task BruteForce_IsLockedOut()
    {
        AddUser("admin", "adminpass1", UserRole.Admin);
        for (int i = 0; i < SessionStore.MaxFailures; i++)
            await Post("/admin/login", new() { ["login"] = "admin", ["password"] = "guess" + i });
        var locked = await Post("/admin/login", new() { ["login"] = "admin", ["password"] = "adminpass1" });
        Assert.Equal((HttpStatusCode)429, locked.StatusCode);               // навіть правильний пароль – після блокування
    }

    [Fact]
    public async Task ChangeOwnPassword_And_LastAdminProtected()
    {
        var me = AddUser("admin", "adminpass1", UserRole.Admin);
        var cookie = await LoginCookie("admin", "adminpass1");
        var bad = await Post("/admin/account", new() { ["old_password"] = "x", ["new_password"] = "newpass12", ["confirm"] = "newpass12" }, cookie);
        Assert.Contains("err=1", bad.Headers.Location!.ToString());
        var ok = await Post("/admin/account", new() { ["old_password"] = "adminpass1", ["new_password"] = "newpass12", ["confirm"] = "newpass12" }, cookie);
        Assert.DoesNotContain("err=1", ok.Headers.Location!.ToString());
        Assert.True(PasswordHasher.Verify("newpass12", _services.Users.GetById(me.Id)!.PasswordHash));

        var self = await Post("/admin/users/delete", new() { ["id"] = me.Id.ToString() }, cookie);
        Assert.Contains("err=1", self.Headers.Location!.ToString());
        Assert.NotNull(_services.Users.GetById(me.Id));
    }

    // ---------------------------------------------------------------- IP-правила, ліміт частоти, CSV
    [Fact]
    public async Task IpDenyRule_Returns403_AndIsJournaled()
    {
        var rule = new AccessRule { Pattern = "127.0.0.0/8", Action = AccessAction.Deny, Comment = "тест" };
        _services.AccessRules.Add(rule);
        _server.Mediator.Notify(this, new AccessRulesChanged("тест"));       // скидання кешу ланки через посередника
        var r = await _http.GetAsync("/data.txt");
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Contains(_server.Mediator.Journal.Recent(5), e => e.Kind == "захист" && e.Text.Contains("127.0.0.1"));
        Assert.Equal(1, _server.Mediator.Statistics.BlockedCount);
    }

    [Fact]
    public async Task AdminRefuses_RuleThatLocksOutItself()
    {
        var r = await Post("/admin/access/save", new() { ["pattern"] = "127.0.0.1", ["action"] = "Deny", ["priority"] = "1" });
        Assert.Contains("err=1", r.Headers.Location!.ToString());
        Assert.Empty(_services.AccessRules.GetAll());
        var ok = await Post("/admin/access/save", new() { ["pattern"] = "203.0.113.0/24", ["action"] = "Deny", ["priority"] = "5" });
        Assert.DoesNotContain("err=1", ok.Headers.Location!.ToString());
        Assert.Single(_services.AccessRules.GetAll());
        var page = await _http.GetStringAsync("/admin/access");
        Assert.Contains("access → rate-limit → auth → state", page);
    }

    [Fact]
    public async Task RateLimit_Answers429()
    {
        _services.Settings.RateLimitPerMinute = 60;
        _services.Settings.RateLimitBurst = 3;
        var codes = new List<HttpStatusCode>();
        for (int i = 0; i < 5; i++) codes.Add((await _http.GetAsync("/data.txt")).StatusCode);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, (HttpStatusCode)429, (HttpStatusCode)429], codes);
        var r = await _http.GetAsync("/data.txt");
        Assert.True(r.Headers.RetryAfter!.Delta!.Value.TotalSeconds >= 1);
    }

    [Fact]
    public async Task Log_ExportsCsv()
    {
        await _http.GetAsync("/data.txt?x=1,2");
        await _http.GetAsync("/nope");
        await Task.Delay(150);
        var r = await _http.GetAsync("/admin/log.csv?hide_admin=1");
        Assert.Equal("text/csv", r.Content.Headers.ContentType!.MediaType);
        Assert.Contains("attachment", r.Content.Headers.ContentDisposition!.ToString());
        var lines = (await r.Content.ReadAsStringAsync()).TrimEnd().Split("\r\n");
        Assert.Equal("timestamp,site_id,method,path,query,status,bytes,duration_ms,client,user_agent,handler", lines[0].TrimStart('﻿'));
        Assert.Equal(3, lines.Length);
        Assert.Contains(lines, l => l.Contains("/data.txt,\"x=1,2\",200"));      // кома в значенні – у лапках
        Assert.Contains(lines, l => l.Contains(",404,"));
    }
}
