using HttpServer.Core.Domain;
using HttpServer.Core.Repositories;

namespace HttpServer.Core.Server;

/// <summary>Спільні для всіх частин сервера залежності: репозиторії та поточні налаштування.</summary>
public sealed class ServerServices(
    ISiteRepository sites,
    IRedirectRuleRepository redirects,
    IRequestLogRepository log,
    IPeerRepository peers,
    ISettingsRepository settings,
    IUserRepository users,
    IAccessRuleRepository accessRules)
{
    public ISiteRepository Sites { get; } = sites;
    public IRedirectRuleRepository Redirects { get; } = redirects;
    public IRequestLogRepository Log { get; } = log;
    public IPeerRepository Peers { get; } = peers;
    public ISettingsRepository SettingsRepository { get; } = settings;
    public IUserRepository Users { get; } = users;
    public IAccessRuleRepository AccessRules { get; } = accessRules;

    /// <summary>Налаштування, з якими працює сервер (зміни у БД застосовуються після перезапуску).</summary>
    public ServerSettings Settings { get; set; } = settings.LoadServerSettings();
}

/// <summary>Результат обробки запиту: відповідь, назва обробника і сайт (для журналу).</summary>
public sealed record RouteResult(Http.HttpResponse Response, string Handler, int? SiteId);
