using HttpServer.Core.Domain;
using HttpServer.Core.Http;
using HttpServer.Core.Http.Building;
using HttpServer.Core.Security;
using HttpServer.Core.Server.Mediation;

namespace HttpServer.Core.Server.Filters;

/// <summary>
/// Шаблон Chain of Responsibility: ланка конвеєра обробки запиту. Кожна ланка або сама формує відповідь
/// (відмова в доступі, 429, перенаправлення на вхід), або передає запит наступній ланці. Хост знає лише
/// першу ланку; склад і порядок ланцюжка задаються під час складання сервера (ServerFactory),
/// тому нову перевірку можна додати без зміни хоста і маршрутизатора.
/// Ланки – колеги посередника: про відхилені запити повідомляють ServerMediator.
/// </summary>
public abstract class RequestFilter : Colleague
{
    private RequestFilter? _next;
    protected static readonly ResponseDirector R = ResponseDirector.Default;

    public abstract string Name { get; }
    public RequestFilter? Next => _next;

    /// <summary>Приєднати наступну ланку; повертає її, щоб ланцюжок можна було будувати a.SetNext(b).SetNext(c).</summary>
    public RequestFilter SetNext(RequestFilter next)
    {
        _next = next;
        return next;
    }

    public abstract RouteResult Handle(HttpRequest request);

    protected RouteResult PassOn(HttpRequest request) =>
        _next is not null ? _next.Handle(request) : throw new InvalidOperationException($"Після ланки {Name} немає обробника запиту");

    protected RouteResult Block(HttpRequest request, Http.HttpResponse response, string reason)
    {
        Send(new RequestBlocked(Name, request.RemoteAddress, response.StatusCode, reason));
        return new(response, Name, null);
    }

    /// <summary>Назви ланок від цієї до кінця ланцюжка (для адмін-панелі і звіту).</summary>
    public IEnumerable<string> Chain()
    {
        for (var f = this; f is not null; f = f._next) yield return f.Name;
    }

    public static bool IsAdminPath(string path) =>
        path == "/admin" || path.StartsWith("/admin/", StringComparison.Ordinal);
}

/// <summary>
/// Ланка 1 – правила доступу за IP-адресою (таблиця access_rules). Правила кешуються в пам'яті;
/// кеш скидає посередник, коли адміністратор змінює правила.
/// </summary>
public sealed class IpAccessFilter(Repositories.IAccessRuleRepository rules) : RequestFilter
{
    private volatile IReadOnlyList<AccessRule>? _cache;
    public override string Name => "access";

    public void Invalidate() => _cache = null;

    public override RouteResult Handle(HttpRequest request)
    {
        var list = _cache ??= rules.GetOrdered();
        var rule = Decide(list, request.RemoteAddress);
        return rule is { Action: AccessAction.Deny }
            ? Block(request, R.Error(403, "Доступ з вашої IP-адреси заборонено адміністратором сервера."), $"правило #{rule.Id} {rule.Pattern}")
            : PassOn(request);
    }

    /// <summary>Перше правило, що підходить до адреси (null – жодне, доступ дозволено).</summary>
    public static AccessRule? Decide(IEnumerable<AccessRule> ordered, string address) =>
        ordered.FirstOrDefault(r => IpMatcher.Matches(r.Pattern, address));
}

/// <summary>Ланка 2 – обмеження частоти запитів з однієї адреси (429 Too Many Requests з Retry-After).</summary>
public sealed class RateLimitFilter(RateLimiter limiter) : RequestFilter
{
    public override string Name => "rate-limit";
    public RateLimiter Limiter => limiter;

    public override RouteResult Handle(HttpRequest request)
    {
        if (limiter.TryAcquire(request.RemoteAddress, out var retry)) return PassOn(request);
        var r = R.Error(429, $"Забагато запитів з вашої адреси. Повторіть через {retry} с.");
        r.Headers["Retry-After"] = retry.ToString();
        return Block(request, r, $"перевищено ліміт, повтор через {retry} с");
    }
}

/// <summary>
/// Ланка 3 – автентифікація і авторизація адмін-панелі. Без чинної сесії – перенаправлення на сторінку входу;
/// спостерігачу (Viewer) заборонені зміни (POST), крім виходу і зміни власного пароля.
/// Якщо в БД ще немає жодного користувача (перший запуск), панель відкрита і пропонує створити адміністратора.
/// </summary>
public sealed class AdminAuthFilter(Repositories.IUserRepository users, SessionStore sessions) : RequestFilter
{
    public const string SessionItem = "session", SetupItem = "setup";
    private static readonly string[] Anonymous = ["/admin/login"];
    private static readonly string[] ViewerPosts = ["/admin/logout", "/admin/account"];

    public override string Name => "auth";

    public override RouteResult Handle(HttpRequest request)
    {
        var path = request.Path.TrimEnd('/');
        if (!IsAdminPath(request.Path) || Anonymous.Contains(path)) return PassOn(request);
        if (users.Count() == 0)
        {
            request.Items[SetupItem] = true;
            return PassOn(request);
        }
        var session = sessions.Get(request.Cookie(SessionStore.CookieName));
        if (session is null)
        {
            var back = request.Method == "GET" ? request.Target : "/admin";
            return new(R.Redirect("/admin/login?return=" + Uri.EscapeDataString(back), request.Method == "GET" ? 302 : 303), Name, null);
        }
        if (!session.IsAdmin && request.Method != "GET" && !ViewerPosts.Contains(path))
            return Block(request, R.Error(403, "Роль «спостерігач» не дозволяє змінювати налаштування сервера."),
                         $"{session.Login}: спроба змінити {path}");
        request.Items[SessionItem] = session;
        return PassOn(request);
    }
}

/// <summary>Остання ланка: передає запит поточному стану сервера (шаблон State), а той – маршрутизатору.</summary>
public sealed class StateDispatchFilter(HttpServerHost host) : RequestFilter
{
    public override string Name => "state";
    public override RouteResult Handle(HttpRequest request) => host.State.Handle(host, request);
}
