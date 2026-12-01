using System.Collections;
using System.Globalization;

namespace HttpServer.Core.Chtml;

/// <summary>
/// Дані для рендеру сторінки: глобальні змінні (Request, Query, Site, Server, Now, Stats…) і стек
/// локальних змінних циклів @foreach. Також завантажує часткові шаблони для @include.
/// </summary>
public sealed class RenderContext(IReadOnlyDictionary<string, object?> globals, Func<string, int, TemplateDocument> loadPartial)
{
    private readonly List<(string Name, object? Value)> _locals = [];
    internal int Depth;

    public object? Lookup(string name)
    {
        for (int i = _locals.Count - 1; i >= 0; i--)
            if (string.Equals(_locals[i].Name, name, StringComparison.Ordinal)) return _locals[i].Value;
        if (!globals.TryGetValue(name, out var v)) return null;
        return v is Lazy<object?> lazy ? lazy.Value : v;          // дорогі значення (статистика з БД) – лише на вимогу
    }

    public void Push(string name, object? value) => _locals.Add((name, value));
    public void Pop() => _locals.RemoveAt(_locals.Count - 1);
    public TemplateDocument LoadPartial(string file, int line) => loadPartial(file, line);

    public static bool IsTrue(object? v) => v switch
    {
        null => false,
        bool b => b,
        string s => s.Length > 0,
        int i => i != 0,
        long l => l != 0,
        double d => d != 0,
        ICollection c => c.Count > 0,
        _ => true,
    };

    public static string Format(object? v) => v switch
    {
        null => "",
        DateTime t => (t.Kind == DateTimeKind.Utc ? t.ToLocalTime() : t).ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture),
        double d => d.ToString("0.##", CultureInfo.InvariantCulture),
        float f => f.ToString("0.##", CultureInfo.InvariantCulture),
        bool b => b ? "так" : "ні",
        _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
    };
}
