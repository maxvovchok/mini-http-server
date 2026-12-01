using HttpServer.Core.Domain;

namespace HttpServer.Core.Repositories;

/// <summary>Читання і збереження типізованих налаштувань через ISettingsRepository.</summary>
public static class SettingsExtensions
{
    public static ServerSettings LoadServerSettings(this ISettingsRepository repo) =>
        ServerSettings.FromPairs(repo.GetAll());

    public static void SaveServerSettings(this ISettingsRepository repo, ServerSettings settings)
    {
        foreach (var (key, value) in settings.ToPairs()) repo.Set(key, value);
    }
}
