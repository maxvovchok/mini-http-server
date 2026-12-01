using HttpServer.App;
using HttpServer.Core.Domain;

// MiniHttpServer – HTTP-сервер з адмін-панеллю (лабораторний цикл ТРПЗ, тема №2).
//   dotnet run --project src/HttpServer.App -- serve [--db server.db] [--port 8080] [--mode AsyncEvent|ThreadPerConnection]
//   dotnet run --project src/HttpServer.App -- demo-db [файл.db]       – демонстрація репозиторіїв (ЛР2)
// Запускати з кореня репозиторію: відносні шляхи сайтів (www/...) рахуються від поточного каталогу.
var command = args.Length > 0 ? args[0] : "serve";
var opts = Options.Parse(args.Skip(1).ToArray());

switch (command)
{
    case "demo-db":
        DemoDb.Run(opts.Positional.FirstOrDefault() ?? "demo.db");
        break;
    case "serve":
        await Serve(opts);
        break;
    default:
        Console.WriteLine("Команди: serve | demo-db");
        return 1;
}
return 0;

static async Task Serve(Options o)
{
    var app = ServerApp.Create(o.Get("db") ?? "server.db");
    if (o.Get("port") is { } p) app.Services.Settings.Port = int.Parse(p);
    if (o.Get("mode") is { } m) app.Services.Settings.Mode = Enum.Parse<ProcessingMode>(m);
    app.Host.RequestCompleted += e =>
        Console.WriteLine($"{e.Timestamp.ToLocalTime():HH:mm:ss} {e.ClientAddress,-15} {e.Method,-5} {e.Path,-30} {e.StatusCode} " +
                          $"{e.BytesSent,7} B {e.DurationMs,7:0.0} ms [{e.Handler}]");
    app.Host.Start();
    Console.WriteLine($"Сервер працює: http://{app.Host.Settings.BindAddress}:{app.Host.Port}/  (режим {app.Host.Settings.Mode})");
    Console.WriteLine($"Адмін-панель: http://127.0.0.1:{app.Host.Port}/admin   Зупинка: Ctrl+C");

    var stop = new TaskCompletionSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
    AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.TrySetResult();
    await stop.Task;
    await app.Host.StopAsync();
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
