using System.Text;
using HttpServer.Core.Chtml;
using HttpServer.Core.Domain;
using HttpServer.Core.Http;
using HttpServer.Core.Server;
using HttpServer.Data;

namespace HttpServer.Tests;

/// <summary>ЛР8: шаблон Composite – дерево chtml-сторінки.</summary>
public class CompositeTests
{
    private static string Render(string tpl, Dictionary<string, object?>? vars = null, Dictionary<string, string>? partials = null)
    {
        var tree = ChtmlParser.Parse(tpl);
        var ctx = new RenderContext(vars ?? new(), (name, line) =>
            partials is not null && partials.TryGetValue(name, out var p) ? ChtmlParser.Parse(p, name) : throw new ChtmlException("нема " + name, line));
        var sb = new StringBuilder();
        tree.Render(ctx, sb);
        return sb.ToString();
    }

    [Fact]
    public void Tree_IsBuiltFromLeavesAndComposites()
    {
        var doc = ChtmlParser.Parse("<ul>@foreach (var x in Items) {<li>@x</li>}</ul>@if (Ok) {так} else {ні}", "t");
        Assert.Collection(doc.Children,
            n => Assert.IsType<TextNode>(n),
            n => Assert.Equal(3, Assert.IsType<ForEachNode>(n).Children.Count),   // <li>, @x, </li>
            n => Assert.IsType<TextNode>(n),
            n => Assert.IsType<IfNode>(n));
        Assert.Equal(12, doc.Count());       // документ + 3 тексти + foreach(1+3) + if(1 + then(1+1) + else(1+1))
        var dump = new StringBuilder();
        doc.Dump(dump, 0);
        Assert.Contains("ForEach (x in Items)", dump.ToString());
    }

    [Fact]
    public void Composite_AddRemove()
    {
        var root = new CompositeNode();
        var a = new TextNode("A");
        root.Add(a);
        root.Add(new TextNode("B"));
        Assert.True(root.Remove(a));
        var sb = new StringBuilder();
        root.Render(new RenderContext(new Dictionary<string, object?>(), (_, _) => null!), sb);
        Assert.Equal("B", sb.ToString());
    }

    [Fact]
    public void Expressions_AreHtmlEncoded_AndEscapes()
    {
        var r = Render("<p>@Name</p> student@@kpi.ua mail@kpi @* не виводиться *@!", new() { ["Name"] = "<script>" });
        Assert.Equal("<p>&lt;script&gt;</p> student@kpi.ua mail@kpi !", r);
    }

    [Fact]
    public void IfElseIfElse()
    {
        const string t = "@if (N > 10) {великий} else if (N > 5) {середній} else {малий}";
        Assert.Equal("великий", Render(t, new() { ["N"] = 11 }));
        Assert.Equal("середній", Render(t, new() { ["N"] = 7 }));
        Assert.Equal("малий", Render(t, new() { ["N"] = 1 }));
        Assert.Equal("так", Render("@if (S == \"a\" && !Empty) {так}", new() { ["S"] = "a", ["Empty"] = "" }));
    }

    [Fact]
    public void ForEach_WithIndex_Nested_AndProperties()
    {
        var sites = new List<Site> { new() { Name = "A", IsEnabled = true }, new() { Name = "B", IsEnabled = false } };
        var r = Render("@foreach (var s in Sites) {@sIndex:@s.Name@if (!s.IsEnabled) {(off)};}", new() { ["Sites"] = sites });
        Assert.Equal("1:A;2:B(off);", r);
        var grid = Render("@foreach (var row in R) {[@foreach (var c in row) {@c}]}", new() { ["R"] = new[] { new[] { 1, 2 }, new[] { 3 } } });
        Assert.Equal("[12][3]", grid);
    }

    [Fact]
    public void Braces_InMarkup_InsideBlocks()
    {
        Assert.Equal("<style>a{color:red}</style>", Render("@if (true) {<style>a{color:red}</style>}"));
    }

    [Fact]
    public void Include_RendersPartialSubtree()
    {
        var r = Render("<body>@include(\"h.chtml\")</body>", new() { ["T"] = "Заголовок" }, new() { ["h.chtml"] = "<h1>@T</h1>" });
        Assert.Equal("<body><h1>Заголовок</h1></body>", r);
    }

    [Theory]
    [InlineData("a\n@if (x) {\n без кінця", 2)]
    [InlineData("@foreach (x in Y) {}", 1)]
    [InlineData("\n\n@(1 +)", 3)]
    [InlineData("@include(\"../secret\")", 1)]
    public void SyntaxErrors_ReportLine(string tpl, int line) =>
        Assert.Equal(line, Assert.Throws<ChtmlException>(() => ChtmlParser.Parse(tpl)).Line);

    [Fact]
    public void Renderer_CachesTree_UntilFileChanges()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"cmp_{Guid.NewGuid():N}.db");
        var db = new SqliteDatabase(dbFile);
        db.EnsureCreated();
        var services = new ServerServices(new SqliteSiteRepository(db), new SqliteRedirectRuleRepository(db),
            new SqliteRequestLogRepository(db), new SqlitePeerRepository(db), new SqliteSettingsRepository(db));
        var root = Directory.CreateTempSubdirectory("cmp").FullName;
        var file = Path.Combine(root, "p.chtml");
        File.WriteAllText(file, "@Request.Path @if (Stats.TotalRequests == 0) {порожньо}");
        var site = new Site { RootPath = root };
        var renderer = new ChtmlRenderer(services);
        var req = HttpRequestParser.Parse("GET /p.chtml HTTP/1.1\r\nHost: h\r\n\r\n");

        Assert.Equal("/p.chtml порожньо", renderer.RenderFile(file, req, site));
        var first = renderer.Compile(file);
        Assert.Same(first, renderer.Compile(file));                     // дерево з кешу
        File.WriteAllText(file, "нове");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
        Assert.NotSame(first, renderer.Compile(file));                  // файл змінився – розібрано заново
        Assert.Equal("нове", renderer.RenderFile(file, req, site));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}
