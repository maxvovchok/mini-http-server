using HttpServer.Core.Domain;
using HttpServer.Core.Server.States;

namespace HttpServer.Core.Server.Mediation;

// ==================================================================== події, якими обмінюються колеги
public abstract record ServerEvent
{
    public DateTime At { get; } = DateTime.UtcNow;
}
public sealed record RequestCompleted(RequestLogEntry Entry) : ServerEvent;
public sealed record StateChanged(IServerState From, IServerState To) : ServerEvent;
public sealed record ConnectionRejected(string Remote) : ServerEvent;
public sealed record AlertRaised(string Message) : ServerEvent;
public sealed record AlertCleared(string Message) : ServerEvent;
public sealed record SettingsSaved(ServerSettings Settings) : ServerEvent;
public sealed record SiteChanged(string Action, Site Site) : ServerEvent;
public sealed record FlushLogRequested : ServerEvent;
public sealed record PeerJoined(string Name, string Address, bool Introduced) : ServerEvent;
public sealed record PeerLost(string Name, string Address) : ServerEvent;
public sealed record ConnectionOpened(string Remote) : ServerEvent;
/// <summary>Ланка конвеєра відхилила запит (заборонена адреса, ліміт частоти, недостатні права).</summary>
public sealed record RequestBlocked(string Filter, string Remote, int Status, string Reason) : ServerEvent;
public sealed record AccessRulesChanged(string Description) : ServerEvent;
/// <summary>Дії з обліковими записами: вхід, невдала спроба, вихід, створення, зміна пароля, видалення.</summary>
public sealed record UserActivity(string Login, string Action, string Remote) : ServerEvent;

/// <summary>
/// Посередник (Mediator): колеги не знають один про одного і повідомляють лише посередника,
/// який вирішує, кого і як залучити.
/// </summary>
public interface IServerMediator
{
    void Notify(object sender, ServerEvent e);
}

/// <summary>Базовий клас колеги: знає лише посередника.</summary>
public abstract class Colleague
{
    public IServerMediator? Mediator { get; set; }
    protected void Send(ServerEvent e) => Mediator?.Notify(this, e);
}

/// <summary>
/// Конкретний посередник сервера: уся логіка взаємодії компонентів зібрана в одному місці.
/// </summary>
public sealed class ServerMediator : IServerMediator
{
    private readonly ServerServices _services;
    public RequestLogWriter Logger { get; }
    public LiveStatistics Statistics { get; }
    public ErrorRateWatcher Watcher { get; }
    public EventJournal Journal { get; }
    public ConsoleMonitor? Console { get; }
    /// <summary>Вузол P2P (ЛР9): запускається і зупиняється разом із сервером.</summary>
    public P2P.PeerNodeService? Peers { get; set; }
    /// <summary>Ланка правил доступу: посередник скидає її кеш після зміни правил.</summary>
    public Filters.IpAccessFilter? AccessFilter { get; set; }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _lastBlockNote = new();
    private DateTime _nextRetention = DateTime.MinValue;

    public ServerMediator(ServerServices services, RequestLogWriter logger, LiveStatistics statistics,
                          ErrorRateWatcher watcher, EventJournal journal, ConsoleMonitor? console)
    {
        _services = services;
        (Logger, Statistics, Watcher, Journal, Console) = (logger, statistics, watcher, journal, console);
        foreach (var c in new Colleague?[] { logger, statistics, watcher, journal, console }) if (c is not null) c.Mediator = this;
    }

    /// <summary>Приєднання колеги, створеного поза посередником (хост, адмін-панель).</summary>
    public void Attach(Colleague colleague) => colleague.Mediator = this;

    public void Notify(object sender, ServerEvent e)
    {
        switch (e)
        {
            case RequestCompleted rc:
                if (_services.Settings.LogRequests) Logger.Enqueue(rc.Entry);
                Statistics.Record(rc.Entry);
                Watcher.Observe(rc.Entry);
                Console?.Request(rc.Entry);
                ApplyRetentionIfDue();
                break;
            case ConnectionOpened:
                Statistics.ConnectionOpened();
                break;
            case RequestBlocked rb:
                Statistics.Blocked();
                // у журнал подій – не частіше разу на хвилину для пари (ланка, адреса), щоб атака не витіснила інші події
                var key = rb.Filter + "|" + rb.Remote;
                if (!_lastBlockNote.TryGetValue(key, out var last) || e.At - last > TimeSpan.FromMinutes(1))
                {
                    _lastBlockNote[key] = e.At;
                    Journal.Add(e.At, "захист", $"{rb.Status} для {rb.Remote} ({rb.Filter}): {rb.Reason}");
                    Console?.Warn($"Відхилено запит від {rb.Remote}: {rb.Reason}");
                }
                break;
            case AccessRulesChanged ac:
                AccessFilter?.Invalidate();
                Journal.Add(e.At, "доступ", ac.Description);
                break;
            case UserActivity ua:
                Journal.Add(e.At, "користувачі", $"{ua.Login}: {ua.Action} ({ua.Remote})");
                if (ua.Action.StartsWith("невдал")) Console?.Warn($"Невдала спроба входу «{ua.Login}» з {ua.Remote}");
                break;
            case StateChanged sc:
                Statistics.OnStateChanged(sc.To);
                if (sc.To is StoppedState) Logger.Flush();          // не втратити буфер журналу під час зупинки
                if (sc.To is RunningState && sc.From is StoppedState) { Peers?.Start(); _nextRetention = DateTime.MinValue; }
                if (sc.To is StoppedState) Peers?.Stop();
                Journal.Add(e.At, "стан", $"{sc.From.Name} → {sc.To.Name}");
                Console?.Info($"Стан сервера: {sc.From.Name} → {sc.To.Name}");
                break;
            case ConnectionRejected cr:
                Statistics.Rejected();
                Journal.Add(e.At, "перевантаження", $"відхилено з'єднання від {cr.Remote} (503)");
                break;
            case AlertRaised a:
                Journal.Add(e.At, "тривога", a.Message);
                Console?.Warn(a.Message);
                break;
            case AlertCleared a:
                Journal.Add(e.At, "норма", a.Message);
                Console?.Info(a.Message);
                break;
            case SettingsSaved s:
                Journal.Add(e.At, "налаштування", $"збережено: порт {s.Settings.Port}, режим {s.Settings.Mode} (після перезапуску)");
                Console?.Info("Налаштування збережено в БД");
                break;
            case SiteChanged sc:
                Journal.Add(e.At, "сайти", $"{sc.Action}: «{sc.Site.Name}» ({sc.Site.HostName})");
                break;
            case FlushLogRequested:
                Logger.Flush();
                break;
            case PeerJoined pj:
                Journal.Add(e.At, "p2p", pj.Introduced ? $"дізнались про вузол {pj.Name} ({pj.Address}) від інших вузлів"
                                                        : $"вузол {pj.Name} ({pj.Address}) на зв'язку");
                Console?.Info($"P2P: вузол {pj.Name} {pj.Address}{(pj.Introduced ? " (через обмін списками)" : "")}");
                break;
            case PeerLost pl:
                Journal.Add(e.At, "p2p", $"вузол {pl.Name} ({pl.Address}) недоступний");
                Console?.Warn($"P2P: вузол {pl.Name} {pl.Address} недоступний");
                break;
        }
    }

    /// <summary>Не частіше разу на годину видаляти записи журналу, старші за LogRetentionDays.</summary>
    private void ApplyRetentionIfDue()
    {
        var days = _services.Settings.LogRetentionDays;
        if (days <= 0 || DateTime.UtcNow < _nextRetention) return;
        _nextRetention = DateTime.UtcNow.AddHours(1);
        _ = Task.Run(() =>
        {
            var removed = _services.Log.DeleteOlderThan(DateTime.UtcNow.AddDays(-days));
            if (removed > 0) Journal.Add(DateTime.UtcNow, "журнал", $"видалено {removed} записів, старших за {days} дн.");
        });
    }
}
