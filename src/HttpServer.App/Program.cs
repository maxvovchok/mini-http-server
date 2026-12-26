using HttpServer.App;
using HttpServer.Core.Domain;

// MiniHttpServer – HTTP-сервер з адмін-панеллю (лабораторний цикл ТРПЗ, тема №2).
//   dotnet run --project src/HttpServer.App -- serve [--db server.db] [--port 8080] [--bind 0.0.0.0] [--mode AsyncEvent|ThreadPerConnection]
//        [--admin-password пароль]   – пароль користувача admin під час першого запуску (інакше генерується)
//        [--node ім'я --peer-port 9091 --peers 127.0.0.1:9092,...] [--www каталог_головного_сайту]   – вузол P2P (ЛР9)
//   dotnet run --project src/HttpServer.App -- demo-db [файл.db]       – демонстрація репозиторіїв (ЛР2)
//   dotnet run --project src/HttpServer.App -- chtml-tree [файл.chtml] – дерево вузлів сторінки (ЛР8)
// Запускати з кореня репозиторію: відносні шляхи сайтів (www/...) рахуються від поточного каталогу.
var command = args.Length > 0 ? args[0] : "serve";
var opts = Options.Parse(args.Skip(1).ToArray());

switch (command)
{
    case "demo-db":
        DemoDb.Run(opts.Positional.FirstOrDefault() ?? "demo.db");
        break;
    case "chtml-tree":      // дерево вузлів chtml-сторінки (шаблон Composite)
    {
        var file = opts.Positional.FirstOrDefault() ?? "www/main/index.chtml";
        var tree = HttpServer.Core.Chtml.ChtmlParser.Parse(File.ReadAllText(file), Path.GetFileName(file));
        var sb = new System.Text.StringBuilder();
        tree.Dump(sb, 0);
        Console.Write(sb);
        Console.WriteLine($"Вузлів у дереві: {tree.Count()}");
        break;
    }
    case "serve":
        await Serve(opts);
        break;
    default:
        Console.WriteLine("Команди: serve | demo-db | chtml-tree");
        return 1;
}
return 0;

static async Task Serve(Options o)
{
    var app = ServerApp.Create(o.Get("db") ?? Environment.GetEnvironmentVariable("MHS_DB") ?? "server.db",
                               o.Get("admin-password") ?? Environment.GetEnvironmentVariable("MHS_ADMIN_PASSWORD"));
    if (o.Get("port") is { } p) app.Services.Settings.Port = int.Parse(p);
    if (o.Get("bind") is { } b) app.Services.Settings.BindAddress = b;
    if (o.Get("mode") is { } m) app.Services.Settings.Mode = Enum.Parse<ProcessingMode>(m);
    if (o.Get("node") is { } n) app.Services.Settings.NodeName = n;                  // ЛР9: вузол P2P
    if (o.Get("peer-port") is { } pp) app.Services.Settings.PeerPort = int.Parse(pp);
    if (o.Get("peers") is { } seeds) app.Services.Settings.PeerSeeds = seeds;
    if (o.Get("www") is { } www && app.Services.Sites.FindByHost("*") is { } main && main.RootPath != www)
    {
        main.RootPath = www;                                                          // інший каталог головного сайту
        app.Services.Sites.Update(main);
    }
    app.Host.Start();
    Console.WriteLine($"Сервер працює: http://{app.Host.Settings.BindAddress}:{app.Host.Port}/  (режим {app.Host.Settings.Mode})");
    Console.WriteLine($"Адмін-панель: http://127.0.0.1:{app.Host.Port}/admin   Зупинка: Ctrl+C");
    if (app.GeneratedAdminPassword is { } pwd)
        Console.WriteLine($"Створено адміністратора: логін admin, пароль {pwd} – змініть його в адмін-панелі (Мій обліковий запис).");
    if (app.Services.Settings.PeerPort > 0)
        Console.WriteLine($"Вузол P2P «{app.Services.Settings.NodeName}» на порту {app.Services.Settings.PeerPort}" +
                          (app.Services.Settings.PeerSeeds.Length > 0 ? $", початкові вузли: {app.Services.Settings.PeerSeeds}" : ""));

    var stop = new TaskCompletionSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
    AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.TrySetResult();
    await stop.Task;
    await app.Host.StopAsync();
    app.Mediator.Logger.Dispose();
    Console.WriteLine("Сервер зупинено.");
}

/// <summary>Розбір аргументів виду --ключ значення.</summary>
internal sealed record Options(Dictionary<string, string> Named, List<string> Positional)
{
    public string? Get(string key) => Named.TryGetValue(key, out var v) ? v : null;

    public static Options Parse(string[] a)
    {
        var named = new Dictionary<string, string>();
        var pos = new List<string>();
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i].StartsWith("--") && i + 1 < a.Length) named[a[i][2..]] = a[++i];
            else pos.Add(a[i]);
        }
        return new Options(named, pos);
    }
}
