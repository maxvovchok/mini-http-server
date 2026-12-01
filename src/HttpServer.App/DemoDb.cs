using HttpServer.Core.Domain;
using HttpServer.Core.Repositories;
using HttpServer.Data;

namespace HttpServer.App;

/// <summary>Демонстрація доменної моделі та шару доступу до даних (ЛР2): команда demo-db.</summary>
public static class DemoDb
{
    public static void Run(string dbFile)
    {
        if (File.Exists(dbFile)) File.Delete(dbFile);

        var db = new SqliteDatabase(dbFile);
        db.EnsureCreated();
        ISiteRepository sites = new SqliteSiteRepository(db);
        IRedirectRuleRepository redirects = new SqliteRedirectRuleRepository(db);
        IRequestLogRepository log = new SqliteRequestLogRepository(db);
        ISettingsRepository settings = new SqliteSettingsRepository(db);
        IPeerRepository peers = new SqlitePeerRepository(db);

        Console.WriteLine($"БД: {dbFile}");

        // --- налаштування сервера
        settings.SaveServerSettings(new ServerSettings { Port = 8080, MaxConnections = 50, Mode = ProcessingMode.AsyncEvent });
        Console.WriteLine("\n[settings]");
        foreach (var (k, v) in settings.GetAll()) Console.WriteLine($"  {k} = {v}");
        Console.WriteLine($"  -> завантажено: порт {settings.LoadServerSettings().Port}, режим {settings.LoadServerSettings().Mode}");

        // --- сайти (віртуальні хости): Add / GetAll / Update / FindByHost
        var main = new Site { Name = "Головний сайт", HostName = "*", RootPath = "wwwroot/main" };
        var docs = new Site { Name = "Документація", HostName = "docs.local", RootPath = "wwwroot/docs", DefaultDocument = "index.html" };
        sites.Add(main);
        sites.Add(docs);
        docs.RootPath = "wwwroot/documentation";
        sites.Update(docs);
        Console.WriteLine("\n[sites]");
        foreach (var s in sites.GetAll()) Console.WriteLine($"  {s}");
        Console.WriteLine($"  FindByHost(\"docs.local:8080\") -> {sites.FindByHost("docs.local:8080")?.Name}");
        Console.WriteLine($"  FindByHost(\"example.com\")     -> {sites.FindByHost("example.com")?.Name}");

        // --- правила перенаправлення
        redirects.Add(new RedirectRule { SiteId = main.Id, FromPath = "/old", ToUrl = "/new.chtml", StatusCode = 301 });
        redirects.Add(new RedirectRule { SiteId = main.Id, FromPath = "/kpi", ToUrl = "https://kpi.ua", StatusCode = 302 });
        Console.WriteLine("\n[redirect_rules]");
        foreach (var r in redirects.GetBySite(main.Id)) Console.WriteLine($"  {r}");
        Console.WriteLine($"  Find(main, \"/old\") -> {redirects.Find(main.Id, "/old")?.ToUrl}");

        // --- журнал запитів: синтетичні записи для перевірки вибірок і статистики
        var rnd = new Random(3);
        string[] paths = ["/", "/index.chtml", "/style.css", "/logo.png", "/old", "/missing"];
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 40; i++)
        {
            var path = paths[rnd.Next(paths.Length)];
            var code = path switch { "/old" => 301, "/missing" => 404, _ => 200 };
            log.Add(new RequestLogEntry
            {
                Timestamp = t0.AddSeconds(i * 15), SiteId = main.Id, Method = i % 7 == 0 ? "POST" : "GET", Path = path,
                StatusCode = code, BytesSent = code == 200 ? rnd.Next(300, 9000) : 0, DurationMs = Math.Round(rnd.NextDouble() * 12, 2),
                ClientAddress = "127.0.0.1", UserAgent = "curl/8.7", Handler = code switch { 301 => "redirect", 404 => "error", _ => "static" },
            });
        }
        Console.WriteLine("\n[request_log] останні 5 записів з кодом 200:");
        foreach (var e in log.Query(new RequestLogFilter { StatusCode = 200, Limit = 5 })) Console.WriteLine($"  {e}");
        var st = log.GetStatistics();
        Console.WriteLine($"\n[статистика] запитів: {st.TotalRequests}, байт: {st.TotalBytes}, " +
                          $"сер. час: {st.AverageDurationMs:0.00} мс, частка помилок: {st.ErrorRate:P1}");
        Console.WriteLine("  за кодами: " + string.Join(", ", st.ByStatus.Select(p => $"{p.Key}: {p.Value}")));
        Console.WriteLine("  за методами: " + string.Join(", ", st.ByMethod.Select(p => $"{p.Key}: {p.Value}")));
        Console.WriteLine("  топ шляхів: " + string.Join(", ", st.TopPaths.Select(p => $"{p.Path} ({p.Count})")));

        // --- вузли P2P
        peers.Add(new PeerNode { Address = "127.0.0.1", Port = 9091, NodeName = "node-b" });
        Console.WriteLine("\n[peers]");
        foreach (var p in peers.GetAll()) Console.WriteLine($"  {p}");

        // --- видалення сайту: каскадно видаляються правила, у журналі site_id стає NULL
        sites.Delete(main.Id);
        Console.WriteLine($"\n[delete] сайт #{main.Id} видалено: правил лишилось {redirects.GetAll().Count}, " +
                          $"записів журналу без сайту: {log.Query(new RequestLogFilter { Limit = 1000 }).Count(e => e.SiteId is null)}");
    }
}
