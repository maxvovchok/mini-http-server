using System.Collections.Concurrent;
using System.Security.Cryptography;
using HttpServer.Core.Domain;

namespace HttpServer.Core.Security;

/// <summary>Сесія користувача адмін-панелі.</summary>
public sealed record Session(string Token, int UserId, string Login, UserRole Role, DateTime CreatedAt)
{
    public DateTime ExpiresAt { get; set; }
    public bool IsAdmin => Role == UserRole.Admin;
}

/// <summary>
/// Сесії адмін-панелі в пам'яті сервера. Ідентифікатор – 256 випадкових біт (cookie MHS_SESSION);
/// термін дії ковзний: кожне звернення продовжує сесію на SessionTimeout.
/// Також рахує невдалі спроби входу з IP-адреси: після MaxFailures спроб вхід блокується на LockoutTime.
/// </summary>
public sealed class SessionStore(Func<TimeSpan> timeout, Func<DateTime>? clock = null)
{
    public const string CookieName = "MHS_SESSION";
    public const int MaxFailures = 5;
    public static readonly TimeSpan LockoutTime = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Session> _sessions = new();
    private readonly ConcurrentDictionary<string, (int Count, DateTime Until)> _failures = new();
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);

    public int Count => _sessions.Count;

    public Session Create(AdminUser user)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var s = new Session(token, user.Id, user.Login, user.Role, _now()) { ExpiresAt = _now() + timeout() };
        _sessions[token] = s;
        return s;
    }

    /// <summary>Чинна сесія за ідентифікатором (з продовженням терміну) або null.</summary>
    public Session? Get(string? token)
    {
        if (string.IsNullOrEmpty(token) || !_sessions.TryGetValue(token, out var s)) return null;
        if (s.ExpiresAt <= _now())
        {
            _sessions.TryRemove(token, out _);
            return null;
        }
        s.ExpiresAt = _now() + timeout();
        return s;
    }

    public void Remove(string? token)
    {
        if (token is not null) _sessions.TryRemove(token, out _);
    }

    /// <summary>Завершити всі сесії користувача (зміна пароля, видалення, блокування).</summary>
    public void RemoveUser(int userId)
    {
        foreach (var (token, s) in _sessions)
            if (s.UserId == userId) _sessions.TryRemove(token, out _);
    }

    public IReadOnlyList<Session> Active() => _sessions.Values.Where(s => s.ExpiresAt > _now()).OrderBy(s => s.CreatedAt).ToList();

    // ---------------------------------------------------------------- захист від підбору пароля
    public bool IsLockedOut(string ip) => _failures.TryGetValue(ip, out var f) && f.Count >= MaxFailures && f.Until > _now();

    public void RegisterFailure(string ip) =>
        _failures.AddOrUpdate(ip, _ => (1, _now() + LockoutTime),
            (_, f) => f.Until <= _now() ? (1, _now() + LockoutTime) : (f.Count + 1, _now() + LockoutTime));

    public void ResetFailures(string ip) => _failures.TryRemove(ip, out _);
}
