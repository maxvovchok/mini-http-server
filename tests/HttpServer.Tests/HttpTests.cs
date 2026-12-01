using System.Net;
using System.Net.Sockets;
using System.Text;
using HttpServer.Core.Admin;
using HttpServer.Core.Domain;
using HttpServer.Core.Http;
using HttpServer.Core.Server;
using HttpServer.Data;

namespace HttpServer.Tests;

public class ParserTests
{
    [Fact]
    public void Parse_StartLine_Headers_Query()
    {
        var r = HttpRequestParser.Parse("GET /a%20b/c.html?x=1&name=%D0%9C%D0%B0%D0%BA%D1%81 HTTP/1.1\r\nHost: localhost:8080\r\nUser-Agent: test\r\n\r\n");
        Assert.Equal("GET", r.Method);
        Assert.Equal("/a b/c.html", r.Path);
        Assert.Equal("1", r.Query["x"]);
        Assert.Equal("Макс", r.Query["name"]);
        Assert.Equal("localhost:8080", r.Host);
        Assert.Equal("test", r.Headers["user-agent"]);   // заголовки нечутливі до регістру
    }

    [Fact]
    public void Parse_FormBody()
    {
        var r = HttpRequestParser.Parse("POST /admin/sites/save HTTP/1.1\r\nHost: h\r\nContent-Type: application/x-www-form-urlencoded\r\n" +
                                        "Content-Length: 25\r\n\r\nname=My+site&host_name=%2A");
        Assert.Equal("My site", r.Form["name"]);
        Assert.Equal("*", r.Param("host_name"));
    }

    [Theory]
    [InlineData("GET / HTTP/1.1\r\n\r\n", 400)]                 // немає Host
    [InlineData("BREW /pot HTTP/1.1\r\nHost: h\r\n\r\n", 501)]  // невідомий метод
    [InlineData("GET / HTTP/2.0\r\nHost: h\r\n\r\n", 505)]
    [InlineData("GET /\r\nHost: h\r\n\r\n", 400)]
    public void Parse_Invalid(string raw, int code) =>
        Assert.Equal(code, Assert.Throws<HttpParseException>(() => HttpRequestParser.Parse(raw)).StatusCode);

    [Fact]
    public async Task ReadAsync_BodySplitAcrossReads()
    {
        var raw = Encoding.ASCII.GetBytes("POST /x HTTP/1.1\r\nHost: h\r\nContent-Length: 10\r\n\r\n0123456789");
        var r = await HttpRequestParser.ReadAsync(new TrickleStream(raw, 3), "1.2.3.4", CancellationToken.None);
        Assert.Equal("0123456789", r!.BodyText);
        Assert.Equal("1.2.3.4", r.RemoteAddress);
    }

    /// <summary>Потік, що віддає дані маленькими порціями (як повільна мережа).</summary>
    private sealed class TrickleStream(byte[] data, int chunk) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(chunk, buffer.Length)], ct);
    }
}

public class StaticFilesTests
{
    [Fact]
    public void Resolve_DefaultDocument_And_Traversal()
    {
        var root = Directory.CreateTempSubdirectory("site").FullName;
        File.WriteAllText(Path.Combine(root, "index.chtml"), "x");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        var site = new Site { RootPath = root, DefaultDocument = "index.chtml" };

        Assert.Equal(StaticFiles.Kind.Found, StaticFiles.Resolve(site, "/").Kind);
        Assert.Equal(StaticFiles.Kind.NotFound, StaticFiles.Resolve(site, "/sub/").Kind);
        Assert.Equal(StaticFiles.Kind.NotFound, StaticFiles.Resolve(site, "/nope.txt").Kind);
        Assert.Equal(StaticFiles.Kind.Forbidden, StaticFiles.Resolve(site, "/../../etc/passwd").Kind);
    }
}

/// <summary>Наскрізні тести: справжній сервер на вільному порту, запити через HttpClient і сирий TCP.</summary>
public sealed class ServerEndToEndTests : IAsyncLifetime
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"e2e_{Guid.NewGuid():N}.db");
    private readonly string _root = Directory.CreateTempSubdirectory("www").FullName;
    private ServerServices _services = null!;
    private HttpServerHost _host = null!;
    private HttpClient _http = null!;
    public int Port => _host.Port;

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public async Task InitializeAsync() => await Start(ProcessingMode.AsyncEvent);

    private Task Start(ProcessingMode mode)
    {
        var db = new SqliteDatabase(_db);
        db.EnsureCreated();
        _services = new ServerServices(new SqliteSiteRepository(db), new SqliteRedirectRuleRepository(db),
            new SqliteRequestLogRepository(db), new SqlitePeerRepository(db), new SqliteSettingsRepository(db));
        _services.Settings.Port = FreePort();
        _services.Settings.Mode = mode;
        File.WriteAllText(Path.Combine(_root, "index.chtml"), "<p>@Request.Method @Request.Path @Query.q</p>");
        File.WriteAllText(Path.Combine(_root, "a.css"), "body{}");
        if (_services.Sites.GetAll().Count == 0)
        {
            var site = new Site { Name = "T", HostName = "*", RootPath = _root };
            _services.Sites.Add(site);
            _services.Redirects.Add(new RedirectRule { SiteId = site.Id, FromPath = "/old", ToUrl = "/a.css", StatusCode = 301 });
        }
        var admin = new AdminController(_services);
        _host = new HttpServerHost(_services, new RequestRouter(_services, admin));
        admin.Host = _host;
        _host.Start();
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { BaseAddress = new Uri($"http://127.0.0.1:{_host.Port}") };
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _host.StopAsync();
        _http.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task Chtml_Static_Redirect_NotFound()
    {
        var page = await _http.GetAsync("/?q=hello");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("<p>GET / hello</p>", await page.Content.ReadAsStringAsync());

        var css = await _http.GetAsync("/a.css");
        Assert.Equal("text/css; charset=utf-8", css.Content.Headers.ContentType!.ToString());

        var redirect = await _http.GetAsync("/old");
        Assert.Equal(HttpStatusCode.MovedPermanently, redirect.StatusCode);
        Assert.Equal("/a.css", redirect.Headers.Location!.ToString());

        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/missing")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _http.PostAsync("/", new StringContent("x"))).StatusCode);
    }

    [Fact]
    public async Task BadRequest_OverRawTcp()
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, _host.Port);
        var s = tcp.GetStream();
        await s.WriteAsync("GARBAGE\r\n\r\n"u8.ToArray());
        var answer = await new StreamReader(s).ReadToEndAsync();
        Assert.StartsWith("HTTP/1.1 400 Bad Request", answer);
    }

    [Fact]
    public async Task AdminForm_SavesSite_ToDatabase_AndShowsIt()
    {
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = "0", ["name"] = "Блог", ["host_name"] = "blog.local", ["root_path"] = _root,
            ["default_document"] = "index.chtml", ["is_enabled"] = "1",
        });
        var post = await _http.PostAsync("/admin/sites/save", form);
        Assert.Equal(HttpStatusCode.SeeOther, post.StatusCode);                       // PRG
        Assert.NotNull(_services.Sites.FindByHost("blog.local"));                     // збережено в БД
        var list = await _http.GetStringAsync(post.Headers.Location!.ToString());
        Assert.Contains("blog.local", list);                                          // вибрано з БД і показано
        Assert.Contains("збережено", list);
    }

    [Fact]
    public async Task Requests_AreLogged_AndFiltered()
    {
        await _http.GetAsync("/missing-1");
        await _http.GetAsync("/a.css");
        await Task.Delay(100);
        var html = await _http.GetStringAsync("/admin/log?status=404&path=missing-1");
        Assert.Contains("/missing-1", html);
        Assert.Contains("Знайдено записів: <b>1</b>", html);
    }

    [Fact]
    public async Task ThreadPerConnectionMode_HandlesParallelRequests()
    {
        await _host.StopAsync();
        await Start(ProcessingMode.ThreadPerConnection);
        var tasks = Enumerable.Range(0, 30).Select(i => _http.GetAsync($"/?q={i}"));
        var responses = await Task.WhenAll(tasks);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }
}
