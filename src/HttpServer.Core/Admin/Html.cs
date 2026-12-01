using System.Net;
using System.Text;

namespace HttpServer.Core.Admin;

/// <summary>Допоміжні методи HTML-розмітки адмін-панелі: макет сторінки, таблиці, поля форм.</summary>
public static class Html
{
    public static string E(object? s) => WebUtility.HtmlEncode(s?.ToString() ?? "");

    private static readonly (string Href, string Title)[] Menu =
    [
        ("/admin", "Огляд"), ("/admin/sites", "Сайти"), ("/admin/log", "Журнал запитів"),
        ("/admin/stats", "Статистика"), ("/admin/peers", "Вузли P2P"), ("/admin/settings", "Налаштування"),
    ];

    public static string Page(string title, string body, string active, string? message = null, bool error = false)
    {
        var nav = string.Join("", Menu.Select(m =>
            $"<a href=\"{m.Href}\"{(m.Href == active ? " class=\"on\"" : "")}>{E(m.Title)}</a>"));
        var msg = message is null ? "" : $"<div class=\"msg{(error ? " err" : "")}\">{E(message)}</div>";
        return $$"""
            <!DOCTYPE html>
            <html lang="uk"><head><meta charset="utf-8"><title>{{E(title)}} – MiniHttpServer</title><link rel="icon" href="data:,">
            <style>
            body{font-family:-apple-system,Segoe UI,Helvetica,Arial,sans-serif;margin:0;background:#f4f6f9;color:#222}
            header{background:#1f3b5b;color:#fff;padding:10px 24px;display:flex;align-items:center;gap:24px}
            header b{font-size:18px} nav a{color:#cfe0f3;text-decoration:none;margin-right:16px;padding:4px 0}
            nav a.on{color:#fff;border-bottom:2px solid #fff}
            main{padding:20px 24px;max-width:1150px}
            h1{font-size:22px;margin:4px 0 16px} h2{font-size:17px;margin:22px 0 10px}
            table{border-collapse:collapse;background:#fff;width:100%;font-size:13px}
            th,td{border:1px solid #d5dbe3;padding:5px 8px;text-align:left;vertical-align:top}
            th{background:#e8eef5} tr:nth-child(even) td{background:#fafbfd} td{word-break:break-word}
            td:first-child{white-space:nowrap}
            form.card,.card{background:#fff;border:1px solid #d5dbe3;padding:14px 16px;margin:10px 0;border-radius:4px}
            label{display:inline-block;min-width:170px;font-size:13px} .row{margin:6px 0}
            input[type=text],input[type=number],input[type=datetime-local],select{padding:4px 6px;border:1px solid #b9c3cf;border-radius:3px;min-width:240px}
            button,.btn{background:#2e6bb0;color:#fff;border:0;padding:6px 14px;border-radius:3px;cursor:pointer;font-size:13px;text-decoration:none;display:inline-block}
            button.danger{background:#b34040} button.grey{background:#6c7a89}
            .msg{background:#e3f4e1;border:1px solid #9fd29a;padding:8px 12px;margin-bottom:12px}
            .msg.err{background:#fbe5e5;border-color:#e3a0a0}
            .kpi{display:inline-block;background:#fff;border:1px solid #d5dbe3;padding:10px 16px;margin:0 10px 10px 0;min-width:150px}
            .kpi b{display:block;font-size:22px} .bar{background:#2e6bb0;height:12px;display:inline-block}
            .s2{color:#2a7a2a} .s3{color:#2e6bb0} .s4{color:#b36b00} .s5{color:#b34040} td.num{text-align:right}
            </style></head>
            <body><header><b>MiniHttpServer</b><nav>{{nav}}</nav></header>
            <main><h1>{{E(title)}}</h1>{{msg}}{{body}}</main></body></html>
            """;
    }

    public static string Table(IEnumerable<string> headers, IEnumerable<IEnumerable<string>> rows)
    {
        var sb = new StringBuilder("<table><tr>");
        foreach (var h in headers) sb.Append("<th>").Append(E(h)).Append("</th>");
        sb.Append("</tr>");
        int n = 0;
        foreach (var r in rows)
        {
            sb.Append("<tr>");
            foreach (var c in r) sb.Append("<td>").Append(c).Append("</td>");   // комірки – вже готовий HTML
            sb.Append("</tr>");
            n++;
        }
        if (n == 0) sb.Append("<tr><td colspan=\"99\"><i>немає записів</i></td></tr>");
        return sb.Append("</table>").ToString();
    }

    public static string Input(string name, string label, object? value, string type = "text", string extra = "") =>
        $"<div class=\"row\"><label for=\"{name}\">{E(label)}</label>" +
        $"<input type=\"{type}\" id=\"{name}\" name=\"{name}\" value=\"{E(value)}\" {extra}></div>";

    public static string Checkbox(string name, string label, bool on) =>
        $"<div class=\"row\"><label for=\"{name}\">{E(label)}</label>" +
        $"<input type=\"checkbox\" id=\"{name}\" name=\"{name}\" value=\"1\"{(on ? " checked" : "")}></div>";

    public static string Select(string name, string label, IEnumerable<(string Value, string Text)> options, string? selected) =>
        $"<div class=\"row\"><label for=\"{name}\">{E(label)}</label><select id=\"{name}\" name=\"{name}\">" +
        string.Join("", options.Select(o =>
            $"<option value=\"{E(o.Value)}\"{(o.Value == selected ? " selected" : "")}>{E(o.Text)}</option>")) +
        "</select></div>";

    public static string PostButton(string action, string text, string cls, params (string Name, object Value)[] hidden) =>
        $"<form method=\"post\" action=\"{action}\" style=\"display:inline\">" +
        string.Join("", hidden.Select(h => $"<input type=\"hidden\" name=\"{h.Name}\" value=\"{E(h.Value)}\">")) +
        $"<button class=\"{cls}\">{E(text)}</button></form>";

    public static string StatusClass(int code) => $"s{code / 100}";
}
