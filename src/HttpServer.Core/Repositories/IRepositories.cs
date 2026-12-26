using HttpServer.Core.Domain;

namespace HttpServer.Core.Repositories;

/// <summary>
/// Шаблон Repository: колекцієподібний доступ до збережених сутностей.
/// Бізнес-логіка сервера працює лише з цими інтерфейсами і не знає, що під ними SQLite.
/// </summary>
public interface IRepository<TEntity, TKey>
{
    TEntity? GetById(TKey id);
    IReadOnlyList<TEntity> GetAll();
    TKey Add(TEntity entity);
    bool Update(TEntity entity);
    bool Delete(TKey id);
}

public interface ISiteRepository : IRepository<Site, int>
{
    /// <summary>Сайт для заголовка Host (без порту); якщо точного збігу немає – сайт "*".</summary>
    Site? FindByHost(string host);
}

public interface IRedirectRuleRepository : IRepository<RedirectRule, int>
{
    IReadOnlyList<RedirectRule> GetBySite(int siteId);
    RedirectRule? Find(int siteId, string path);
}

public interface IRequestLogRepository : IRepository<RequestLogEntry, long>
{
    IReadOnlyList<RequestLogEntry> Query(RequestLogFilter filter);
    RequestStatistics GetStatistics(DateTime? from = null, DateTime? to = null);
    int DeleteOlderThan(DateTime moment);
}

public interface IPeerRepository : IRepository<PeerNode, int>
{
    PeerNode? Find(string address, int port);
}

public interface IUserRepository : IRepository<AdminUser, int>
{
    AdminUser? FindByLogin(string login);
    int Count();
}

public interface IAccessRuleRepository : IRepository<AccessRule, int>
{
    /// <summary>Правила в порядку перевірки (пріоритет, потім id).</summary>
    IReadOnlyList<AccessRule> GetOrdered();
}

public interface ISettingsRepository
{
    string? Get(string key);
    void Set(string key, string value);
    IReadOnlyDictionary<string, string> GetAll();
}
