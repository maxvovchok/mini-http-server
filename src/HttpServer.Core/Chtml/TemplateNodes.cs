using System.Collections;
using System.Net;
using System.Text;

namespace HttpServer.Core.Chtml;

/// <summary>
/// Компонент шаблону Composite: спільний інтерфейс для простих (листки) і складених вузлів дерева chtml-сторінки.
/// Клієнт (ChtmlEngine) викликає Render() кореня і не розрізняє, з чого складається дерево.
/// </summary>
public abstract class TemplateNode
{
    public int Line { get; init; }
    public abstract void Render(RenderContext ctx, StringBuilder output);

    /// <summary>Кількість вузлів у піддереві (для діагностики).</summary>
    public virtual int Count() => 1;

    /// <summary>Текстове подання піддерева з відступами (для звіту та налагодження).</summary>
    public virtual void Dump(StringBuilder sb, int depth) => sb.Append(' ', depth * 2).AppendLine(Describe());
    protected abstract string Describe();
}

// ==================================================================== листки
/// <summary>Незмінний фрагмент розмітки.</summary>
public sealed class TextNode(string text) : TemplateNode
{
    public string Text { get; } = text;
    public override void Render(RenderContext ctx, StringBuilder output) => output.Append(Text);
    protected override string Describe()
    {
        var t = Text.Replace("\n", "\\n").Replace("\r", "");
        return $"Text \"{(t.Length > 40 ? t[..40] + "…" : t)}\"";
    }
}

/// <summary>Вираз @Шлях.До.Значення – виводиться HTML-кодованим.</summary>
public sealed class ExpressionNode(Expression expr) : TemplateNode
{
    public override void Render(RenderContext ctx, StringBuilder output) =>
        output.Append(WebUtility.HtmlEncode(RenderContext.Format(expr.Evaluate(ctx))));
    protected override string Describe() => $"Expression @{expr}";
}

/// <summary>Вставка іншого chtml-файлу (часткового шаблону) з каталогу поточної сторінки.</summary>
public sealed class IncludeNode(string file) : TemplateNode
{
    public string File { get; } = file;
    public override void Render(RenderContext ctx, StringBuilder output)
    {
        if (ctx.Depth >= 8) throw new ChtmlException($"Занадто глибока вкладеність @include(\"{File}\")", Line);
        var tree = ctx.LoadPartial(File, Line);
        ctx.Depth++;
        try { tree.Render(ctx, output); }
        finally { ctx.Depth--; }
    }
    protected override string Describe() => $"Include \"{File}\"";
}

// ==================================================================== складені вузли
/// <summary>Складений вузол: зберігає дочірні вузли і делегує їм рендер.</summary>
public class CompositeNode : TemplateNode
{
    private readonly List<TemplateNode> _children = [];
    public IReadOnlyList<TemplateNode> Children => _children;

    public void Add(TemplateNode node) => _children.Add(node);
    public bool Remove(TemplateNode node) => _children.Remove(node);

    public override void Render(RenderContext ctx, StringBuilder output)
    {
        foreach (var child in _children) child.Render(ctx, output);
    }

    public override int Count() => 1 + _children.Sum(c => c.Count());

    public override void Dump(StringBuilder sb, int depth)
    {
        base.Dump(sb, depth);
        foreach (var c in _children) c.Dump(sb, depth + 1);
    }

    protected override string Describe() => "Block";
}

/// <summary>Корінь дерева – уся сторінка.</summary>
public sealed class TemplateDocument(string name) : CompositeNode
{
    public string Name { get; } = name;
    protected override string Describe() => $"Document {Name}";
}

/// <summary>@if (умова) { ... } else { ... } – рендерить одну з двох гілок.</summary>
public sealed class IfNode(Expression condition) : CompositeNode
{
    public CompositeNode Then { get; } = new();
    public CompositeNode Else { get; } = new();

    public override void Render(RenderContext ctx, StringBuilder output) =>
        (RenderContext.IsTrue(condition.Evaluate(ctx)) ? Then : Else).Render(ctx, output);

    public override int Count() => 1 + Then.Count() + Else.Count();

    public override void Dump(StringBuilder sb, int depth)
    {
        sb.Append(' ', depth * 2).AppendLine(Describe());
        sb.Append(' ', depth * 2 + 2).AppendLine("then:");
        foreach (var c in Then.Children) c.Dump(sb, depth + 2);
        if (Else.Children.Count == 0) return;
        sb.Append(' ', depth * 2 + 2).AppendLine("else:");
        foreach (var c in Else.Children) c.Dump(sb, depth + 2);
    }

    protected override string Describe() => $"If ({condition})";
}

/// <summary>@foreach (var x in Колекція) { ... } – рендерить дочірні вузли для кожного елемента.</summary>
public sealed class ForEachNode(string variable, Expression collection) : CompositeNode
{
    public override void Render(RenderContext ctx, StringBuilder output)
    {
        if (collection.Evaluate(ctx) is not IEnumerable items || items is string) return;
        int index = 0;
        foreach (var item in items)
        {
            ctx.Push(variable, item);
            ctx.Push(variable + "Index", ++index);
            try { base.Render(ctx, output); }
            finally { ctx.Pop(); ctx.Pop(); }
        }
    }
    protected override string Describe() => $"ForEach ({variable} in {collection})";
}

public sealed class ChtmlException(string message, int line) : Exception($"Рядок {line}: {message}")
{
    public int Line { get; } = line;
}
