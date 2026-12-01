using System.Globalization;
using System.Text;

namespace HttpServer.Core.Http;

/// <summary>
/// HTTP-відповідь (продукт шаблону Builder): код стану, заголовки, тіло; запис у потік з'єднання.
/// Створюється через IResponseBuilder / ResponseDirector.
/// </summary>
public sealed class HttpResponse
{
    public int StatusCode { get; set; } = 200;
    public string ReasonPhrase { get; set; } = "OK";
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public byte[] Body { get; set; } = [];

    public async Task WriteToAsync(Stream stream, bool includeBody, CancellationToken ct = default)
    {
        Headers["Content-Length"] = Body.Length.ToString(CultureInfo.InvariantCulture);
        var head = new StringBuilder();
        head.Append("HTTP/1.1 ").Append(StatusCode).Append(' ').Append(ReasonPhrase).Append("\r\n");
        foreach (var (k, v) in Headers) head.Append(k).Append(": ").Append(v).Append("\r\n");
        head.Append("\r\n");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(head.ToString()), ct);
        if (includeBody && Body.Length > 0) await stream.WriteAsync(Body, ct);
        await stream.FlushAsync(ct);
    }
}
