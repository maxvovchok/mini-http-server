namespace HttpServer.Core.Domain;

/// <summary>Умови вибірки журналу запитів (усі поля необов'язкові).</summary>
public sealed class RequestLogFilter
{
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public int? SiteId { get; set; }
    public int? StatusCode { get; set; }
    public string? Method { get; set; }
    public string? PathContains { get; set; }
    /// <summary>Не показувати записи цього обробника (напр. "admin" – запити до адмін-панелі).</summary>
    public string? ExcludeHandler { get; set; }
    public int Limit { get; set; } = 100;
}

/// <summary>Агрегована статистика запитів за період.</summary>
public sealed class RequestStatistics
{
    public long TotalRequests { get; init; }
    public long TotalBytes { get; init; }
    public double AverageDurationMs { get; init; }
    public double MaxDurationMs { get; init; }
    public IReadOnlyDictionary<int, long> ByStatus { get; init; } = new Dictionary<int, long>();
    public IReadOnlyDictionary<string, long> ByMethod { get; init; } = new Dictionary<string, long>();
    public IReadOnlyList<(string Path, long Count)> TopPaths { get; init; } = [];

    /// <summary>Частка відповідей з кодами 4xx і 5xx.</summary>
    public double ErrorRate => TotalRequests == 0 ? 0
        : ByStatus.Where(p => p.Key >= 400).Sum(p => p.Value) / (double)TotalRequests;
}
