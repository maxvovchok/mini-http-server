using System.Globalization;
using HttpServer.Core.Domain;
using HttpServer.Core.Http;
using HttpServer.Core.Http.Building;
using HttpServer.Core.Repositories;
using HttpServer.Core.Security;
using HttpServer.Core.Server;
using HttpServer.Core.Server.Filters;
using HttpServer.Core.Server.Mediation;
using HttpServer.Core.Server.States;
using static HttpServer.Core.Admin.Html;

namespace HttpServer.Core.Admin;

/// <summary>
/// Адмін-панель сервера (/admin): веб-форми керування сайтами, правилами перенаправлення і налаштуваннями,
/// перегляд журналу запитів із фільтром і статистики. Після POST – перенаправлення 303 (шаблон PRG),
/// щоб оновлення сторінки не надсилало форму повторно.
/// Колега шаблону Mediator: про збереження налаштувань і зміну сайтів повідомляє посередника,
/// перед показом журналу просить посередника дописати буфер журналу в БД.
/// </summary>
public sealed class AdminController(ServerServices services) : Colleague
{
    /// <summary>Статистика і журнал подій від посередника (лише для показу).</summary>
    public LiveStatistics? Live { get; set; }
    public EventJournal? Events { get; set; }
    /// <summary>Вузол однорангової мережі (ЛР9).</summary>
    public P2P.PeerNodeService? P2P { get; set; }

    /// <summary>Хост сервера – для показу стану (задається після створення хоста).</summary>
    public HttpServerHost? Host { get; set; }
    /// <summary>Сесії адмін-панелі (курсова: автентифікація).</summary>
    public SessionStore Sessions { get; set; } = new(() => TimeSpan.FromMinutes(30));
    public RateLimiter? RateLimiter { get; set; }
    private static readonly ResponseDirector R = ResponseDirector.Default;

    public HttpResponse Handle(HttpRequest r)
    {
        if (r.Method == "GET") Send(new FlushLogRequested());      // показувати актуальний журнал
        return Route(r);
    }

    private HttpResponse Route(HttpRequest r) => (r.Method, r.Path.TrimEnd('/')) switch
    {
        ("GET", "/admin") => Dashboard(r),
        ("GET", "/admin/sites") => Sites(r),
        ("POST", "/admin/sites/save") => SaveSite(r),
        ("POST", "/admin/sites/delete") => DeleteSite(r),
        ("GET", "/admin/redirects") => Redirects(r),
        ("POST", "/admin/redirects/save") => SaveRedirect(r),
        ("POST", "/admin/redirects/delete") => DeleteRedirect(r),
        ("GET", "/admin/login") => LoginForm(r),
        ("POST", "/admin/login") => Login(r),
        ("POST", "/admin/logout") => Logout(r),
        ("GET", "/admin/account") => Account(r),
        ("POST", "/admin/account") => ChangeOwnPassword(r),
        ("GET", "/admin/users") => AdminOnly(r, Users),
        ("POST", "/admin/users/save") => SaveUser(r),
        ("POST", "/admin/users/password") => ResetPassword(r),
        ("POST", "/admin/users/toggle") => ToggleUser(r),
        ("POST", "/admin/users/delete") => DeleteUser(r),
        ("GET", "/admin/access") => Access(r),
        ("POST", "/admin/access/save") => SaveAccessRule(r),
        ("POST", "/admin/access/delete") => DeleteAccessRule(r),
        ("GET", "/admin/log") => Log(r),
        ("GET", "/admin/log.csv") => LogCsv(r),
        ("POST", "/admin/log/cleanup") => CleanupLog(r),
        ("GET", "/admin/stats") => Stats(r),
        ("GET", "/admin/settings") => Settings(r),
        ("POST", "/admin/settings") => SaveSettings(r),
        ("POST", "/admin/server/pause") => Control(() => Host!.Pause(), "Сервер призупинено: сайти відповідають 503"),
        ("POST", "/admin/server/resume") => Control(() => Host!.Resume(), "Роботу сайтів відновлено"),
        ("POST", "/admin/server/restart") => Restart(),
        ("GET", "/admin/peers") => Peers(r),
        ("POST", "/admin/peers/add") => AddPeer(r),
        ("POST", "/admin/peers/delete") => DeletePeer(r),
        _ => R.Error(404, $"Сторінки адмін-панелі {r.Path} немає."),
    };

    private static HttpResponse Done(string location, string message, bool error = false) =>
        R.Redirect($"{location}{(location.Contains('?') ? '&' : '?')}msg={Uri.EscapeDataString(message)}{(error ? "&err=1" : "")}", 303);

    private static HttpResponse View(HttpRequest r, string title, string active, string body) =>
        R.Html(Page(title, body, active, r.Query.GetValueOrDefault("msg"), r.Query.ContainsKey("err"),
                    CurrentSession(r) is { } s ? $"{s.Login} ({RoleName(s.Role)})" : null,
                    r.Items.ContainsKey(AdminAuthFilter.SetupItem)
                        ? "Користувачів ще немає – адмін-панель відкрита для всіх. <a href=\"/admin/users\">Створіть адміністратора</a>, після цього вхід буде за паролем."
                        : null));

    /// <summary>Сесія, яку ланка автентифікації поклала в запит (null – режим першого запуску).</summary>
    private static Session? CurrentSession(HttpRequest r) =>
        r.Items.TryGetValue(AdminAuthFilter.SessionItem, out var s) ? s as Session : null;

    /// <summary>Адміністратор або режим першого запуску (користувачів ще немає).</summary>
    private static bool IsAdmin(HttpRequest r) => CurrentSession(r)?.IsAdmin ?? r.Items.ContainsKey(AdminAuthFilter.SetupItem);

    private static HttpResponse AdminOnly(HttpRequest r, Func<HttpRequest, HttpResponse> page) =>
        IsAdmin(r) ? page(r) : R.Error(403, "Сторінка доступна лише адміністраторам.");

    private static string RoleName(UserRole role) => role == UserRole.Admin ? "адміністратор" : "спостерігач";

    private static string Local(DateTime utc) => utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");

    // ================================================================ огляд
    private HttpResponse Dashboard(HttpRequest r)
    {
        var s = Host?.Settings ?? services.Settings;
        var state = Host is { IsRunning: true }
            ? $"{Host.State.Name} (з {Local(Host.StartedAt!.Value)}), порт {Host.Port}, режим {s.Mode}, активних з'єднань: {Host.ActiveConnections}"
            : "зупинено";
        var buttons = Host?.State switch
        {
            RunningState => PostButton("/admin/server/pause", "Призупинити (обслуговування)", "grey"),
            PausedState => PostButton("/admin/server/resume", "Відновити роботу", ""),
            _ => "",
        } + " " + PostButton("/admin/server/restart", "Перезапустити з налаштуваннями з БД", "danger");
        var live = Live?.Snapshot();
        var liveHtml = live is null ? "" : $"""
            <h2>Від запуску (у пам'яті)</h2>
            <div class="kpi">запитів<b>{live.Value.Total}</b></div>
            <div class="kpi">за останню хвилину<b>{live.Value.LastMinute}</b></div>
            <div class="kpi">помилок<b>{live.Value.Errors}</b></div>
            <div class="kpi">відхилено (503)<b>{live.Value.Rejected}</b></div>
            <div class="kpi">TCP-з'єднань<b>{Live!.Connections}</b></div>
            <div class="kpi">заблоковано захистом<b>{Live.BlockedCount}</b></div>
            """;
        var events = Events is null ? "" : Table(["Час", "Подія", "Опис"],
            Events.Recent(10).Select(h => new[] { Local(h.At), E(h.Kind), E(h.Text) }));
        var day = services.Log.GetStatistics(DateTime.UtcNow.AddDays(-1));
        var recent = services.Log.Query(new RequestLogFilter { Limit = 10 });
        var body = $"""
            <div class="card"><b>Стан сервера:</b> {E(state)}<div class="row">{buttons}</div></div>
            {liveHtml}
            <h2>За останню добу</h2>
            <div class="kpi">запитів<b>{day.TotalRequests}</b></div>
            <div class="kpi">помилок 4xx/5xx<b>{day.ErrorRate:P1}</b></div>
            <div class="kpi">середній час<b>{day.AverageDurationMs:0.00} мс</b></div>
            <div class="kpi">передано<b>{day.TotalBytes / 1024.0:0.0} КБ</b></div>
            <div class="kpi">сайтів<b>{services.Sites.GetAll().Count}</b></div>
            <h2>Останні запити</h2>{LogTable(recent)}
            <h2>Події сервера</h2>{events}
            """;
        return View(r, "Огляд", "/admin", body);
    }

    // ================================================================ керування станом (ЛР4, шаблон State)
    private HttpResponse Control(Action action, string message)
    {
        try
        {
            action();
            return Done("/admin", message);
        }
        catch (InvalidOperationException e) { return Done("/admin", e.Message, true); }
    }

    /// <summary>
    /// Перезапуск виконується у фоні після надсилання відповіді (інакше сервер закрив би з'єднання,
    /// через яке прийшла команда). Браузер переходить на адресу з новим портом.
    /// </summary>
    private HttpResponse Restart()
    {
        var host = Host!;
        var port = services.SettingsRepository.LoadServerSettings().Port;
        _ = Task.Run(async () => { await Task.Delay(300); await host.RestartAsync(); });
        var r = R.Html(Page("Перезапуск", $"<p>Сервер перезапускається на порту {port}…</p>" +
            $"<script>setTimeout(()=>location.href='http://'+location.hostname+':{port}/admin?msg=" +
            $"{Uri.EscapeDataString("Сервер перезапущено")}',1500)</script>", "/admin"));
        return r;
    }

    // ================================================================ сайти
    private HttpResponse Sites(HttpRequest r)
    {
        var sites = services.Sites.GetAll();
        Site edit = int.TryParse(r.Query.GetValueOrDefault("edit"), out var id) && services.Sites.GetById(id) is { } found
            ? found : new Site { HostName = "", RootPath = "www/", Name = "" };
        var rows = sites.Select(s => new[]
        {
            s.Id.ToString(), E(s.Name), $"<code>{E(s.HostName)}</code>", $"<code>{E(s.RootPath)}</code>"
                + (Directory.Exists(s.RootPath) ? "" : " <span class=\"s5\">(каталогу немає)</span>"),
            E(s.DefaultDocument), s.IsEnabled ? "так" : "ні",
            services.Redirects.GetBySite(s.Id).Count.ToString(),
            $"<a href=\"/admin/sites?edit={s.Id}\">змінити</a> · <a href=\"/admin/redirects?site={s.Id}\">перенаправлення</a> " +
            PostButton("/admin/sites/delete", "видалити", "danger", ("id", s.Id)),
        });
        var form = $"""
            <form class="card" method="post" action="/admin/sites/save">
              <b>{(edit.Id == 0 ? "Новий сайт" : $"Редагування сайту #{edit.Id}")}</b>
              <input type="hidden" name="id" value="{edit.Id}">
              {Input("name", "Назва", edit.Name, extra: "required")}
              {Input("host_name", "Ім'я хоста (* – будь-який)", edit.HostName, extra: "required")}
              {Input("root_path", "Кореневий каталог", edit.RootPath, extra: "required")}
              {Input("default_document", "Документ за замовчуванням", edit.DefaultDocument)}
              {Checkbox("is_enabled", "Увімкнено", edit.IsEnabled)}
              {Checkbox("allow_listing", "Показувати вміст каталогів", edit.AllowDirectoryListing)}
              <button>Зберегти</button> {(edit.Id == 0 ? "" : "<a class=\"btn grey\" href=\"/admin/sites\">Скасувати</a>")}
            </form>
            """;
        var body = Table(["#", "Назва", "Хост", "Кореневий каталог", "Документ", "Увімк.", "Правил", "Дії"], rows) + form;
        return View(r, "Сайти (віртуальні хости)", "/admin/sites", body);
    }

    private HttpResponse SaveSite(HttpRequest r)
    {
        var name = r.Param("name")?.Trim() ?? "";
        var host = r.Param("host_name")?.Trim() ?? "";
        var root = r.Param("root_path")?.Trim() ?? "";
        if (name.Length == 0 || host.Length == 0 || root.Length == 0)
            return Done("/admin/sites", "Назва, хост і кореневий каталог обов'язкові", true);
        var site = int.TryParse(r.Param("id"), out var id) && id > 0 ? services.Sites.GetById(id) : new Site();
        if (site is null) return Done("/admin/sites", $"Сайт #{id} не знайдено", true);
        site.Name = name;
        site.HostName = host;
        site.RootPath = root;
        site.DefaultDocument = string.IsNullOrWhiteSpace(r.Param("default_document")) ? "index.chtml" : r.Param("default_document")!.Trim();
        site.IsEnabled = r.Param("is_enabled") == "1";
        site.AllowDirectoryListing = r.Param("allow_listing") == "1";
        var action = site.Id == 0 ? "додано" : "змінено";
        try
        {
            if (site.Id == 0) services.Sites.Add(site); else services.Sites.Update(site);
            Send(new SiteChanged(action, site));
        }
        catch (Exception e) when (e.Message.Contains("UNIQUE"))
        {
            return Done("/admin/sites", $"Хост '{host}' уже використовується іншим сайтом", true);
        }
        var warn = Directory.Exists(root) ? "" : " (увага: каталог поки не існує)";
        return Done("/admin/sites", $"Сайт «{site.Name}» збережено{warn}");
    }

    private HttpResponse DeleteSite(HttpRequest r)
    {
        if (!int.TryParse(r.Param("id"), out var id) || services.Sites.GetById(id) is not { } site || !services.Sites.Delete(id))
            return Done("/admin/sites", "Сайт не знайдено", true);
        Send(new SiteChanged("видалено", site));
        return Done("/admin/sites", $"Сайт #{id} видалено разом з його правилами");
    }

    // ================================================================ перенаправлення
    private HttpResponse Redirects(HttpRequest r)
    {
        if (!int.TryParse(r.Query.GetValueOrDefault("site"), out var siteId) || services.Sites.GetById(siteId) is not { } site)
            return Done("/admin/sites", "Оберіть сайт", true);
        var rows = services.Redirects.GetBySite(siteId).Select(x => new[]
        {
            x.Id.ToString(), $"<code>{E(x.FromPath)}</code>", $"<code>{E(x.ToUrl)}</code>", x.StatusCode.ToString(),
            PostButton("/admin/redirects/delete", "видалити", "danger", ("id", x.Id), ("site", siteId)),
        });
        var codes = new[] { 301, 302, 307, 308 }.Select(c => (c.ToString(), $"{c} {StatusCodes.Reason(c)}"));
        var body = Table(["#", "Шлях", "Куди", "Код", ""], rows) + $"""
            <form class="card" method="post" action="/admin/redirects/save">
              <b>Нове правило</b><input type="hidden" name="site" value="{siteId}">
              {Input("from_path", "Шлях запиту", "/", extra: "required")}
              {Input("to_url", "Адреса призначення", "", extra: "required")}
              {Select("status_code", "Код відповіді", codes, "301")}
              <button>Додати</button> <a class="btn grey" href="/admin/sites">До сайтів</a>
            </form>
            """;
        return View(r, $"Перенаправлення сайту «{site.Name}»", "/admin/sites", body);
    }

    private HttpResponse SaveRedirect(HttpRequest r)
    {
        var back = $"/admin/redirects?site={r.Param("site")}";
        var from = r.Param("from_path")?.Trim() ?? "";
        var to = r.Param("to_url")?.Trim() ?? "";
        if (!int.TryParse(r.Param("site"), out var siteId) || !from.StartsWith('/') || to.Length == 0)
            return Done(back, "Шлях має починатися з '/', адреса призначення обов'язкова", true);
        var code = int.TryParse(r.Param("status_code"), out var c) && c is 301 or 302 or 307 or 308 ? c : 301;
        try
        {
            services.Redirects.Add(new RedirectRule { SiteId = siteId, FromPath = from, ToUrl = to, StatusCode = code });
        }
        catch (Exception e) when (e.Message.Contains("UNIQUE"))
        {
            return Done(back, $"Правило для {from} уже існує", true);
        }
        return Done(back, $"Правило {from} → {to} додано");
    }

    private HttpResponse DeleteRedirect(HttpRequest r)
    {
        var back = $"/admin/redirects?site={r.Param("site")}";
        return int.TryParse(r.Param("id"), out var id) && services.Redirects.Delete(id)
            ? Done(back, "Правило видалено") : Done(back, "Правило не знайдено", true);
    }

    // ================================================================ журнал
    private static DateTime? ParseLocal(string? s) =>
        DateTime.TryParseExact(s, ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"], CultureInfo.InvariantCulture,
                               DateTimeStyles.AssumeLocal, out var t) ? t.ToUniversalTime() : null;

    private static string ToInput(DateTime? utc) => utc?.ToLocalTime().ToString("yyyy-MM-ddTHH:mm") ?? "";

    private static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private string LogTable(IEnumerable<RequestLogEntry> entries)
    {
        var sites = services.Sites.GetAll().ToDictionary(s => s.Id, s => s.Name);
        return Table(["Час", "Сайт", "Метод", "Шлях", "Код", "Байт", "мс", "Клієнт", "Обробник"], entries.Select(e => new[]
        {
            Local(e.Timestamp), E(e.SiteId is { } id && sites.TryGetValue(id, out var n) ? n : "–"), E(e.Method),
            E(Short(e.Path + (e.Query is null ? "" : "?" + UrlEncoding.Decode(e.Query)), 70)),
            $"<b class=\"{StatusClass(e.StatusCode)}\">{e.StatusCode}</b>",
            $"<span class=\"num\">{e.BytesSent}</span>", e.DurationMs.ToString("0.0"), E(e.ClientAddress), E(e.Handler),
        }));
    }

    private static RequestLogFilter FilterFrom(HttpRequest r, int defaultLimit)
    {
        var q = r.Query;
        return new RequestLogFilter
        {
            From = ParseLocal(q.GetValueOrDefault("from")), To = ParseLocal(q.GetValueOrDefault("to")),
            SiteId = int.TryParse(q.GetValueOrDefault("site"), out var s) ? s : null,
            StatusCode = int.TryParse(q.GetValueOrDefault("status"), out var c) ? c : null,
            Method = q.GetValueOrDefault("method"), PathContains = q.GetValueOrDefault("path"),
            Limit = int.TryParse(q.GetValueOrDefault("limit"), out var l) ? l : defaultLimit,
            ExcludeHandler = q.GetValueOrDefault("hide_admin") == "1" ? "admin" : null,
        };
    }

    private HttpResponse Log(HttpRequest r)
    {
        var filter = FilterFrom(r, 50);
        var entries = services.Log.Query(filter);
        var csv = "/admin/log.csv" + (r.QueryString.Length > 0 ? "?" + r.QueryString : "");
        var retention = services.Settings.LogRetentionDays;
        var siteOptions = new[] { ("", "усі") }.Concat(services.Sites.GetAll().Select(x => (x.Id.ToString(), x.Name)));
        var methods = new[] { "", "GET", "HEAD", "POST" }.Select(m => (m, m == "" ? "усі" : m));
        var body = $"""
            <form class="card" method="get" action="/admin/log">
              {Input("from", "Від", ToInput(filter.From), "datetime-local")}
              {Input("to", "До", ToInput(filter.To), "datetime-local")}
              {Select("site", "Сайт", siteOptions, filter.SiteId?.ToString() ?? "")}
              {Input("status", "Код відповіді", filter.StatusCode, "number", "min=\"100\" max=\"599\"")}
              {Select("method", "Метод", methods, filter.Method ?? "")}
              {Input("path", "Шлях містить", filter.PathContains)}
              {Input("limit", "Не більше записів", filter.Limit, "number", "min=\"1\" max=\"10000\"")}
              {Checkbox("hide_admin", "Без запитів до /admin", filter.ExcludeHandler == "admin")}
              <button>Показати</button> <a class="btn grey" href="/admin/log">Скинути</a>
            </form>
            <p>Знайдено записів: <b>{entries.Count}</b> · <a href="{E(csv)}">Завантажити CSV (до 10 000 записів за цим фільтром)</a></p>
            {LogTable(entries)}
            <form class="card" method="post" action="/admin/log/cleanup">
              <b>Очищення журналу</b> (автоматично зберігається {(retention > 0 ? $"{retention} дн." : "без обмеження")})
              {Input("days", "Видалити записи, старші за, дн.", Math.Max(1, retention), "number", "min=\"0\" max=\"3650\"")}
              <button class="danger">Видалити</button>
            </form>
            """;
        return View(r, "Журнал запитів", "/admin/log", body);
    }

    /// <summary>Експорт журналу у CSV (RFC 4180, UTF-8 з BOM – коректно відкривається в Excel).</summary>
    private HttpResponse LogCsv(HttpRequest r)
    {
        var filter = FilterFrom(r, 10_000);
        static string Q(string? v) => v is null ? "" : v.IndexOfAny([',', '"', '\n', '\r']) < 0 ? v : "\"" + v.Replace("\"", "\"\"") + "\"";
        var sb = new System.Text.StringBuilder("\uFEFFtimestamp,site_id,method,path,query,status,bytes,duration_ms,client,user_agent,handler\r\n");
        foreach (var e in services.Log.Query(filter))
            sb.Append(e.Timestamp.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)).Append(',')
              .Append(e.SiteId).Append(',').Append(Q(e.Method)).Append(',').Append(Q(e.Path)).Append(',').Append(Q(e.Query)).Append(',')
              .Append(e.StatusCode).Append(',').Append(e.BytesSent).Append(',')
              .Append(e.DurationMs.ToString(CultureInfo.InvariantCulture)).Append(',').Append(Q(e.ClientAddress)).Append(',')
              .Append(Q(e.UserAgent)).Append(',').Append(Q(e.Handler)).Append("\r\n");
        var resp = R.Text(sb.ToString());
        resp.Headers["Content-Type"] = "text/csv; charset=utf-8";
        resp.Headers["Content-Disposition"] = $"attachment; filename=\"request_log_{DateTime.Now:yyyyMMdd_HHmm}.csv\"";
        return resp;
    }

    private HttpResponse CleanupLog(HttpRequest r)
    {
        if (!int.TryParse(r.Param("days"), out var days) || days < 0) return Done("/admin/log", "Вкажіть кількість днів", true);
        Send(new FlushLogRequested());
        var n = services.Log.DeleteOlderThan(DateTime.UtcNow.AddDays(-days));
        return Done("/admin/log", $"Видалено записів: {n}");
    }

    // ================================================================ статистика
    private HttpResponse Stats(HttpRequest r)
    {
        var period = r.Query.GetValueOrDefault("period") ?? "day";
        DateTime? from = period switch
        {
            "hour" => DateTime.UtcNow.AddHours(-1), "day" => DateTime.UtcNow.AddDays(-1),
            "week" => DateTime.UtcNow.AddDays(-7), _ => null,
        };
        var st = services.Log.GetStatistics(from);
        string Bars<T>(IEnumerable<KeyValuePair<T, long>> data, Func<T, string> label)
        {
            var list = data.ToList();
            long max = list.Count == 0 ? 1 : Math.Max(1, list.Max(p => p.Value));
            return Table(["Значення", "Запитів", ""], list.Select(p => new[]
            {
                label(p.Key), p.Value.ToString(), $"<span class=\"bar\" style=\"width:{300 * p.Value / max}px\"></span>",
            }));
        }
        var periods = new[] { ("hour", "остання година"), ("day", "остання доба"), ("week", "останній тиждень"), ("all", "увесь час") };
        var body = $"""
            <form class="card" method="get" action="/admin/stats">{Select("period", "Період", periods, period)} <button>Показати</button></form>
            <div class="kpi">запитів<b>{st.TotalRequests}</b></div>
            <div class="kpi">помилок<b>{st.ErrorRate:P1}</b></div>
            <div class="kpi">середній час<b>{st.AverageDurationMs:0.00} мс</b></div>
            <div class="kpi">максимальний час<b>{st.MaxDurationMs:0.0} мс</b></div>
            <div class="kpi">передано<b>{st.TotalBytes / 1024.0:0.0} КБ</b></div>
            <h2>За кодом відповіді</h2>{Bars(st.ByStatus, k => $"<b class=\"{StatusClass(k)}\">{k}</b> {E(StatusCodes.Reason(k))}")}
            <h2>За методом</h2>{Bars(st.ByMethod, k => E(k))}
            <h2>Найпопулярніші шляхи</h2>{Bars(st.TopPaths.Select(p => new KeyValuePair<string, long>(p.Path, p.Count)), k => $"<code>{E(k)}</code>")}
            """;
        return View(r, "Статистика запитів", "/admin/stats", body);
    }

    // ================================================================ вузли P2P (ЛР9)
    private HttpResponse Peers(HttpRequest r)
    {
        var s = services.Settings;
        var self = P2P is { IsRunning: true }
            ? $"<b>{E(P2P.Self.Name)}</b> – вузол працює, порт P2P {P2P.Self.PeerPort}, HTTP {P2P.Self.HttpPort}"
            : "P2P вимкнено (задайте «Порт P2P» у налаштуваннях або параметр --peer-port і перезапустіть сервер)";
        var peers = services.Peers.GetAll().Select(p => new[]
        {
            p.Id.ToString(), E(p.NodeName ?? "?"), $"<code>{E(p.Address)}:{p.Port}</code>",
            p.IsActive ? "<b class=\"s2\">на зв'язку</b>" : "<b class=\"s5\">недоступний</b>",
            p.LastSeen is { } t ? Local(t) : "ще не відповідав",
            PostButton("/admin/peers/delete", "видалити", "danger", ("id", p.Id)),
        });
        var cluster = "";
        if (r.Query.ContainsKey("query") && P2P is { IsRunning: true })
        {
            var results = P2P.QueryStatsAsync().GetAwaiter().GetResult();
            var ok = results.Where(x => x.Stats is not null).Select(x => x.Stats!).ToList();
            cluster = "<h2>Статистика мережі</h2>" + Table(["Вузол", "Адреса", "Стан", "Працює, с", "Запитів", "Помилок", "За хвилину", "Сайтів", "Знає вузлів"],
                results.Select(x => x.Stats is { } st
                    ? new[] { E(x.Node), E(x.Address), E(st.State), st.UptimeSeconds.ToString("0"), st.Requests.ToString(),
                              st.Errors.ToString(), st.LastMinute.ToString(), st.Sites.ToString(), st.Peers.ToString() }
                    : new[] { E(x.Node), E(x.Address), "<b class=\"s5\">не відповідає</b>", "", "", "", "", "", "" })
                .Append(["<b>Разом</b>", $"{ok.Count} з {results.Count} вузлів", "", "", $"<b>{ok.Sum(x => x.Requests)}</b>",
                         $"<b>{ok.Sum(x => x.Errors)}</b>", $"<b>{ok.Sum(x => x.LastMinute)}</b>", "", ""]));
        }
        var body = $"""
            <div class="card">{self}</div>
            <h2>Відомі вузли</h2>{Table(["#", "Вузол", "Адреса P2P", "Стан", "Останній зв'язок", ""], peers)}
            <form class="card" method="post" action="/admin/peers/add">
              <b>Підключити вузол</b>
              {Input("address", "Адреса", "127.0.0.1", extra: "required")}
              {Input("port", "Порт P2P", "", "number", "min=\"1\" max=\"65535\" required")}
              <button>Підключити</button>
            </form>
            <p><a class="btn" href="/admin/peers?query=1">Опитати всі вузли</a></p>
            {cluster}
            """;
        return View(r, "Вузли однорангової мережі", "/admin/peers", body);
    }

    private HttpResponse AddPeer(HttpRequest r)
    {
        var address = r.Param("address")?.Trim() ?? "";
        if (address.Length == 0 || !int.TryParse(r.Param("port"), out var port) || port is < 1 or > 65535)
            return Done("/admin/peers", "Вкажіть адресу і порт вузла", true);
        if (P2P is not { IsRunning: true }) return Done("/admin/peers", "P2P на цьому сервері вимкнено", true);
        var reply = P2P.SendAsync(address, port, new P2P.PeerMessage { Type = "HELLO", From = P2P.Self }).GetAwaiter().GetResult();
        if (reply?.Type != "WELCOME") return Done("/admin/peers", $"Вузол {address}:{port} не відповідає", true);
        P2P.Respond(new P2P.PeerMessage { Type = "HELLO", From = reply.From, Peers = reply.Peers });   // запам'ятати його і його сусідів
        return Done("/admin/peers", $"Підключено вузол {reply.From?.Name}; він знає вузлів: {reply.Peers?.Count ?? 0}");
    }

    private HttpResponse DeletePeer(HttpRequest r) =>
        int.TryParse(r.Param("id"), out var id) && services.Peers.Delete(id)
            ? Done("/admin/peers", "Вузол видалено зі списку") : Done("/admin/peers", "Вузол не знайдено", true);

    // ================================================================ налаштування
    private HttpResponse Settings(HttpRequest r)
    {
        var s = services.SettingsRepository.LoadServerSettings();
        var modes = new[] { (nameof(ProcessingMode.AsyncEvent), "асинхронний (подієвий)"),
                            (nameof(ProcessingMode.ThreadPerConnection), "потік на з'єднання") };
        var binds = new[] { ("127.0.0.1", "127.0.0.1 – лише цей комп'ютер"), ("0.0.0.0", "0.0.0.0 – усі мережеві інтерфейси") };
        var body = $"""
            <form class="card" method="post" action="/admin/settings">
              {Input("port", "Порт", s.Port, "number", "min=\"1\" max=\"65535\"")}
              {Select("bind_address", "Адреса прослуховування", binds, s.BindAddress)}
              {Select("mode", "Режим обробки", modes, s.Mode.ToString())}
              {Input("max_connections", "Макс. з'єднань", s.MaxConnections, "number", "min=\"1\" max=\"10000\"")}
              {Input("request_timeout_ms", "Тайм-аут запиту, мс", s.RequestTimeoutMs, "number", "min=\"100\"")}
              {Input("server_name", "Заголовок Server", s.ServerName)}
              {Checkbox("log_requests", "Вести журнал запитів", s.LogRequests)}
              {Input("node_name", "Ім'я вузла P2P", s.NodeName)}
              {Input("peer_port", "Порт P2P (0 – вимкнено)", s.PeerPort, "number", "min=\"0\" max=\"65535\"")}
              {Input("peer_seeds", "Початкові вузли (адреса:порт, …)", s.PeerSeeds)}
              <h2>Постійні з'єднання (keep-alive)</h2>
              {Input("keep_alive_timeout_ms", "Очікування запиту, мс (0 – вимкнено)", s.KeepAliveTimeoutMs, "number", "min=\"0\" max=\"120000\"")}
              {Input("keep_alive_max_requests", "Запитів на з'єднання", s.KeepAliveMaxRequests, "number", "min=\"1\" max=\"10000\"")}
              <h2>Захист і журнал</h2>
              {Input("rate_limit_per_minute", "Запитів за хвилину з IP (0 – вимкнено)", s.RateLimitPerMinute, "number", "min=\"0\" max=\"1000000\"")}
              {Input("rate_limit_burst", "Допустимий сплеск запитів", s.RateLimitBurst, "number", "min=\"1\" max=\"100000\"")}
              {Input("session_timeout_minutes", "Сесія адмін-панелі без дій, хв", s.SessionTimeoutMinutes, "number", "min=\"1\" max=\"1440\"")}
              {Input("log_retention_days", "Зберігати журнал, дн. (0 – завжди)", s.LogRetentionDays, "number", "min=\"0\" max=\"3650\"")}
              <button>Зберегти</button>
            </form>
            <p>Зміни зберігаються в БД. Ліміт частоти, тривалість сесії, keep-alive і термін зберігання журналу діють одразу,
            порт, адреса і режим обробки – після перезапуску сервера.</p>
            """;
        return View(r, "Налаштування сервера", "/admin/settings", body);
    }

    private HttpResponse SaveSettings(HttpRequest r)
    {
        var errors = new List<string>();
        int Int(string key, int min, int max)
        {
            if (int.TryParse(r.Param(key), out var v) && v >= min && v <= max) return v;
            errors.Add($"{key}: ціле число від {min} до {max}");
            return min;
        }
        // поля, яких у формі може не бути (старі клієнти, скрипти): відсутнє – лишається поточне значення
        var cur = services.SettingsRepository.LoadServerSettings();
        int Opt(string key, int min, int max, int current) => string.IsNullOrWhiteSpace(r.Param(key)) ? current : Int(key, min, max);
        var s = new ServerSettings
        {
            Port = Int("port", 1, 65535), MaxConnections = Int("max_connections", 1, 10_000),
            RequestTimeoutMs = Int("request_timeout_ms", 100, 600_000),
            BindAddress = r.Param("bind_address") is "0.0.0.0" ? "0.0.0.0" : "127.0.0.1",
            Mode = Enum.TryParse<ProcessingMode>(r.Param("mode"), out var m) ? m : ProcessingMode.AsyncEvent,
            ServerName = string.IsNullOrWhiteSpace(r.Param("server_name")) ? "MiniHttpServer/1.0" : r.Param("server_name")!.Trim(),
            LogRequests = r.Param("log_requests") == "1",
            NodeName = string.IsNullOrWhiteSpace(r.Param("node_name")) ? services.Settings.NodeName : r.Param("node_name")!.Trim(),
            PeerPort = string.IsNullOrWhiteSpace(r.Param("peer_port")) ? 0 : Int("peer_port", 0, 65535),
            PeerSeeds = r.Param("peer_seeds")?.Trim() ?? "",
            KeepAliveTimeoutMs = Opt("keep_alive_timeout_ms", 0, 120_000, cur.KeepAliveTimeoutMs),
            KeepAliveMaxRequests = Opt("keep_alive_max_requests", 1, 10_000, cur.KeepAliveMaxRequests),
            RateLimitPerMinute = Opt("rate_limit_per_minute", 0, 1_000_000, cur.RateLimitPerMinute),
            RateLimitBurst = Opt("rate_limit_burst", 1, 100_000, cur.RateLimitBurst),
            SessionTimeoutMinutes = Opt("session_timeout_minutes", 1, 1440, cur.SessionTimeoutMinutes),
            LogRetentionDays = Opt("log_retention_days", 0, 3650, cur.LogRetentionDays),
        };
        if (errors.Count > 0) return Done("/admin/settings", "Помилки: " + string.Join("; ", errors), true);
        services.SettingsRepository.SaveServerSettings(s);
        // параметри, що не потребують перезапуску, застосовуються одразу
        var live = services.Settings;
        (live.KeepAliveTimeoutMs, live.KeepAliveMaxRequests, live.RateLimitPerMinute, live.RateLimitBurst,
         live.SessionTimeoutMinutes, live.LogRetentionDays, live.LogRequests) =
            (s.KeepAliveTimeoutMs, s.KeepAliveMaxRequests, s.RateLimitPerMinute, s.RateLimitBurst,
             s.SessionTimeoutMinutes, s.LogRetentionDays, s.LogRequests);
        Send(new SettingsSaved(s));
        return Done("/admin/settings", "Налаштування збережено");
    }

    // ================================================================ вхід і вихід (курсова)
    private const string CookieAttrs = "; Path=/; HttpOnly; SameSite=Strict";

    private static string SafeReturn(string? url) =>
        url is not null && url.StartsWith("/admin", StringComparison.Ordinal) && !url.StartsWith("/admin/login", StringComparison.Ordinal)
            ? url : "/admin";

    private HttpResponse LoginForm(HttpRequest r, string? message = null, int status = 200) =>
        R.Html(LoginPage(message, SafeReturn(r.Param("return")), r.Param("login") ?? ""), status);

    private HttpResponse Login(HttpRequest r)
    {
        var ip = r.RemoteAddress;
        var login = r.Param("login")?.Trim() ?? "";
        if (Sessions.IsLockedOut(ip))
            return LoginForm(r, $"Забагато невдалих спроб. Вхід з вашої адреси заблоковано на {SessionStore.LockoutTime.TotalMinutes:0} хв.", 429);
        var user = services.Users.FindByLogin(login);
        if (user is null || !user.IsActive || !PasswordHasher.Verify(r.Param("password") ?? "", user.PasswordHash))
        {
            Sessions.RegisterFailure(ip);
            Send(new UserActivity(login, "невдала спроба входу", ip));
            return LoginForm(r, "Неправильний логін або пароль", 401);
        }
        Sessions.ResetFailures(ip);
        user.LastLoginAt = DateTime.UtcNow;
        services.Users.Update(user);
        var session = Sessions.Create(user);
        Send(new UserActivity(user.Login, "вхід", ip));
        var resp = R.Redirect(SafeReturn(r.Param("return")), 303);
        resp.Headers["Set-Cookie"] = SessionStore.CookieName + "=" + session.Token + CookieAttrs;
        return resp;
    }

    private HttpResponse Logout(HttpRequest r)
    {
        var token = r.Cookie(SessionStore.CookieName);
        if (CurrentSession(r) is { } s) Send(new UserActivity(s.Login, "вихід", r.RemoteAddress));
        Sessions.Remove(token);
        var resp = R.Redirect("/admin/login", 303);
        resp.Headers["Set-Cookie"] = SessionStore.CookieName + "=; Max-Age=0" + CookieAttrs;
        return resp;
    }

    // ================================================================ власний обліковий запис
    private HttpResponse Account(HttpRequest r)
    {
        var s = CurrentSession(r);
        if (s is null) return Done("/admin/users", "Спершу створіть обліковий запис адміністратора", true);
        var user = services.Users.GetById(s.UserId);
        var body = $"""
            <div class="card">Логін: <b>{E(s.Login)}</b>, роль: <b>{RoleName(s.Role)}</b>,
              сесія з {Local(s.CreatedAt)}, діє до {Local(s.ExpiresAt)} (продовжується з кожною дією).
              {(user?.LastLoginAt is { } t ? $"Останній вхід: {Local(t)}." : "")}</div>
            <form class="card" method="post" action="/admin/account">
              <b>Зміна пароля</b>
              {Input("old_password", "Поточний пароль", "", "password", "required")}
              {Input("new_password", "Новий пароль", "", "password", "required minlength=\"8\"")}
              {Input("confirm", "Повторіть новий пароль", "", "password", "required")}
              <button>Змінити пароль</button>
            </form>
            <p>Після зміни пароля всі інші сесії цього користувача завершуються.</p>
            """;
        return View(r, "Мій обліковий запис", "", body);
    }

    private HttpResponse ChangeOwnPassword(HttpRequest r)
    {
        if (CurrentSession(r) is not { } s || services.Users.GetById(s.UserId) is not { } user)
            return Done("/admin", "Обліковий запис не знайдено", true);
        if (!PasswordHasher.Verify(r.Param("old_password") ?? "", user.PasswordHash))
            return Done("/admin/account", "Поточний пароль неправильний", true);
        var pwd = r.Param("new_password");
        if (PasswordHasher.Validate(pwd) is { } problem) return Done("/admin/account", "Новий " + problem, true);
        if (pwd != r.Param("confirm")) return Done("/admin/account", "Паролі не збігаються", true);
        user.PasswordHash = PasswordHasher.Hash(pwd!);
        services.Users.Update(user);
        foreach (var other in Sessions.Active().Where(x => x.UserId == user.Id && x.Token != s.Token)) Sessions.Remove(other.Token);
        Send(new UserActivity(user.Login, "зміна власного пароля", r.RemoteAddress));
        return Done("/admin/account", "Пароль змінено");
    }

    // ================================================================ користувачі (лише адміністратор)
    private HttpResponse Users(HttpRequest r)
    {
        var me = CurrentSession(r);
        var sessions = Sessions.Active();
        var users = services.Users.GetAll();
        var rows = users.Select(u => new[]
        {
            u.Id.ToString(), $"<b>{E(u.Login)}</b>{(me?.UserId == u.Id ? " (ви)" : "")}", RoleName(u.Role),
            u.IsActive ? "<b class=\"s2\">активний</b>" : "<b class=\"s5\">заблокований</b>",
            u.LastLoginAt is { } t ? Local(t) : "ще не входив", sessions.Count(x => x.UserId == u.Id).ToString(),
            me?.UserId == u.Id ? "<a href=\"/admin/account\">змінити свій пароль</a>"
                : PostButton("/admin/users/toggle", u.IsActive ? "заблокувати" : "розблокувати", "grey", ("id", u.Id)) + " " +
                  PostButton("/admin/users/delete", "видалити", "danger", ("id", u.Id)),
        });
        var roles = new[] { (nameof(UserRole.Admin), "адміністратор – усі дії"), (nameof(UserRole.Viewer), "спостерігач – лише перегляд") };
        var others = users.Where(u => u.Id != me?.UserId).Select(u => (u.Id.ToString(), u.Login)).ToList();
        var reset = others.Count == 0 ? "" : $"""
            <form class="card" method="post" action="/admin/users/password">
              <b>Новий пароль для користувача</b>
              {Select("id", "Користувач", others, null)}
              {Input("password", "Новий пароль", "", "password", "required minlength=\"8\"")}
              <button>Встановити</button>
            </form>
            """;
        var body = Table(["#", "Логін", "Роль", "Стан", "Останній вхід", "Сесій", "Дії"], rows) + $"""
            <form class="card" method="post" action="/admin/users/save">
              <b>Новий користувач</b>
              {Input("login", "Логін", "", extra: "required pattern=\"[A-Za-z0-9_.-]{3,32}\"")}
              {Input("password", "Пароль (≥ 8 символів, літери і цифри)", "", "password", "required minlength=\"8\"")}
              {Select("role", "Роль", roles, users.Count == 0 ? nameof(UserRole.Admin) : nameof(UserRole.Viewer))}
              <button>Створити</button>
            </form>
            {reset}
            <p>Паролі зберігаються лише у вигляді хешу PBKDF2-SHA256 ({PasswordHasher.Iterations:N0} ітерацій, випадкова сіль).
            Після {SessionStore.MaxFailures} невдалих спроб входу адреса блокується на {SessionStore.LockoutTime.TotalMinutes:0} хв.</p>
            """;
        return View(r, "Користувачі адмін-панелі", "/admin/users", body);
    }

    private static bool ValidLogin(string login) =>
        login.Length is >= 3 and <= 32 && login.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');

    private HttpResponse SaveUser(HttpRequest r)
    {
        if (!IsAdmin(r)) return R.Error(403);
        var login = r.Param("login")?.Trim() ?? "";
        var pwd = r.Param("password");
        if (!ValidLogin(login)) return Done("/admin/users", "Логін: 3–32 латинські літери, цифри, _ . -", true);
        if (PasswordHasher.Validate(pwd) is { } problem) return Done("/admin/users", "Пароль: " + problem, true);
        var first = services.Users.Count() == 0;
        var role = first ? UserRole.Admin : Enum.TryParse<UserRole>(r.Param("role"), out var ro) ? ro : UserRole.Viewer;
        if (services.Users.FindByLogin(login) is not null) return Done("/admin/users", $"Логін «{login}» уже зайнятий", true);
        var user = new AdminUser { Login = login, PasswordHash = PasswordHasher.Hash(pwd!), Role = role };
        services.Users.Add(user);
        Send(new UserActivity(login, $"створено обліковий запис ({RoleName(role)})", r.RemoteAddress));
        if (!first) return Done("/admin/users", $"Користувача «{login}» створено");
        // перший адміністратор: одразу входимо під ним, інакше наступний запит перекине на сторінку входу
        var session = Sessions.Create(user);
        var resp = Done("/admin/users", $"Адміністратора «{login}» створено, вхід виконано. Відтепер панель захищена паролем");
        resp.Headers["Set-Cookie"] = SessionStore.CookieName + "=" + session.Token + CookieAttrs;
        return resp;
    }

    private HttpResponse ResetPassword(HttpRequest r)
    {
        if (!IsAdmin(r)) return R.Error(403);
        if (!int.TryParse(r.Param("id"), out var id) || services.Users.GetById(id) is not { } user)
            return Done("/admin/users", "Користувача не знайдено", true);
        if (PasswordHasher.Validate(r.Param("password")) is { } problem) return Done("/admin/users", "Пароль: " + problem, true);
        user.PasswordHash = PasswordHasher.Hash(r.Param("password")!);
        services.Users.Update(user);
        Sessions.RemoveUser(user.Id);
        Send(new UserActivity(user.Login, "адміністратор встановив новий пароль", r.RemoteAddress));
        return Done("/admin/users", $"Пароль користувача «{user.Login}» змінено, його сесії завершено");
    }

    /// <summary>Чи лишиться після дії хоча б один активний адміністратор (інакше панель стане некерованою).</summary>
    private bool KeepsAdmin(int exceptUserId) =>
        services.Users.GetAll().Any(u => u.Id != exceptUserId && u.IsActive && u.Role == UserRole.Admin);

    private HttpResponse ToggleUser(HttpRequest r)
    {
        if (!IsAdmin(r)) return R.Error(403);
        if (!int.TryParse(r.Param("id"), out var id) || services.Users.GetById(id) is not { } user)
            return Done("/admin/users", "Користувача не знайдено", true);
        if (CurrentSession(r)?.UserId == id) return Done("/admin/users", "Не можна заблокувати самого себе", true);
        if (user.IsActive && user.Role == UserRole.Admin && !KeepsAdmin(id))
            return Done("/admin/users", "Це останній активний адміністратор", true);
        user.IsActive = !user.IsActive;
        services.Users.Update(user);
        if (!user.IsActive) Sessions.RemoveUser(id);
        Send(new UserActivity(user.Login, user.IsActive ? "розблоковано" : "заблоковано", r.RemoteAddress));
        return Done("/admin/users", $"Користувача «{user.Login}» {(user.IsActive ? "розблоковано" : "заблоковано")}");
    }

    private HttpResponse DeleteUser(HttpRequest r)
    {
        if (!IsAdmin(r)) return R.Error(403);
        if (!int.TryParse(r.Param("id"), out var id) || services.Users.GetById(id) is not { } user)
            return Done("/admin/users", "Користувача не знайдено", true);
        if (CurrentSession(r)?.UserId == id) return Done("/admin/users", "Не можна видалити самого себе", true);
        if (user.Role == UserRole.Admin && !KeepsAdmin(id)) return Done("/admin/users", "Це останній активний адміністратор", true);
        services.Users.Delete(id);
        Sessions.RemoveUser(id);
        Send(new UserActivity(user.Login, "обліковий запис видалено", r.RemoteAddress));
        return Done("/admin/users", $"Користувача «{user.Login}» видалено");
    }

    // ================================================================ правила доступу за IP і ліміт частоти
    private HttpResponse Access(HttpRequest r)
    {
        var rules = services.AccessRules.GetOrdered();
        var mine = IpAccessFilter.Decide(rules, r.RemoteAddress);
        var rows = rules.Select(x => new[]
        {
            x.Priority.ToString(), $"<code>{E(x.Pattern)}</code>",
            x.Action == AccessAction.Allow ? "<b class=\"s2\">дозволити</b>" : "<b class=\"s5\">заборонити</b>",
            E(x.Comment ?? ""), Local(x.CreatedAt),
            PostButton("/admin/access/delete", "видалити", "danger", ("id", x.Id)),
        });
        var s = services.Settings;
        var chain = Host is null ? "" : string.Join(" → ", Host.Pipeline.Chain());
        var actions = new[] { (nameof(AccessAction.Deny), "заборонити"), (nameof(AccessAction.Allow), "дозволити") };
        var body = $"""
            <div class="card">Ваша адреса: <code>{E(r.RemoteAddress)}</code> –
              {(mine is null ? "жодне правило не підходить, доступ дозволено" : $"підходить правило «{E(mine.Pattern)}» ({(mine.Action == AccessAction.Allow ? "дозволити" : "заборонити")})")}.
              <br>Конвеєр обробки запиту: <code>{E(chain)}</code></div>
            <h2>Правила доступу за IP</h2>
            <p>Перевіряються за зростанням пріоритету; перше правило, що підійшло, вирішує. Якщо не підійшло жодне – доступ дозволено.
            Щоб пустити лише свою мережу: «дозволити 192.168.0.0/16» з пріоритетом 10 і «заборонити *» з пріоритетом 1000.</p>
            {Table(["Пріоритет", "Адреса / мережа", "Дія", "Коментар", "Додано", ""], rows)}
            <form class="card" method="post" action="/admin/access/save">
              <b>Нове правило</b>
              {Input("pattern", "IP, мережа CIDR або *", "", extra: "required")}
              {Select("action", "Дія", actions, nameof(AccessAction.Deny))}
              {Input("priority", "Пріоритет (менше – раніше)", 100, "number", "min=\"0\" max=\"100000\"")}
              {Input("comment", "Коментар", "")}
              <button>Додати</button>
            </form>
            <h2>Обмеження частоти запитів</h2>
            <div class="card">{(s.RateLimitPerMinute > 0
                ? $"Не більше <b>{s.RateLimitPerMinute}</b> запитів за хвилину з однієї адреси, сплеск до <b>{s.RateLimitBurst}</b>; понад ліміт – 429 Too Many Requests."
                : "Вимкнено.")}
              Адрес, що відстежуються: {RateLimiter?.TrackedClients ?? 0}. Змінити – у <a href="/admin/settings">налаштуваннях</a>.</div>
            """;
        return View(r, "Доступ і захист", "/admin/access", body);
    }

    private HttpResponse SaveAccessRule(HttpRequest r)
    {
        var pattern = r.Param("pattern")?.Trim() ?? "";
        if (!IpMatcher.IsValidPattern(pattern)) return Done("/admin/access", $"«{pattern}» – не IP-адреса, не мережа CIDR і не *", true);
        var rule = new AccessRule
        {
            Pattern = pattern,
            Action = Enum.TryParse<AccessAction>(r.Param("action"), out var a) ? a : AccessAction.Deny,
            Priority = int.TryParse(r.Param("priority"), out var p) ? Math.Clamp(p, 0, 100_000) : 100,
            Comment = string.IsNullOrWhiteSpace(r.Param("comment")) ? null : r.Param("comment")!.Trim(),
        };
        // захист від самоблокування: правило не має відрізати адміністратора, що його додає
        var after = services.AccessRules.GetOrdered().Append(rule).OrderBy(x => x.Priority).ThenBy(x => x.Id == 0 ? int.MaxValue : x.Id);
        if (IpAccessFilter.Decide(after, r.RemoteAddress) is { Action: AccessAction.Deny })
            return Done("/admin/access", $"Правило заблокувало б і вашу адресу {r.RemoteAddress}. Спершу додайте для неї правило «дозволити» з меншим пріоритетом", true);
        services.AccessRules.Add(rule);
        Send(new AccessRulesChanged($"додано правило: {(rule.Action == AccessAction.Allow ? "дозволити" : "заборонити")} {rule.Pattern}"));
        return Done("/admin/access", "Правило додано");
    }

    private HttpResponse DeleteAccessRule(HttpRequest r)
    {
        if (!int.TryParse(r.Param("id"), out var id) || services.AccessRules.GetById(id) is not { } rule)
            return Done("/admin/access", "Правило не знайдено", true);
        var after = services.AccessRules.GetOrdered().Where(x => x.Id != id);
        if (IpAccessFilter.Decide(after, r.RemoteAddress) is { Action: AccessAction.Deny })
            return Done("/admin/access", "Без цього правила ваша адреса стала б забороненою", true);
        services.AccessRules.Delete(id);
        Send(new AccessRulesChanged($"видалено правило {rule.Pattern}"));
        return Done("/admin/access", "Правило видалено");
    }
}
