using System.Collections;
using System.Globalization;
using System.Reflection;

namespace HttpServer.Core.Chtml;

/// <summary>
/// Вирази chtml: шлях до значення (Request.Path, item.Name, Query.q), рядкові та числові літерали,
/// порівняння (== != &gt; &lt; &gt;= &lt;=), заперечення (!) і логічні && та ||.
/// </summary>
public abstract class Expression
{
    public abstract object? Evaluate(RenderContext ctx);

    public static Expression Parse(string text, int line) => new ExprParser(text, line).ParseAll();
}

public sealed class PathExpression(string[] parts) : Expression
{
    public override object? Evaluate(RenderContext ctx)
    {
        object? v = ctx.Lookup(parts[0]);
        for (int i = 1; i < parts.Length && v is not null; i++) v = Member(v, parts[i]);
        return v;
    }

    private static object? Member(object target, string name)
    {
        if (target is IDictionary dict)
        {
            foreach (DictionaryEntry e in dict)
                if (string.Equals(e.Key.ToString(), name, StringComparison.OrdinalIgnoreCase)) return e.Value;
            return null;
        }
        if (name == "Count" && target is ICollection c) return c.Count;
        var t = target.GetType();
        var prop = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (prop is not null && prop.GetIndexParameters().Length == 0) return prop.GetValue(target);
        var field = t.GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        return field?.GetValue(target);     // поля потрібні для кортежів (Item1, Path, Count…)
    }

    public override string ToString() => string.Join('.', parts);
}

public sealed class LiteralExpression(object? value) : Expression
{
    public override object? Evaluate(RenderContext ctx) => value;
    public override string ToString() => value is string s ? $"\"{s}\"" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null";
}

public sealed class NotExpression(Expression inner) : Expression
{
    public override object? Evaluate(RenderContext ctx) => !RenderContext.IsTrue(inner.Evaluate(ctx));
    public override string ToString() => $"!{inner}";
}

public sealed class BinaryExpression(Expression left, string op, Expression right) : Expression
{
    public override object? Evaluate(RenderContext ctx)
    {
        if (op == "&&") return RenderContext.IsTrue(left.Evaluate(ctx)) && RenderContext.IsTrue(right.Evaluate(ctx));
        if (op == "||") return RenderContext.IsTrue(left.Evaluate(ctx)) || RenderContext.IsTrue(right.Evaluate(ctx));
        var (a, b) = (left.Evaluate(ctx), right.Evaluate(ctx));
        if (TryNumber(a, out var x) && TryNumber(b, out var y))
            return op switch { "==" => x == y, "!=" => x != y, ">" => x > y, "<" => x < y, ">=" => x >= y, "<=" => x <= y, _ => false };
        var (s1, s2) = (RenderContext.Format(a), RenderContext.Format(b));
        int cmp = string.Compare(s1, s2, StringComparison.Ordinal);
        return op switch { "==" => cmp == 0, "!=" => cmp != 0, ">" => cmp > 0, "<" => cmp < 0, ">=" => cmp >= 0, "<=" => cmp <= 0, _ => false };
    }

    private static bool TryNumber(object? v, out double d)
    {
        switch (v)
        {
            case int or long or double or float or decimal or short or byte:
                d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                return true;
            case string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d):
                return true;
            default:
                d = 0;
                return false;
        }
    }

    public override string ToString() => $"{left} {op} {right}";
}

/// <summary>Рекурсивний спуск: or → and → comparison → unary → primary.</summary>
internal sealed class ExprParser(string text, int line)
{
    private int _pos;

    public Expression ParseAll()
    {
        var e = Or();
        Ws();
        if (_pos < text.Length) throw new ChtmlException($"Зайві символи у виразі «{text}»: «{text[_pos..]}»", line);
        return e;
    }

    private Expression Or()
    {
        var e = And();
        while (Take("||")) e = new BinaryExpression(e, "||", And());
        return e;
    }

    private Expression And()
    {
        var e = Comparison();
        while (Take("&&")) e = new BinaryExpression(e, "&&", Comparison());
        return e;
    }

    private Expression Comparison()
    {
        var e = Unary();
        foreach (var op in new[] { "==", "!=", ">=", "<=", ">", "<" })
            if (Take(op)) return new BinaryExpression(e, op, Unary());
        return e;
    }

    private Expression Unary() => Take("!") ? new NotExpression(Unary()) : Primary();

    private Expression Primary()
    {
        Ws();
        if (_pos >= text.Length) throw new ChtmlException($"Неповний вираз «{text}»", line);
        char c = text[_pos];
        if (c == '(')
        {
            _pos++;
            var e = Or();
            if (!Take(")")) throw new ChtmlException($"Немає ')' у виразі «{text}»", line);
            return e;
        }
        if (c == '"')
        {
            int end = text.IndexOf('"', _pos + 1);
            if (end < 0) throw new ChtmlException($"Незакритий рядок у виразі «{text}»", line);
            var s = text[(_pos + 1)..end];
            _pos = end + 1;
            return new LiteralExpression(s);
        }
        if (char.IsDigit(c) || c == '-')
        {
            int start = _pos++;
            while (_pos < text.Length && (char.IsDigit(text[_pos]) || text[_pos] == '.')) _pos++;
            return new LiteralExpression(double.Parse(text[start.._pos], CultureInfo.InvariantCulture));
        }
        if (char.IsLetter(c) || c == '_')
        {
            var parts = new List<string>();
            do
            {
                int start = _pos;
                while (_pos < text.Length && (char.IsLetterOrDigit(text[_pos]) || text[_pos] == '_')) _pos++;
                if (_pos == start) throw new ChtmlException($"Очікувалось ім'я після '.' у «{text}»", line);
                parts.Add(text[start.._pos]);
            } while (_pos < text.Length && text[_pos] == '.' && ++_pos > 0);
            return parts is ["true"] ? new LiteralExpression(true)
                 : parts is ["false"] ? new LiteralExpression(false)
                 : parts is ["null"] ? new LiteralExpression(null)
                 : new PathExpression(parts.ToArray());
        }
        throw new ChtmlException($"Неочікуваний символ '{c}' у виразі «{text}»", line);
    }

    private void Ws()
    {
        while (_pos < text.Length && char.IsWhiteSpace(text[_pos])) _pos++;
    }

    private bool Take(string token)
    {
        Ws();
        if (string.CompareOrdinal(text, _pos, token, 0, token.Length) != 0) return false;
        _pos += token.Length;
        return true;
    }
}
