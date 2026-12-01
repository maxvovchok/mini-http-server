using HttpServer.Core.Domain;

namespace HttpServer.Core.Server;

/// <summary>Відображення шляху запиту на файл у кореневому каталозі сайту.</summary>
public static class StaticFiles
{
    public enum Kind { Found, NotFound, Forbidden }

    /// <summary>
    /// Повертає повний шлях до файлу. Шляхи, що виходять за межі кореня сайту (/../), заборонені;
    /// для каталогу береться документ за замовчуванням (DefaultDocument, далі index.html).
    /// </summary>
    public static (Kind Kind, string? File) Resolve(Site site, string requestPath)
    {
        var root = Path.GetFullPath(site.RootPath);
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(root, requestPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception) { return (Kind.Forbidden, null); }
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (full != root && !full.StartsWith(rootWithSep, StringComparison.Ordinal)) return (Kind.Forbidden, null);

        if (Directory.Exists(full))
        {
            foreach (var doc in new[] { site.DefaultDocument, "index.chtml", "index.html" })
            {
                var candidate = Path.Combine(full, doc);
                if (File.Exists(candidate)) return (Kind.Found, candidate);
            }
            return (Kind.NotFound, null);
        }
        if (Path.GetFileName(full).StartsWith('.')) return (Kind.Forbidden, null);   // приховані файли
        return File.Exists(full) ? (Kind.Found, full) : (Kind.NotFound, null);
    }
}
