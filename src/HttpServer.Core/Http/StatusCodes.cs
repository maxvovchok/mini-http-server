namespace HttpServer.Core.Http;

/// <summary>Коди стану HTTP: фраза причини (RFC 9110) і опис українською для сторінок помилок.</summary>
public static class StatusCodes
{
    public static string Reason(int code) => code switch
    {
        200 => "OK", 201 => "Created", 204 => "No Content", 206 => "Partial Content",
        301 => "Moved Permanently", 302 => "Found", 303 => "See Other", 304 => "Not Modified",
        307 => "Temporary Redirect", 308 => "Permanent Redirect",
        400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed",
        408 => "Request Timeout", 413 => "Content Too Large", 416 => "Range Not Satisfiable",
        429 => "Too Many Requests", 431 => "Request Header Fields Too Large",
        500 => "Internal Server Error", 501 => "Not Implemented", 502 => "Bad Gateway",
        503 => "Service Unavailable", 505 => "HTTP Version Not Supported",
        _ => "Unknown",
    };

    public static string Description(int code) => code switch
    {
        400 => "Сервер не зміг розібрати запит.",
        403 => "Доступ до ресурсу заборонено.",
        404 => "Запитаний ресурс не знайдено.",
        405 => "Метод не дозволений для цього ресурсу.",
        408 => "Клієнт не надіслав запит вчасно.",
        416 => "Запитаний діапазон байтів виходить за межі файлу.",
        429 => "Забагато запитів. Повторіть пізніше.",
        500 => "Під час обробки запиту сталася внутрішня помилка сервера.",
        501 => "Метод запиту не підтримується сервером.",
        503 => "Сервер тимчасово не обслуговує запити.",
        _ => Reason(code),
    };
}

/// <summary>Тип вмісту (Content-Type) за розширенням файлу.</summary>
public static class MimeTypes
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".htm"] = "text/html; charset=utf-8",
        [".chtml"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8", [".json"] = "application/json; charset=utf-8",
        [".txt"] = "text/plain; charset=utf-8", [".xml"] = "application/xml; charset=utf-8",
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif",
        [".svg"] = "image/svg+xml", [".ico"] = "image/x-icon", [".webp"] = "image/webp",
        [".pdf"] = "application/pdf", [".zip"] = "application/zip", [".woff2"] = "font/woff2",
    };

    public static string For(string path) =>
        Map.TryGetValue(Path.GetExtension(path), out var t) ? t : "application/octet-stream";
}
