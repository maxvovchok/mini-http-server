using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using HttpServer.Core.Domain;
using HttpServer.Core.Http;
using HttpServer.Core.Http.Building;
using HttpServer.Core.Repositories;
using HttpServer.Core.Server.Connections;
using HttpServer.Core.Server.Filters;
using HttpServer.Core.Server.Mediation;
using HttpServer.Core.Server.States;

namespace HttpServer.Core.Server;

/// <summary>
/// HTTP-сервер: приймає TCP-з'єднання, читає запити, передає кожен конвеєру фільтрів (Chain of Responsibility),
/// надсилає відповідь і повідомляє про запит посередника. З'єднання HTTP/1.1 постійні (keep-alive): в одному
/// з'єднанні обробляється до KeepAliveMaxRequests запитів, між запитами – не довше KeepAliveTimeoutMs.
/// Спосіб обробки з'єднань – стратегія IConnectionStrategy (Strategy), що обирається за налаштуванням Mode:
/// окремий потік на з'єднання або асинхронні задачі пулу потоків.
/// Кількість одночасних з'єднань обмежена MaxConnections, зайвим відповідається 503.
/// Контекст шаблону State: операції керування і обробка запиту делегуються поточному стану (IServerState).
/// Колега шаблону Mediator: про оброблені запити, зміну стану і відхилені з'єднання повідомляє посередника,
/// а журнал, статистику і консоль не знає.
/// </summary>
public sealed class HttpServerHost(ServerServices services, RequestRouter router) : Colleague
{
    private IServerState _state = StoppedState.Instance;
    private readonly object _stateLock = new();
    private readonly List<(DateTime At, string From, string To)> _history = [];
    private static readonly ResponseDirector R = ResponseDirector.Default;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private SemaphoreSlim _slots = new(1);
    private int _active;
    private IConnectionStrategy _strategy = new AsyncTaskStrategy();
    private RequestFilter _pipeline = null!;

    public ServerSettings Settings { get; private set; } = services.Settings;
    public RequestRouter Router { get; } = router;
    public IServerState State => _state;
    public bool IsRunning => _state.IsListening;
    public IReadOnlyList<(DateTime At, string From, string To)> StateHistory { get { lock (_stateLock) return _history.ToList(); } }
    public int Port => (_listener?.LocalEndpoint as IPEndPoint)?.Port ?? Settings.Port;
    public DateTime? StartedAt { get; private set; }
    public int ActiveConnections => Volatile.Read(ref _active);
    /// <summary>Стратегія обробки з'єднань, обрана під час останнього запуску.</summary>
    public IConnectionStrategy Strategy => _strategy;
    /// <summary>Перша ланка конвеєра обробки запиту.</summary>
    public RequestFilter Pipeline => _pipeline ??= new StateDispatchFilter(this);

    /// <summary>
    /// Задати ланки конвеєра (у порядку виконання); останньою завжди стає передача запиту поточному стану.
    /// </summary>
    public void UseFilters(params RequestFilter[] filters)
    {
        RequestFilter terminal = new StateDispatchFilter(this);
        if (filters.Length == 0) { _pipeline = terminal; return; }
        for (int i = 0; i < filters.Length - 1; i++) filters[i].SetNext(filters[i + 1]);
        filters[^1].SetNext(terminal);
        _pipeline = filters[0];
    }

    /// <summary>Подія зміни стану: (попередній, новий).</summary>
    public event Action<IServerState, IServerState>? StateChanged;

    // ---------------------------------------------------------------- операції керування → поточний стан
    public void Start() => _state.Start(this);
    public Task StopAsync() => _state.StopAsync(this);
    public void Pause() => _state.Pause(this);
    public void Resume() => _state.Resume(this);

    /// <summary>Перезапуск з налаштуваннями, збереженими в БД (зупинка + запуск).</summary>
    public async Task RestartAsync()
    {
        await StopAsync();
        services.Settings = services.SettingsRepository.LoadServerSettings();
        Start();
    }

    /// <summary>Викликається станами: зміна поточного стану.</summary>
    internal void TransitionTo(IServerState next)
    {
        IServerState prev;
        lock (_stateLock)
        {
            prev = _state;
            _state = next;
            _history.Add((DateTime.UtcNow, prev.Name, next.Name));
        }
        StateChanged?.Invoke(prev, next);
        Send(new Mediation.StateChanged(prev, next));
    }

    /// <summary>Відкриття порту і запуск циклу приймання з'єднань (виконує StoppedState.Start).</summary>
    internal void OpenListener()
    {
        Settings = services.Settings;
        _listener = new TcpListener(IPAddress.Parse(Settings.BindAddress), Settings.Port);
        _listener.Start();
        _cts = new CancellationTokenSource();
        _slots = new SemaphoreSlim(Settings.MaxConnections);
        _strategy = ConnectionStrategies.For(Settings.Mode);
        StartedAt = DateTime.UtcNow;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    /// <summary>Закриття порту з очікуванням активних з'єднань (виконують стани при зупинці).</summary>
    internal async Task CloseListenerAsync()
    {
        _cts!.Cancel();
        _listener!.Stop();
        try { await _acceptLoop!; } catch (OperationCanceledException) { }
        // чекаємо завершення з'єднань, що обробляються (не довше 5 с)
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (ActiveConnections > 0 && DateTime.UtcNow < deadline) await Task.Delay(20);
        _listener = null;
        StartedAt = null;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(ct); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { break; }
            Dispatch(client);
        }
    }

    private void Dispatch(TcpClient client)
    {
        if (!_slots.Wait(0))
        {
            _ = RejectAsync(client);
            return;
        }
        Interlocked.Increment(ref _active);
        var token = _cts!.Token;
        _strategy.Run(async () =>
        {
            try { await ProcessConnectionAsync(client, token); }
            catch (Exception) { /* з'єднання розірвано; сервер працює далі */ }
            finally { Release(); }
        });
    }

    private void Release()
    {
        Interlocked.Decrement(ref _active);
        _slots.Release();
    }

    private async Task RejectAsync(TcpClient client)
    {
        using (client)
        {
            Send(new ConnectionRejected((client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?"));
            var r = R.ServiceUnavailable("Перевищено кількість одночасних з'єднань.", 1);
            r.Headers["Connection"] = "close";
            try { await r.WriteToAsync(client.GetStream(), true); } catch (IOException) { }
        }
    }

    /// <summary>Обробка з'єднання: запити читаються один за одним, поки клієнт і налаштування дозволяють keep-alive.</summary>
    private async Task ProcessConnectionAsync(TcpClient client, CancellationToken serverToken)
    {
        using (client)
        {
            var stream = client.GetStream();
            var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
            if (remote.StartsWith("::ffff:", StringComparison.Ordinal)) remote = remote[7..];
            var reader = new HttpConnectionReader(stream);
            Send(new ConnectionOpened(remote));
            for (int served = 0; await ServeOneAsync(reader, stream, remote, served, serverToken); served++) { }
        }
    }

    /// <summary>Один цикл «запит – відповідь»; повертає true, якщо з'єднання лишається відкритим.</summary>
    private async Task<bool> ServeOneAsync(HttpConnectionReader reader, Stream stream, string remote, int served,
                                           CancellationToken serverToken)
    {
        var settings = Settings;
        var sw = new Stopwatch();
        HttpRequest? request = null;
        RouteResult result;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        timeout.CancelAfter(served == 0 ? settings.RequestTimeoutMs : settings.KeepAliveTimeoutMs);
        try
        {
            request = await reader.ReadAsync(remote, timeout.Token);
            if (request is null) return false;                 // клієнт закрив з'єднання між запитами
            sw.Start();
            result = Pipeline.Handle(request);
        }
        catch (HttpParseException e) { sw.Start(); result = new(R.Error(e.StatusCode, e.Message), "error", null); }
        catch (OperationCanceledException)
        {
            // простій постійного з'єднання або зупинка сервера – закриваємо мовчки; повільний клієнт – 408
            if (serverToken.IsCancellationRequested || !reader.RequestStarted) return false;
            sw.Start();
            result = new(R.Error(408), "error", null);
        }
        catch (IOException) { return false; }
        catch (Exception e) { sw.Start(); result = new(R.Error(500, e.Message), "error", null); }

        var response = result.Response;
        int left = settings.KeepAliveMaxRequests - served - 1;
        bool keepAlive = request is { WantsKeepAlive: true } && settings.KeepAliveTimeoutMs > 0 && left > 0
                         && !serverToken.IsCancellationRequested && !IsProtocolError(response.StatusCode)
                         && !response.Headers.ContainsKey("Connection");
        response.Headers["Server"] = settings.ServerName;
        response.Headers["Date"] = DateTime.UtcNow.ToString("R", CultureInfo.InvariantCulture);
        if (keepAlive)
        {
            response.Headers["Connection"] = "keep-alive";
            response.Headers["Keep-Alive"] = $"timeout={settings.KeepAliveTimeoutMs / 1000}, max={left}";
        }
        else response.Headers["Connection"] = "close";
        try { await response.WriteToAsync(stream, request?.Method != "HEAD"); }
        catch (IOException) { keepAlive = false; }         // клієнт закрив з'єднання
        sw.Stop();

        var entry = new RequestLogEntry
        {
            Timestamp = DateTime.UtcNow, SiteId = result.SiteId,
            Method = request?.Method ?? "?", Path = request?.Path ?? "?",
            Query = string.IsNullOrEmpty(request?.QueryString) ? null : request!.QueryString,
            StatusCode = response.StatusCode, BytesSent = response.Body.Length,
            DurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 3), ClientAddress = remote,
            UserAgent = request?.UserAgent, Handler = result.Handler,
        };
        Send(new RequestCompleted(entry));      // журнал, статистика, консоль – справа посередника
        return keepAlive;
    }

    /// <summary>Після помилки формату стан потоку невідомий – з'єднання закривається.</summary>
    private static bool IsProtocolError(int status) => status is 400 or 408 or 413 or 431 or 501 or 505;
}
