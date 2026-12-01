using System.Net;
using HttpServer.Core.Domain;
using HttpServer.Core.P2P;
using HttpServer.Core.Server;
using HttpServer.Data;

namespace HttpServer.Tests;

/// <summary>ЛР9: однорангова мережа серверів – три вузли в одному процесі.</summary>
public sealed class P2PTests : IAsyncLifetime
{
    private sealed record Node(ServerInstance Server, string Root, int HttpPort, int PeerPort);
    private readonly List<Node> _nodes = [];

    private static Node Create(string name, string seeds)
    {
        var db = new SqliteDatabase(Path.Combine(Path.GetTempPath(), $"p2p_{name}_{Guid.NewGuid():N}.db"));
        db.EnsureCreated();
        var services = new ServerServices(new SqliteSiteRepository(db), new SqliteRedirectRuleRepository(db),
            new SqliteRequestLogRepository(db), new SqlitePeerRepository(db), new SqliteSettingsRepository(db));
        var root = Directory.CreateTempSubdirectory(name).FullName;
        File.WriteAllText(Path.Combine(root, $"{name}.txt"), $"файл вузла {name}");
        File.WriteAllText(Path.Combine(root, "secret.chtml"), "@Request.Path");
        services.Sites.Add(new Site { Name = name, HostName = "*", RootPath = root });
        var s = services.Settings;
        (s.Port, s.PeerPort, s.NodeName, s.PeerSeeds) = (ServerEndToEndTests.FreePort(), ServerEndToEndTests.FreePort(), name, seeds);
        var server = ServerFactory.Create(services);
        server.Peers.GossipInterval = TimeSpan.FromHours(1);        // обмін запускаємо в тесті вручну
        server.Peers.Timeout = TimeSpan.FromMilliseconds(700);
        return new Node(server, root, s.Port, s.PeerPort);
    }

    public Task InitializeAsync()
    {
        // ланцюжок знайомств: A знає лише B, B знає лише C
        var c = Create("node-c", "");
        var b = Create("node-b", $"127.0.0.1:{c.PeerPort}");
        var a = Create("node-a", $"127.0.0.1:{b.PeerPort}");
        _nodes.AddRange([a, b, c]);
        foreach (var n in _nodes) n.Server.Host.Start();           // StateChanged → посередник → Peers.Start()
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        foreach (var n in _nodes) await n.Server.Host.StopAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private Node this[string name] => _nodes.Single(n => n.Server.Services.Settings.NodeName == name);

    private async Task Gossip(int rounds = 2)
    {
        for (int i = 0; i < rounds; i++)
            foreach (var n in _nodes) await n.Server.Peers.GossipOnceAsync();
    }

    [Fact]
    public async Task Discovery_ThroughPeerExchange()
    {
        Assert.True(this["node-a"].Server.Peers.IsRunning);
        await Gossip();
        var known = this["node-a"].Server.Services.Peers.GetAll().Select(p => p.NodeName).OrderBy(x => x);
        Assert.Equal(["node-b", "node-c"], known);                  // про C вузол A дізнався від B
        Assert.Equal(2, this["node-c"].Server.Services.Peers.GetAll().Count);   // C дізнався про A і B
        Assert.Contains(this["node-a"].Server.Mediator.Journal.Recent(10), e => e.Kind == "p2p" && e.Text.Contains("node-c"));
    }

    [Fact]
    public async Task ClusterStatistics()
    {
        await Gossip();
        using var http = new HttpClient();
        await http.GetAsync($"http://127.0.0.1:{this["node-b"].HttpPort}/node-b.txt");
        await http.GetAsync($"http://127.0.0.1:{this["node-c"].HttpPort}/missing");
        var stats = await this["node-a"].Server.Peers.QueryStatsAsync();
        Assert.Equal(3, stats.Count);
        Assert.All(stats, s => Assert.NotNull(s.Stats));
        Assert.Equal(2, stats.Sum(s => s.Stats!.Requests));
        Assert.Equal(1, stats.Single(s => s.Node == "node-c").Stats!.Errors);
    }

    [Fact]
    public async Task MissingFile_IsServedByPeer_OverHttp()
    {
        await Gossip();
        using var http = new HttpClient();
        var r = await http.GetAsync($"http://127.0.0.1:{this["node-a"].HttpPort}/node-c.txt");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("файл вузла node-c", await r.Content.ReadAsStringAsync());
        Assert.StartsWith("node-c", r.Headers.GetValues("X-Served-By").Single());
        // chtml-сторінки іншим вузлам не віддаються (лише статичні файли)
        var reply = this["node-c"].Server.Peers.Respond(new PeerMessage { Type = "GET_FILE", Host = "x", Path = "/secret.chtml" });
        Assert.False(reply.Found);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"http://127.0.0.1:{this["node-a"].HttpPort}/nowhere.txt")).StatusCode);
    }

    [Fact]
    public async Task StoppedPeer_IsMarkedUnavailable()
    {
        await Gossip();
        await this["node-c"].Server.Host.StopAsync();               // посередник зупиняє і вузол P2P
        Assert.False(this["node-c"].Server.Peers.IsRunning);
        await Gossip(3);
        var c = this["node-a"].Server.Services.Peers.GetAll().Single(p => p.NodeName == "node-c");
        Assert.False(c.IsActive);
        Assert.Contains(this["node-a"].Server.Mediator.Journal.Recent(10), e => e.Text.Contains("недоступний"));
    }

    [Fact]
    public async Task Protocol_Framing_RoundTrip()
    {
        var ms = new MemoryStream();
        await PeerProtocol.WriteAsync(ms, new PeerMessage { Type = "HELLO", From = new NodeInfo("x", "1.2.3.4", 1, 2) }, default);
        ms.Position = 0;
        var m = await PeerProtocol.ReadAsync(ms, default);
        Assert.Equal(("HELLO", "x"), (m!.Type, m.From!.Name));
        Assert.Null(await PeerProtocol.ReadAsync(ms, default));    // кінець потоку
    }
}
