using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using HttpServer.Core.Domain;
using HttpServer.Core.Http;
using HttpServer.Core.Server;
using HttpServer.Core.Server.Mediation;

namespace HttpServer.Core.P2P;

/// <summary>
/// Вузол однорангової мережі серверів. Кожен вузол одночасно і сервер (приймає повідомлення інших),
/// і клієнт (сам звертається до інших). Центрального сервера немає: вузол знає кількох «сусідів»,
/// під час знайомства (HELLO/WELCOME) вузли обмінюються списками відомих їм вузлів і так знаходять решту мережі.
/// Можливості: статистика всієї мережі (STATS), отримання файлу, якого немає локально (GET_FILE).
/// Колега посередника: про появу та втрату вузлів повідомляє ServerMediator.
/// </summary>
public sealed class PeerNodeService : Colleague
{
    private readonly ServerServices _services;
    private readonly Func<NodeStats> _localStats;
    private readonly ConcurrentDictionary<string, int> _failures = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Timer? _gossip;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan GossipInterval { get; set; } = TimeSpan.FromSeconds(10);
    /// <summary>Після скількох невдалих спроб поспіль вузол вважається недоступним.</summary>
    public int MaxFailures { get; set; } = 2;

    public NodeInfo Self { get; private set; }
    public bool IsRunning => _listener is not null;

    public PeerNodeService(ServerServices services, Func<NodeStats> localStats)
    {
        _services = services;
        _localStats = localStats;
        Self = CurrentSelf();
    }

    private NodeInfo CurrentSelf()
    {
        var s = _services.Settings;
        var addr = s.BindAddress == "0.0.0.0" ? "127.0.0.1" : s.BindAddress;
        return new NodeInfo(s.NodeName, addr, s.PeerPort, s.Port);
    }

    // ================================================================ запуск / зупинка
    public void Start()
    {
        if (IsRunning || _services.Settings.PeerPort <= 0) return;
        Self = CurrentSelf();
        _listener = new TcpListener(IPAddress.Parse(_services.Settings.BindAddress), Self.PeerPort);
        _listener.Start();
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => AcceptLoop(_cts.Token));
        _gossip = new Timer(_ => _ = GossipOnceAsync(), null, TimeSpan.Zero, GossipInterval);
    }

    public void Stop()
    {
        if (!IsRunning) return;
        _gossip?.Dispose();
        _cts!.Cancel();
        _listener!.Stop();
        _listener = null;
    }

    private async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener!.AcceptTcpClientAsync(ct); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException or NullReferenceException) { break; }
            _ = Task.Run(() => Serve(c, ct));
        }
    }

    /// <summary>Обробка вхідного з'єднання: одне повідомлення – одна відповідь.</summary>
    private async Task Serve(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(Timeout * 2);
                var stream = client.GetStream();
                var msg = await PeerProtocol.ReadAsync(stream, timeout.Token);
                if (msg is null) return;
                await PeerProtocol.WriteAsync(stream, Respond(msg), timeout.Token);
            }
            catch (Exception) { /* зламане повідомлення або обрив зв'язку – ігноруємо */ }
        }
    }

    // ================================================================ відповіді на запити інших вузлів
    public PeerMessage Respond(PeerMessage m)
    {
        switch (m.Type)
        {
            case "HELLO":
                if (m.From is not null) Remember(m.From);
                foreach (var p in m.Peers ?? []) Remember(p, introduced: true);
                return new PeerMessage { Type = "WELCOME", From = Self, Peers = KnownPeers() };
            case "STATS":
                return new PeerMessage { Type = "STATS_REPLY", From = Self, Stats = _localStats() };
            case "GET_FILE":
                return FileReply(m.Host ?? "", m.Path ?? "/");
            default:
                return new PeerMessage { Type = "ERROR", From = Self, Error = $"Невідомий тип повідомлення: {m.Type}" };
        }
    }

    private PeerMessage FileReply(string host, string path)
    {
        var reply = new PeerMessage { Type = "FILE", From = Self, Host = host, Path = path };
        var site = _services.Sites.FindByHost(host);
        if (site is null) return reply;
        var (kind, file) = StaticFiles.Resolve(site, path);
        // віддаються лише статичні файли: вихідний код chtml-сторінок іншим вузлам не передається
        if (kind != StaticFiles.Kind.Found || file!.EndsWith(".chtml", StringComparison.OrdinalIgnoreCase)) return reply;
        reply.Found = true;
        reply.ContentType = MimeTypes.For(file);
        reply.Data = Convert.ToBase64String(File.ReadAllBytes(file));
        return reply;
    }

    // ================================================================ звернення до інших вузлів
    public async Task<PeerMessage?> SendAsync(string address, int port, PeerMessage m)
    {
        try
        {
            using var cts = new CancellationTokenSource(Timeout);
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(address, port, cts.Token);
            var s = tcp.GetStream();
            await PeerProtocol.WriteAsync(s, m, cts.Token);
            var reply = await PeerProtocol.ReadAsync(s, cts.Token);
            MarkAlive(address, port, reply?.From);
            return reply;
        }
        catch (Exception)
        {
            MarkFailed(address, port);
            return null;
        }
    }

    /// <summary>Знайомство з вузлами-«зернами» та всіма відомими: обмін списками вузлів (виявлення мережі).</summary>
    public async Task GossipOnceAsync()
    {
        if (!IsRunning) return;
        var targets = Seeds().Concat(_services.Peers.GetAll().Select(p => (p.Address, p.Port))).Distinct()
            .Where(t => $"{t.Item1}:{t.Item2}" != Self.Key).ToList();
        await Task.WhenAll(targets.Select(async t =>
        {
            var reply = await SendAsync(t.Item1, t.Item2, new PeerMessage { Type = "HELLO", From = Self, Peers = KnownPeers() });
            if (reply?.Type != "WELCOME") return;
            if (reply.From is not null) Remember(reply.From);
            foreach (var p in reply.Peers ?? []) Remember(p, introduced: true);
        }));
    }

    /// <summary>Статистика всіх активних вузлів (паралельні запити STATS).</summary>
    public async Task<IReadOnlyList<(string Node, string Address, NodeStats? Stats)>> QueryStatsAsync()
    {
        var peers = _services.Peers.GetAll().Where(p => p.IsActive).ToList();
        var results = await Task.WhenAll(peers.Select(async p =>
        {
            var r = await SendAsync(p.Address, p.Port, new PeerMessage { Type = "STATS", From = Self });
            return (p.NodeName ?? "?", $"{p.Address}:{p.Port}", r?.Stats);
        }));
        return [(Self.Name + " (цей вузол)", Self.Key, _localStats()), .. results];
    }

    /// <summary>Пошук файлу на інших вузлах: перший, у кого він є.</summary>
    public async Task<(PeerMessage File, PeerNode Peer)?> FetchFileAsync(string host, string path)
    {
        foreach (var p in _services.Peers.GetAll().Where(p => p.IsActive))
        {
            var r = await SendAsync(p.Address, p.Port, new PeerMessage { Type = "GET_FILE", From = Self, Host = host, Path = path });
            if (r is { Type: "FILE", Found: true, Data: not null }) return (r, p);
        }
        return null;
    }

    // ================================================================ облік вузлів (таблиця peers)
    private IEnumerable<(string, int)> Seeds() =>
        _services.Settings.PeerSeeds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.Split(':')).Where(p => p.Length == 2 && int.TryParse(p[1], out _))
            .Select(p => (p[0], int.Parse(p[1])));

    private List<NodeInfo> KnownPeers() =>
        _services.Peers.GetAll().Where(p => p.IsActive)
            .Select(p => new NodeInfo(p.NodeName ?? "?", p.Address, p.Port, 0)).ToList();

    private readonly object _peersLock = new();

    /// <summary>Додає вузол у таблицю peers. introduced – вузол назвав хтось інший (ще не перевірений).</summary>
    private void Remember(NodeInfo n, bool introduced = false)
    {
        if (n.Key == Self.Key || n.PeerPort <= 0) return;
        bool added = false;
        lock (_peersLock)
        {
            var p = _services.Peers.Find(n.Address, n.PeerPort);
            if (p is null)
            {
                _services.Peers.Add(new PeerNode { Address = n.Address, Port = n.PeerPort, NodeName = n.Name,
                                                   IsActive = true, LastSeen = introduced ? null : DateTime.UtcNow });
                added = true;
            }
            else if (!introduced && (!p.IsActive || p.NodeName != n.Name))
            {
                p.IsActive = true;
                p.NodeName = n.Name;
                p.LastSeen = DateTime.UtcNow;
                _services.Peers.Update(p);
                added = true;
            }
        }
        if (added) Send(new PeerJoined(n.Name, n.Key, introduced));
    }

    private void MarkAlive(string address, int port, NodeInfo? info)
    {
        _failures.TryRemove($"{address}:{port}", out _);
        lock (_peersLock)
        {
            var p = _services.Peers.Find(address, port);
            if (p is null) return;
            bool wasDown = !p.IsActive;
            p.IsActive = true;
            p.LastSeen = DateTime.UtcNow;
            if (info is not null) p.NodeName = info.Name;
            _services.Peers.Update(p);
            if (wasDown) Send(new PeerJoined(p.NodeName ?? "?", $"{address}:{port}", false));
        }
    }

    private void MarkFailed(string address, int port)
    {
        int n = _failures.AddOrUpdate($"{address}:{port}", 1, (_, v) => v + 1);
        if (n < MaxFailures) return;
        lock (_peersLock)
        {
            var p = _services.Peers.Find(address, port);
            if (p is null || !p.IsActive) return;
            p.IsActive = false;
            _services.Peers.Update(p);
            Send(new PeerLost(p.NodeName ?? "?", $"{address}:{port}"));
        }
    }
}
