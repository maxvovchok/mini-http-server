using System.Buffers.Binary;
using System.Text.Json;

namespace HttpServer.Core.P2P;

/// <summary>Адреса й ім'я вузла мережі серверів.</summary>
public sealed record NodeInfo(string Name, string Address, int PeerPort, int HttpPort)
{
    public string Key => $"{Address}:{PeerPort}";
}

/// <summary>Короткий стан вузла для статистики мережі.</summary>
public sealed record NodeStats(string State, double UptimeSeconds, long Requests, long Errors, long Bytes, int LastMinute,
                               int Sites, int Peers);

/// <summary>
/// Повідомлення протоколу вузлів. Типи: HELLO → WELCOME (знайомство + обмін списками вузлів),
/// STATS → STATS_REPLY, GET_FILE → FILE, ERROR.
/// </summary>
public sealed class PeerMessage
{
    public string Type { get; set; } = "";
    public NodeInfo? From { get; set; }
    public List<NodeInfo>? Peers { get; set; }
    public NodeStats? Stats { get; set; }
    public string? Host { get; set; }
    public string? Path { get; set; }
    public bool Found { get; set; }
    public string? ContentType { get; set; }
    /// <summary>Вміст файлу в base64.</summary>
    public string? Data { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// Кадрування повідомлень у TCP-потоці: 4 байти довжини (big-endian) + JSON у UTF-8.
/// </summary>
public static class PeerProtocol
{
    public const int MaxMessageBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task WriteAsync(Stream s, PeerMessage m, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(m, Json);
        var head = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(head, body.Length);
        await s.WriteAsync(head, ct);
        await s.WriteAsync(body, ct);
        await s.FlushAsync(ct);
    }

    public static async Task<PeerMessage?> ReadAsync(Stream s, CancellationToken ct)
    {
        var head = new byte[4];
        if (!await ReadExactly(s, head, ct)) return null;
        int len = BinaryPrimitives.ReadInt32BigEndian(head);
        if (len <= 0 || len > MaxMessageBytes) throw new InvalidDataException($"Некоректна довжина повідомлення: {len}");
        var body = new byte[len];
        if (!await ReadExactly(s, body, ct)) throw new EndOfStreamException("Повідомлення обірвано");
        return JsonSerializer.Deserialize<PeerMessage>(body, Json);
    }

    private static async Task<bool> ReadExactly(Stream s, byte[] buf, CancellationToken ct)
    {
        int got = 0;
        while (got < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(got), ct);
            if (n == 0) return got == 0 ? false : throw new EndOfStreamException();
            got += n;
        }
        return true;
    }
}
