using System.Net;
using System.Text.RegularExpressions;
using HttpServer.Core.Domain;
using HttpServer.Core.Http;

namespace HttpServer.Core.Server;

/// <summary>
/// Обробка chtml-сторінок (перша версія): підстановка значень виразів виду @Request.Path, @Query.name, @Now.
/// Значення HTML-кодуються. @@ виводить символ @.
/// </summary>
public sealed partial class ChtmlRenderer(ServerServices services)
{
    [GeneratedRegex(@"@@|@([A-Za-z]+)(?:\.([A-Za-z_][A-Za-z0-9_]*))?")]
    private static partial Regex Token();

    public string Render(string template, HttpRequest request, Site site) =>
        Token().Replace(template, m =>
        {
            if (m.Value == "@@") return "@";
            var value = Resolve(m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : null, request, site);
            return value is null ? m.Value : WebUtility.HtmlEncode(value);
        });

    private string? Resolve(string obj, string? prop, HttpRequest r, Site site) => (obj, prop) switch
    {
        ("Now", null) => DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss"),
        ("Request", "Method") => r.Method,
        ("Request", "Path") => r.Path,
        ("Request", "Host") => r.Host,
        ("Request", "UserAgent") => r.UserAgent ?? "",
        ("Request", "RemoteAddress") => r.RemoteAddress,
        ("Query", { } name) => r.Query.TryGetValue(name, out var v) ? v : "",
        ("Site", "Name") => site.Name,
        ("Server", "Name") => services.Settings.ServerName,
        ("Server", "Mode") => services.Settings.Mode.ToString(),
        _ => null,
    };
}
