using System.Globalization;
using System.Security.Cryptography;

namespace HttpServer.Core.Security;

/// <summary>
/// Хешування паролів PBKDF2-HMAC-SHA256 з випадковою сіллю. Формат рядка в БД:
/// <c>pbkdf2-sha256$ітерацій$сіль(base64)$хеш(base64)</c> – параметри зберігаються разом із хешем,
/// тому кількість ітерацій можна збільшувати без втрати старих паролів.
/// </summary>
public static class PasswordHasher
{
    public const int Iterations = 100_000;
    private const int SaltBytes = 16, HashBytes = 32;
    private const string Scheme = "pbkdf2-sha256";

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"{Scheme}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>Перевірка пароля; порівняння за сталий час (не видає, на якому байті розбіжність).</summary>
    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != Scheme ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations)) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }

    /// <summary>Вимоги до пароля: щонайменше 8 символів, літери і цифри.</summary>
    public static string? Validate(string? password) =>
        password is null || password.Length < 8 ? "пароль має містити щонайменше 8 символів"
        : !password.Any(char.IsLetter) || !password.Any(char.IsDigit) ? "пароль має містити літери і цифри"
        : null;

    /// <summary>Випадковий пароль для першого запуску.</summary>
    public static string Generate(int length = 14)
    {
        const string alphabet = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var chars = new char[length];
        for (int i = 0; i < length; i++) chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        chars[^1] = (char)('2' + RandomNumberGenerator.GetInt32(8));      // гарантовано є цифра
        return new string(chars);
    }
}
