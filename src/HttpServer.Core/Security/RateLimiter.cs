using System.Collections.Concurrent;

namespace HttpServer.Core.Security;

/// <summary>
/// Обмеження частоти запитів за алгоритмом «відро з жетонами» (token bucket) окремо для кожної IP-адреси:
/// відро місткістю Burst поповнюється зі швидкістю PerMinute/60 жетонів за секунду, кожен запит забирає жетон.
/// Порожнє відро – запит відхиляється (429), клієнт отримує час, через який з'явиться жетон.
/// </summary>
public sealed class RateLimiter(Func<(int PerMinute, int Burst)> limits, Func<DateTime>? clock = null)
{
    private sealed class Bucket
    {
        public double Tokens;
        public DateTime Updated;
    }

    private readonly ConcurrentDictionary<string, Bucket> _buckets = new();
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);

    /// <summary>true – запит дозволено; інакше retryAfter – через скільки секунд з'явиться жетон.</summary>
    public bool TryAcquire(string key, out int retryAfterSeconds)
    {
        retryAfterSeconds = 0;
        var (perMinute, burst) = limits();
        if (perMinute <= 0) return true;
        burst = Math.Max(1, burst);
        double rate = perMinute / 60.0;
        var now = _now();
        if (_buckets.Count > 10_000) Prune(now, burst / rate);
        var b = _buckets.GetOrAdd(key, _ => new Bucket { Tokens = burst, Updated = now });
        lock (b)
        {
            b.Tokens = Math.Min(burst, b.Tokens + (now - b.Updated).TotalSeconds * rate);
            b.Updated = now;
            if (b.Tokens >= 1)
            {
                b.Tokens -= 1;
                return true;
            }
            retryAfterSeconds = (int)Math.Ceiling((1 - b.Tokens) / rate);
            return false;
        }
    }

    public int TrackedClients => _buckets.Count;

    /// <summary>Видалити відра, що вже повністю наповнились (клієнт давно не звертався).</summary>
    private void Prune(DateTime now, double fullAfterSeconds)
    {
        foreach (var (key, b) in _buckets)
            if ((now - b.Updated).TotalSeconds > fullAfterSeconds) _buckets.TryRemove(key, out _);
    }
}
