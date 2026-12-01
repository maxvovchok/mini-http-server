using System.Globalization;
using HttpServer.Core.Domain;
using HttpServer.Core.Http;
using HttpServer.Core.Http.Building;
using HttpServer.Core.Repositories;
using HttpServer.Core.Server;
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
        ("GET", "/admin/log") => Log(r),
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
        R.Html(Page(title, body, active, r.Query.GetValueOrDefault("msg"), r.Query.ContainsKey("err")));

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

    private HttpResponse Log(HttpRequest r)
    {
        var q = r.Query;
        var filter = new RequestLogFilter
        {
            From = ParseLocal(q.GetValueOrDefault("from")), To = ParseLocal(q.GetValueOrDefault("to")),
            SiteId = int.TryParse(q.GetValueOrDefault("site"), out var s) ? s : null,
            StatusCode = int.TryParse(q.GetValueOrDefault("status"), out var c) ? c : null,
            Method = q.GetValueOrDefault("method"), PathContains = q.GetValueOrDefault("path"),
            Limit = int.TryParse(q.GetValueOrDefault("limit"), out var l) ? l : 50,
            ExcludeHandler = q.GetValueOrDefault("hide_admin") == "1" ? "admin" : null,
        };
        var entries = services.Log.Query(filter);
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
            <p>Знайдено записів: <b>{entries.Count}</b></p>{LogTable(entries)}
            """;
        return View(r, "Журнал запитів", "/admin/log", body);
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
              <button>Зберегти</button>
            </form>
            <p>Зміни зберігаються в БД і застосовуються після перезапуску сервера.</p>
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
        };
        if (errors.Count > 0) return Done("/admin/settings", "Помилки: " + string.Join("; ", errors), true);
        services.SettingsRepository.SaveServerSettings(s);
        Send(new SettingsSaved(s));
        return Done("/admin/settings", "Налаштування збережено; вони застосуються після перезапуску сервера");
    }
}
