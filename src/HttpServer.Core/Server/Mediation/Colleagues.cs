using System.Collections.Concurrent;
using HttpServer.Core.Domain;
using HttpServer.Core.Repositories;
using HttpServer.Core.Server.States;

namespace HttpServer.Core.Server.Mediation;

/// <summary>
/// Запис журналу запитів у БД пакетами у фоновому потоці: потоки обробки запитів не чекають на диск.
/// </summary>
public sealed class RequestLogWriter : Colleague, IDisposable
{
    private readonly IRequestLogRepository _repo;
    private readonly ConcurrentQueue<RequestLogEntry> _queue = new();
    private readonly Timer _timer;
    private readonly object _flushLock = new();
    public long Written { get; private set; }

    public RequestLogWriter(IRequestLogRepository repo, TimeSpan interval)
    {
        _repo = repo;
        _timer = new Timer(_ => Flush(), null, interval, interval);
    }

    public int Pending => _queue.Count;
    public void Enqueue(RequestLogEntry e) => _queue.Enqueue(e);

    public void Flush()
    {
        lock (_flushLock)
        {
            while (_queue.TryDequeue(out var e))
            {
                try { _repo.Add(e); Written++; }
                catch (Exception) { /* збій БД не зупиняє сервер */ }
            }
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        Flush();
    }
}

/// <summary>Статистика в пам'яті від моменту запуску: лічильники і запити за останню хвилину.</summary>
public sealed class LiveStatistics : Colleague
{
    private readonly object _lock = new();
    private readonly Queue<DateTime> _lastMinute = new();
    private long _total, _errors, _bytes, _rejected;
    public DateTime? RunningSince { get; private set; }

    public void Record(RequestLogEntry e)
    {
        lock (_lock)
        {
            _total++;
            _bytes += e.BytesSent;
            if (e.StatusCode >= 400) _errors++;
            _lastMinute.Enqueue(e.Timestamp);
            Trim(e.Timestamp);
        }
    }

    public void Rejected() => Interlocked.Increment(ref _rejected);

    private long _connections, _blocked;
    /// <summary>Відкрито TCP-з'єднань (з keep-alive їх менше, ніж запитів).</summary>
    public long Connections => Interlocked.Read(ref _connections);
    /// <summary>Запитів, відхилених ланками захисту (403 за IP, 429, недостатні права).</summary>
    public long BlockedCount => Interlocked.Read(ref _blocked);
    public void ConnectionOpened() => Interlocked.Increment(ref _connections);
    public void Blocked() => Interlocked.Increment(ref _blocked);

    public void OnStateChanged(IServerState state)
    {
        lock (_lock)
        {
            if (state is RunningState && RunningSince is null) RunningSince = DateTime.UtcNow;
            if (state is StoppedState) RunningSince = null;
        }
    }

    public (long Total, long Errors, long Bytes, long Rejected, int LastMinute) Snapshot()
    {
        lock (_lock)
        {
            Trim(DateTime.UtcNow);
            return (_total, _errors, _bytes, Interlocked.Read(ref _rejected), _lastMinute.Count);
        }
    }

    private void Trim(DateTime now)
    {
        while (_lastMinute.Count > 0 && now - _lastMinute.Peek() > TimeSpan.FromMinutes(1)) _lastMinute.Dequeue();
    }
}

/// <summary>
/// Сторож частки помилок: якщо серед останніх Window запитів частка 5xx (або 4xx+5xx) перевищує поріг,
/// через посередника піднімається тривога; коли частка падає нижче – тривога знімається.
/// </summary>
public sealed class ErrorRateWatcher(int window = 20, double threshold = 0.5) : Colleague
{
    private readonly Queue<bool> _recent = new();
    private readonly object _lock = new();
    public bool Alarm { get; private set; }

    public void Observe(RequestLogEntry e)
    {
        ServerEvent? toSend = null;
        lock (_lock)
        {
            _recent.Enqueue(e.StatusCode >= 400);
            if (_recent.Count > window) _recent.Dequeue();
            if (_recent.Count < window) return;
            double rate = _recent.Count(x => x) / (double)_recent.Count;
            if (!Alarm && rate >= threshold)
            {
                Alarm = true;
                toSend = new AlertRaised($"Частка помилок {rate:P0} серед останніх {window} запитів (поріг {threshold:P0})");
            }
            else if (Alarm && rate < threshold / 2)
            {
                Alarm = false;
                toSend = new AlertCleared($"Частка помилок знизилась до {rate:P0}");
            }
        }
        if (toSend is not null) Send(toSend);
    }
}

/// <summary>Журнал подій сервера для адмін-панелі (останні N записів).</summary>
public sealed class EventJournal(int capacity = 50) : Colleague
{
    private readonly LinkedList<(DateTime At, string Kind, string Text)> _items = new();

    public void Add(DateTime at, string kind, string text)
    {
        lock (_items)
        {
            _items.AddFirst((at, kind, text));
            while (_items.Count > capacity) _items.RemoveLast();
        }
    }

    public IReadOnlyList<(DateTime At, string Kind, string Text)> Recent(int n)
    {
        lock (_items) return _items.Take(n).ToList();
    }
}

/// <summary>Вивід у консоль (рядок на кожен запит і службові повідомлення).</summary>
public sealed class ConsoleMonitor(TextWriter output) : Colleague
{
    private readonly object _lock = new();

    public void Request(RequestLogEntry e) => Write(
        $"{e.Timestamp.ToLocalTime():HH:mm:ss} {e.ClientAddress,-15} {e.Method,-5} {e.Path,-30} {e.StatusCode} " +
        $"{e.BytesSent,7} B {e.DurationMs,7:0.0} ms [{e.Handler}]");

    public void Info(string text) => Write($"{DateTime.Now:HH:mm:ss} * {text}");
    public void Warn(string text) => Write($"{DateTime.Now:HH:mm:ss} ! {text}");

    private void Write(string line)
    {
        lock (_lock) output.WriteLine(line);
    }
}
