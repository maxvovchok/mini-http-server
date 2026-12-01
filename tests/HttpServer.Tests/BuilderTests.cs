using System.IO.Compression;
using System.Net;
using System.Text;
using HttpServer.Core.Http;
using HttpServer.Core.Http.Building;

namespace HttpServer.Tests;

/// <summary>ЛР5: шаблон Builder – побудова HTTP-відповідей.</summary>
public class BuilderTests
{
    private static readonly ResponseDirector D = ResponseDirector.Default;

    [Fact]
    public void Builder_StepByStep()
    {
        var r = new HttpResponseBuilder().Status(201).ContentType("text/plain").Header("X-Id", "7").Body("готово").Build();
        Assert.Equal(201, r.StatusCode);
        Assert.Equal("Created", r.ReasonPhrase);
        Assert.Equal("7", r.Headers["X-Id"]);
        Assert.Equal("готово", Encoding.UTF8.GetString(r.Body));
    }

    [Fact]
    public void Build_ValidatesConsistency()
    {
        Assert.Throws<InvalidOperationException>(() => new HttpResponseBuilder().Status(301).Build());   // немає Location
        Assert.Throws<ArgumentOutOfRangeException>(() => new HttpResponseBuilder().Status(42));
        Assert.Throws<ArgumentException>(() => new HttpResponseBuilder().Header("X", "a\r\nSet-Cookie: x"));
        var noBody = new HttpResponseBuilder().Status(304).Body("ignored").Build();
        Assert.Empty(noBody.Body);                                                                    // 304 – без тіла
    }

    [Fact]
    public void Builder_IsReusable_AfterBuild()
    {
        var b = new HttpResponseBuilder();
        var first = b.Status(404).Header("X-A", "1").Body("a").Build();
        var second = b.Body("b").Build();
        Assert.Equal(404, first.StatusCode);
        Assert.Equal(200, second.StatusCode);
        Assert.False(second.Headers.ContainsKey("X-A"));
    }

    [Fact]
    public void Gzip_OnlyForTextAndWhenAccepted()
    {
        var big = new string('a', 5000);
        var gz = new HttpResponseBuilder().ContentType("text/html").Body(big).CompressFor("gzip, deflate, br").Build();
        Assert.Equal("gzip", gz.Headers["Content-Encoding"]);
        Assert.True(gz.Body.Length < 200);
        using var unz = new GZipStream(new MemoryStream(gz.Body), CompressionMode.Decompress);
        Assert.Equal(big, new StreamReader(unz).ReadToEnd());

        var png = new HttpResponseBuilder().ContentType("image/png").Body(new byte[5000]).CompressFor("gzip").Build();
        Assert.False(png.Headers.ContainsKey("Content-Encoding"));
        var notAccepted = new HttpResponseBuilder().ContentType("text/html").Body(big).CompressFor("identity").Build();
        Assert.False(notAccepted.Headers.ContainsKey("Content-Encoding"));
    }

    [Fact]
    public void Director_File_ConditionalGet()
    {
        var data = "body{}"u8.ToArray();
        var modified = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        var full = D.File(data, "text/css", modified);
        Assert.Equal(200, full.StatusCode);
        var etag = full.Headers["ETag"];
        Assert.Equal("Sun, 01 Nov 2026 10:00:00 GMT", full.Headers["Last-Modified"]);
        Assert.StartsWith("public, max-age=", full.Headers["Cache-Control"]);

        var byEtag = HttpRequestParser.Parse($"GET /a.css HTTP/1.1\r\nHost: h\r\nIf-None-Match: {etag}\r\n\r\n");
        Assert.Equal(304, D.File(data, "text/css", modified, byEtag).StatusCode);
        var byDate = HttpRequestParser.Parse("GET /a.css HTTP/1.1\r\nHost: h\r\nIf-Modified-Since: Sun, 01 Nov 2026 10:00:00 GMT\r\n\r\n");
        Assert.Equal(304, D.File(data, "text/css", modified, byDate).StatusCode);
        var older = HttpRequestParser.Parse("GET /a.css HTTP/1.1\r\nHost: h\r\nIf-Modified-Since: Sat, 31 Oct 2026 10:00:00 GMT\r\n\r\n");
        Assert.Equal(200, D.File(data, "text/css", modified, older).StatusCode);
    }

    [Fact]
    public void Director_TypicalResponses()
    {
        var redirect = D.Redirect("/new?a=1&b=2", 301);
        Assert.Equal("/new?a=1&b=2", redirect.Headers["Location"]);
        Assert.Contains("&amp;", Encoding.UTF8.GetString(redirect.Body));
        Assert.Equal("GET, HEAD", D.MethodNotAllowed("GET", "HEAD").Headers["Allow"]);
        var busy = D.ServiceUnavailable("обслуговування", 60);
        Assert.Equal((503, "60"), (busy.StatusCode, busy.Headers["Retry-After"]));
        Assert.Equal("no-store", D.Html("<p>x</p>").Headers["Cache-Control"]);
    }

    [Fact]
    public async Task Server_Returns304_ForRepeatedStaticRequest()
    {
        var e2e = new ServerEndToEndTests();
        await e2e.InitializeAsync();
        try
        {
            var port = e2e.Port;
            using var http = new HttpClient();
            var first = await http.GetAsync($"http://127.0.0.1:{port}/a.css");
            var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/a.css");
            req.Headers.TryAddWithoutValidation("If-None-Match", first.Headers.ETag!.Tag);
            var second = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
        }
        finally { await e2e.DisposeAsync(); }
    }
}
