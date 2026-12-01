using System.Text;

namespace HttpServer.Core.Chtml;

/// <summary>
/// Розбір chtml у дерево вузлів (Composite). Синтаксис:
/// <code>
///   @Path.To.Value  @(вираз)  @@ (символ @)  @* коментар *@
///   @if (умова) { ... } else if (умова) { ... } else { ... }
///   @foreach (var x in Колекція) { ... @x.Name ... @xIndex ... }
///   @include("partial.chtml")
/// </code>
/// Фігурні дужки в розмітці всередині блоків мають бути парними (як у CSS/JS).
/// </summary>
public sealed class ChtmlParser
{
    private readonly string _src;
    private int _pos;
    private int _line = 1;

    private ChtmlParser(string source) => _src = source;

    public static TemplateDocument Parse(string source, string name = "page")
    {
        var p = new ChtmlParser(source);
        var doc = new TemplateDocument(name) { Line = 1 };
        p.ParseInto(doc, inBlock: false, openLine: 1);
        return doc;
    }

    /// <summary>Читає вузли в контейнер до кінця тексту або до '}' поточного блоку.</summary>
    private void ParseInto(CompositeNode container, bool inBlock, int openLine)
    {
        var text = new StringBuilder();
        int textLine = _line;
        int depth = 0;           // вкладеність фігурних дужок звичайної розмітки всередині блоку

        void FlushText()
        {
            if (text.Length > 0) container.Add(new TextNode(text.ToString()) { Line = textLine });
            text.Clear();
            textLine = _line;
        }

        while (_pos < _src.Length)
        {
            char c = _src[_pos];
            if (inBlock && c == '}' && depth == 0)
            {
                FlushText();
                _pos++;
                return;
            }
            if (inBlock && c == '{') depth++;
            if (inBlock && c == '}') depth--;

            if (c != '@')
            {
                if (c == '\n') _line++;
                text.Append(c);
                _pos++;
                continue;
            }

            // ---- конструкції, що починаються з @
            if (Peek(1) == '@') { text.Append('@'); _pos += 2; continue; }
            if (_pos > 0 && char.IsLetterOrDigit(_src[_pos - 1]) && !StartsKeyword())   // name@host – адреса пошти
            {
                text.Append('@');
                _pos++;
                continue;
            }
            if (Peek(1) == '*')
            {
                int end = _src.IndexOf("*@", _pos + 2, StringComparison.Ordinal);
                if (end < 0) throw new ChtmlException("Незакритий коментар @* … *@", _line);
                Advance(end + 2 - _pos);
                continue;
            }
            FlushText();
            int line = _line;
            if (Keyword("if")) container.Add(ParseIf(line));
            else if (Keyword("foreach")) container.Add(ParseForEach(line));
            else if (Keyword("include")) container.Add(ParseInclude(line));
            else if (Peek(1) == '(')
            {
                _pos += 1;
                container.Add(new ExpressionNode(Expression.Parse(Balanced('(', ')'), line)) { Line = line });
            }
            else if (Peek(1) is { } ch && (char.IsLetter(ch) || ch == '_'))
            {
                _pos++;
                int start = _pos;
                while (_pos < _src.Length && (char.IsLetterOrDigit(_src[_pos]) || _src[_pos] == '_' ||
                       (_src[_pos] == '.' && _pos + 1 < _src.Length && char.IsLetter(_src[_pos + 1])))) _pos++;
                container.Add(new ExpressionNode(Expression.Parse(_src[start.._pos], line)) { Line = line });
            }
            else
            {
                text.Append('@');       // одиночний @ (наприклад, в адресі пошти)
                _pos++;
            }
            textLine = _line;
        }
        if (inBlock) throw new ChtmlException($"Блок, відкритий у рядку {openLine}, не закрито символом '}}'", openLine);
        FlushText();
    }

    private IfNode ParseIf(int line)
    {
        var cond = Expression.Parse(Balanced('(', ')'), line);
        var node = new IfNode(cond) { Line = line };
        ExpectBlock(node.Then, "@if");
        int save = _pos, saveLine = _line;
        SkipWs();
        if (TakeWord("else"))
        {
            SkipWs();
            if (TakeWord("if"))                                     // else if – вкладений IfNode
            {
                SkipWs();
                node.Else.Add(ParseIf(_line));
            }
            else ExpectBlock(node.Else, "else");
        }
        else { _pos = save; _line = saveLine; }
        return node;
    }

    private ForEachNode ParseForEach(int line)
    {
        var head = Balanced('(', ')').Trim();
        var parts = head.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4 || parts[0] != "var" || parts[2] != "in")
            throw new ChtmlException($"Очікувалось @foreach (var x in Колекція), отримано ({head})", line);
        var node = new ForEachNode(parts[1], Expression.Parse(string.Join(' ', parts[3..]), line)) { Line = line };
        ExpectBlock(node, "@foreach");
        return node;
    }

    private IncludeNode ParseInclude(int line)
    {
        var arg = Balanced('(', ')').Trim();
        if (arg.Length < 2 || arg[0] != '"' || arg[^1] != '"') throw new ChtmlException("@include очікує рядок у лапках", line);
        var file = arg[1..^1];
        if (file.Contains("..") || Path.IsPathRooted(file)) throw new ChtmlException($"Недопустимий шлях у @include: {file}", line);
        return new IncludeNode(file) { Line = line };
    }

    private void ExpectBlock(CompositeNode target, string what)
    {
        SkipWs();
        if (_pos >= _src.Length || _src[_pos] != '{') throw new ChtmlException($"Після {what} очікувався '{{'", _line);
        int openLine = _line;
        _pos++;
        ParseInto(target, inBlock: true, openLine);
    }

    /// <summary>@keyword за яким іде пробіл або '(' – перевірка і пропуск.</summary>
    private bool Keyword(string word)
    {
        if (string.CompareOrdinal(_src, _pos + 1, word, 0, word.Length) != 0) return false;
        int after = _pos + 1 + word.Length;
        if (after < _src.Length && (char.IsLetterOrDigit(_src[after]) || _src[after] == '.')) return false;
        _pos = after;
        SkipWs();
        if (_pos >= _src.Length || _src[_pos] != '(') throw new ChtmlException($"Після @{word} очікувалась '('", _line);
        return true;
    }

    private bool StartsKeyword() =>
        new[] { "if", "foreach", "include" }.Any(k => string.CompareOrdinal(_src, _pos + 1, k, 0, k.Length) == 0 &&
            (_pos + 1 + k.Length >= _src.Length || !char.IsLetterOrDigit(_src[_pos + 1 + k.Length])));

    private bool TakeWord(string word)
    {
        if (string.CompareOrdinal(_src, _pos, word, 0, word.Length) != 0) return false;
        int after = _pos + word.Length;
        if (after < _src.Length && char.IsLetterOrDigit(_src[after])) return false;
        _pos = after;
        return true;
    }

    /// <summary>Вміст між парними дужками, починаючи з відкритої в поточній позиції; лапки враховуються.</summary>
    private string Balanced(char open, char close)
    {
        if (_pos >= _src.Length || _src[_pos] != open) throw new ChtmlException($"Очікувалось '{open}'", _line);
        int depth = 0, start = _pos + 1;
        bool quoted = false;
        for (; _pos < _src.Length; _pos++)
        {
            char c = _src[_pos];
            if (c == '\n') _line++;
            if (c == '"') quoted = !quoted;
            if (quoted) continue;
            if (c == open) depth++;
            else if (c == close && --depth == 0)
            {
                var inner = _src[start.._pos];
                _pos++;
                return inner;
            }
        }
        throw new ChtmlException($"Немає закривної '{close}'", _line);
    }

    private char? Peek(int offset) => _pos + offset < _src.Length ? _src[_pos + offset] : null;

    private void SkipWs()
    {
        while (_pos < _src.Length && char.IsWhiteSpace(_src[_pos]))
        {
            if (_src[_pos] == '\n') _line++;
            _pos++;
        }
    }

    private void Advance(int n)
    {
        for (int i = 0; i < n; i++, _pos++) if (_src[_pos] == '\n') _line++;
    }
}
