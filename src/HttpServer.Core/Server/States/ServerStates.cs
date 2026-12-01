using HttpServer.Core.Http;
using HttpServer.Core.Http.Building;

namespace HttpServer.Core.Server.States;

/// <summary>
/// Шаблон State: стан сервера визначає, як виконуються операції керування (запуск, зупинка, пауза,
/// відновлення) і як обробляється кожен запит. Контекст – HttpServerHost, який делегує поточному стану.
/// </summary>
public interface IServerState
{
    string Name { get; }
    /// <summary>Чи прослуховує сервер порт у цьому стані.</summary>
    bool IsListening { get; }
    void Start(HttpServerHost host);
    Task StopAsync(HttpServerHost host);
    void Pause(HttpServerHost host);
    void Resume(HttpServerHost host);
    RouteResult Handle(HttpServerHost host, HttpRequest request);
}

/// <summary>Базовий стан: недозволені в ньому переходи завершуються зрозумілою помилкою.</summary>
public abstract class ServerStateBase : IServerState
{
    public abstract string Name { get; }
    public abstract bool IsListening { get; }

    protected InvalidOperationException Invalid(string action) =>
        new($"Операція «{action}» недоступна в стані «{Name}»");

    public virtual void Start(HttpServerHost host) => throw Invalid("запустити");
    public virtual Task StopAsync(HttpServerHost host) => throw Invalid("зупинити");
    public virtual void Pause(HttpServerHost host) => throw Invalid("призупинити");
    public virtual void Resume(HttpServerHost host) => throw Invalid("відновити");
    public abstract RouteResult Handle(HttpServerHost host, HttpRequest request);
}

/// <summary>Сервер зупинено: порт не прослуховується, дозволено лише запуск.</summary>
public sealed class StoppedState : ServerStateBase
{
    public static readonly StoppedState Instance = new();
    public override string Name => "зупинено";
    public override bool IsListening => false;

    public override void Start(HttpServerHost host)
    {
        host.OpenListener();
        host.TransitionTo(RunningState.Instance);
    }

    public override Task StopAsync(HttpServerHost host) => Task.CompletedTask;   // уже зупинено

    public override RouteResult Handle(HttpServerHost host, HttpRequest request) =>
        new(ResponseDirector.Default.Error(503, "Сервер зупинено."), "state", null);
}

/// <summary>Сервер працює: усі запити передаються маршрутизатору.</summary>
public sealed class RunningState : ServerStateBase
{
    public static readonly RunningState Instance = new();
    public override string Name => "працює";
    public override bool IsListening => true;

    public override async Task StopAsync(HttpServerHost host)
    {
        await host.CloseListenerAsync();
        host.TransitionTo(StoppedState.Instance);
    }

    public override void Pause(HttpServerHost host) => host.TransitionTo(PausedState.Instance);

    public override RouteResult Handle(HttpServerHost host, HttpRequest request) => host.Router.Route(request);
}

/// <summary>
/// Технічне обслуговування: з'єднання приймаються, але сайти відповідають 503 Service Unavailable
/// з Retry-After; адмін-панель працює, щоб сервер можна було відновити.
/// </summary>
public sealed class PausedState : ServerStateBase
{
    public static readonly PausedState Instance = new();
    public override string Name => "призупинено";
    public override bool IsListening => true;

    public override async Task StopAsync(HttpServerHost host)
    {
        await host.CloseListenerAsync();
        host.TransitionTo(StoppedState.Instance);
    }

    public override void Resume(HttpServerHost host) => host.TransitionTo(RunningState.Instance);

    public override RouteResult Handle(HttpServerHost host, HttpRequest request)
    {
        if (request.Path == "/admin" || request.Path.StartsWith("/admin/", StringComparison.Ordinal))
            return host.Router.Route(request);
        return new(ResponseDirector.Default.ServiceUnavailable("Сервер на технічному обслуговуванні. Спробуйте пізніше.", 60),
                   "state", null);
    }
}
