using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace HttpServer.Core.Http.Building;

/// <summary>
/// Шаблон Builder: покрокове створення HTTP-відповіді. Кроки можна викликати в будь-якому порядку
/// і пропускати; узгодженість перевіряє Build().
/// </summary>
public interface IResponseBuilder
{
    IResponseBuilder Reset();
    IResponseBuilder Status(int code);
    IResponseBuilder Header(string name, string value);
    IResponseBuilder ContentType(string contentType);
    IResponseBuilder Body(byte[] body);
    IResponseBuilder Body(string text);
    IResponseBuilder LastModified(DateTime utc);
    /// <summary>Сильний ETag – хеш тіла (обчислюється під час Build).</summary>
    IResponseBuilder WithETag();
    IResponseBuilder CacheFor(TimeSpan maxAge);
    IResponseBuilder NoCache();
    /// <summary>Стиснути тіло gzip, якщо клієнт його приймає і тіло текстове та досить велике.</summary>
    IResponseBuilder CompressFor(string? acceptEncoding);
    HttpResponse Build();
}

/// <summary>Конкретний будівельник: формує об'єкт HttpResponse, готовий до запису в з'єднання.</summary>
public sealed class HttpResponseBuilder : IResponseBuilder
{
    public const int CompressMinBytes = 1024;

    private int _status;
    private readonly Dictionary<string, string> _headers = new(StringComparer.OrdinalIgnoreCase);
    private byte[] _body = [];
    private bool _etag;
    private bool _compress;

    public HttpResponseBuilder() => Reset();

    public IResponseBuilder Reset()
    {
        _status = 200;
        _headers.Clear();
        _body = [];
        _etag = _compress = false;
        return this;
    }

    public IResponseBuilder Status(int code)
    {
        if (code is < 100 or > 599) throw new ArgumentOutOfRangeException(nameof(code), code, "Код стану має бути 100–599");
        _status = code;
        return this;
    }

    public IResponseBuilder Header(string name, string value)
    {
        if (name.Contains(':') || name.Contains('\n') || value.Contains('\n'))
            throw new ArgumentException($"Некоректний заголовок {name}");      // захист від розщеплення відповіді
        _headers[name] = value;
        return this;
    }

    public IResponseBuilder ContentType(string contentType) => Header("Content-Type", contentType);
    public IResponseBuilder Body(byte[] body) { _body = body; return this; }
    public IResponseBuilder Body(string text) => Body(Encoding.UTF8.GetBytes(text));
    public IResponseBuilder LastModified(DateTime utc) => Header("Last-Modified", utc.ToUniversalTime().ToString("R", CultureInfo.InvariantCulture));
    public IResponseBuilder WithETag() { _etag = true; return this; }
    public IResponseBuilder CacheFor(TimeSpan maxAge) => Header("Cache-Control", $"public, max-age={(int)maxAge.TotalSeconds}");
    public IResponseBuilder NoCache() => Header("Cache-Control", "no-store");

    public IResponseBuilder CompressFor(string? acceptEncoding)
    {
        _compress = acceptEncoding?.Split(',').Any(e => e.Trim().StartsWith("gzip", StringComparison.OrdinalIgnoreCase)) == true;
        return this;
    }

    public HttpResponse Build()
    {
        if (_status is >= 300 and < 400 and not 304 && !_headers.ContainsKey("Location"))
            throw new InvalidOperationException($"Відповідь {_status} вимагає заголовок Location");
        var noBody = _status is 204 or 304 || _status < 200;
        var body = noBody ? [] : _body;
        if (body.Length > 0 && !_headers.ContainsKey("Content-Type")) _headers["Content-Type"] = "application/octet-stream";
        if (_etag && body.Length > 0) _headers["ETag"] = ETagOf(body);

        if (_compress && body.Length >= CompressMinBytes && IsCompressible(_headers.GetValueOrDefault("Content-Type")))
        {
            body = Gzip(body);
            _headers["Content-Encoding"] = "gzip";
            _headers["Vary"] = "Accept-Encoding";
        }

        var response = new HttpResponse { StatusCode = _status, ReasonPhrase = StatusCodes.Reason(_status), Body = body };
        foreach (var (k, v) in _headers) response.Headers[k] = v;
        Reset();                       // будівельник можна використати повторно
        return response;
    }

    public static string ETagOf(byte[] data) => "\"" + Convert.ToHexString(SHA256.HashData(data))[..16].ToLowerInvariant() + "\"";

    private static bool IsCompressible(string? type) =>
        type is not null && (type.StartsWith("text/") || type.Contains("json") || type.Contains("javascript") ||
                             type.Contains("xml") || type.Contains("svg"));

    private static byte[] Gzip(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest)) gz.Write(data);
        return ms.ToArray();
    }
}
