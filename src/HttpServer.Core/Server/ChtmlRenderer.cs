using System.Collections.Concurrent;
using System.Text;
using HttpServer.Core.Chtml;
using HttpServer.Core.Domain;
using HttpServer.Core.Http;

namespace HttpServer.Core.Server;

/// <summary>
/// Рушій chtml-сторінок: розбирає файл у дерево вузлів (шаблон Composite), кешує дерево до зміни файлу
/// і рендерить його з даними запиту, сайту і сервера.
/// Доступні змінні: Request, Query, Site, Server, Now, Stats (статистика за добу), Recent (останні запити), Sites.
/// </summary>
public sealed class ChtmlRenderer(ServerServices services)
{
    private readonly ConcurrentDictionary<string, (DateTime Modified, TemplateDocument Tree)> _cache = new();
    public int CacheSize => _cache.Count;

    /// <summary>Дерево сторінки з кешу (повторний розбір – лише якщо файл змінився).</summary>
    public TemplateDocument Compile(string file)
    {
        var modified = File.GetLastWriteTimeUtc(file);
        if (_cache.TryGetValue(file, out var c) && c.Modified == modified) return c.Tree;
        var tree = ChtmlParser.Parse(File.ReadAllText(file, Encoding.UTF8), Path.GetFileName(file));
        _cache[file] = (modified, tree);
        return tree;
    }

    public string RenderFile(string file, HttpRequest request, Site site) =>
        Render(Compile(file), Path.GetDirectoryName(file)!, request, site);

    /// <summary>Рендер тексту шаблону (без кешу); @include шукаються в кореневому каталозі сайту.</summary>
    public string Render(string template, HttpRequest request, Site site) =>
        Render(ChtmlParser.Parse(template), Path.GetFullPath(site.RootPath), request, site);

    private string Render(TemplateDocument tree, string dir, HttpRequest request, Site site)
    {
        var globals = new Dictionary<string, object?>
        {
            ["Request"] = new { request.Method, request.Path, request.Host, UserAgent = request.UserAgent ?? "", request.RemoteAddress, request.QueryString },
            ["Query"] = request.Query,
            ["Site"] = site,
            ["Server"] = new { Name = services.Settings.ServerName, Mode = services.Settings.Mode.ToString(), services.Settings.Port },
            ["Now"] = DateTime.Now,
            ["Stats"] = new Lazy<object?>(() =>
            {
                var st = services.Log.GetStatistics(DateTime.UtcNow.AddDays(-1));
                return new
                {
                    st.TotalRequests, st.TotalBytes, st.AverageDurationMs, st.MaxDurationMs, st.ErrorRate,
                    ErrorPercent = Math.Round(st.ErrorRate * 100, 1), st.ByStatus, st.ByMethod,
                    TopPaths = st.TopPaths.Select(p => new { p.Path, p.Count }).ToList(),
                };
            }),
            ["Recent"] = new Lazy<object?>(() => services.Log.Query(new RequestLogFilter { Limit = 10, ExcludeHandler = "admin" })),
            ["Sites"] = new Lazy<object?>(() => services.Sites.GetAll()),
        };
        var ctx = new RenderContext(globals, (name, line) =>
        {
            var path = Path.Combine(dir, name);
            if (!File.Exists(path)) throw new ChtmlException($"Файл для @include не знайдено: {name}", line);
            return Compile(path);
        });
        var sb = new StringBuilder();
        tree.Render(ctx, sb);
        return sb.ToString();
    }
}
