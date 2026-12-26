using System.Text;

namespace HttpServer.Core.Http;

/// <summary>
/// Послідовне читання запитів з одного TCP-з'єднання (HTTP/1.1 keep-alive і конвеєрні запити).
/// Байти, прочитані з мережі понад поточний запит (початок наступного), зберігаються і
/// використовуються під час читання наступного запиту.
/// </summary>
public sealed class HttpConnectionReader(Stream stream)
{
    private byte[] _pending = [];

    /// <summary>Чи надійшов хоча б один байт поточного запиту (відрізняє простій з'єднання від повільного клієнта).</summary>
    public bool RequestStarted { get; private set; }

    /// <summary>Кількість уже прочитаних запитів.</summary>
    public int RequestsRead { get; private set; }

    /// <summary>Наступний запит або null, якщо клієнт закрив з'єднання між запитами.</summary>
    public async Task<HttpRequest?> ReadAsync(string remoteAddress, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var head = new MemoryStream();
        head.Write(_pending);
        _pending = [];
        RequestStarted = head.Length > 0;
        var terminator = HttpRequestParser.HeaderTerminator.ToArray();
        int headerEnd = HttpRequestParser.Find(head.GetBuffer(), (int)head.Length, terminator);
        while (headerEnd < 0)
        {
            int n = await stream.ReadAsync(buffer, ct);
            if (n == 0)
            {
                if (head.Length == 0) return null;
                throw new HttpParseException("З'єднання закрито до кінця заголовків");
            }
            RequestStarted = true;
            head.Write(buffer, 0, n);
            if (head.Length > HttpRequestParser.MaxHeaderBytes + 4)
                throw new HttpParseException("Заголовки запиту занадто великі", 431);
            headerEnd = HttpRequestParser.Find(head.GetBuffer(), (int)head.Length, terminator);
        }

        var all = head.GetBuffer();
        var (method, target, version, headers) = HttpRequestParser.ParseHeadText(Encoding.ASCII.GetString(all, 0, headerEnd));
        int contentLength = HttpRequestParser.BodyLength(headers);

        // тіло: частина вже могла надійти разом із заголовками; зайве (наступний запит) – у _pending
        int bodyStart = headerEnd + 4;
        int available = (int)head.Length - bodyStart;
        var body = new byte[contentLength];
        int already = Math.Min(available, contentLength);
        Array.Copy(all, bodyStart, body, 0, already);
        if (available > contentLength) _pending = all[(bodyStart + contentLength)..(int)head.Length];
        while (already < contentLength)
        {
            int n = await stream.ReadAsync(body.AsMemory(already, contentLength - already), ct);
            if (n == 0) throw new HttpParseException("З'єднання закрито до кінця тіла запиту");
            already += n;
        }
        RequestsRead++;
        return HttpRequestParser.BuildRequest(method, target, version, headers, body, remoteAddress);
    }
}
