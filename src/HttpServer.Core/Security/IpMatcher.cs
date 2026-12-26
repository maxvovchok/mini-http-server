using System.Net;
using System.Net.Sockets;

namespace HttpServer.Core.Security;

/// <summary>Перевірка, чи належить IP-адреса до шаблону: окрема адреса, підмережа CIDR або «*».</summary>
public static class IpMatcher
{
    public static bool IsValidPattern(string pattern) => pattern == "*" || TryParse(pattern, out _, out _);

    public static bool Matches(string pattern, string address)
    {
        if (pattern == "*") return true;
        if (!IPAddress.TryParse(address, out var ip) || !TryParse(pattern, out var network, out var prefix)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != network.AddressFamily) return false;
        var a = ip.GetAddressBytes();
        var n = network.GetAddressBytes();
        int full = prefix / 8, rest = prefix % 8;
        for (int i = 0; i < full; i++) if (a[i] != n[i]) return false;
        if (rest == 0) return true;
        int mask = 0xFF << (8 - rest) & 0xFF;
        return (a[full] & mask) == (n[full] & mask);
    }

    private static bool TryParse(string pattern, out IPAddress network, out int prefix)
    {
        var parts = pattern.Trim().Split('/');
        network = IPAddress.None;
        prefix = 0;
        if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out var addr)) return false;
        if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
        int max = addr.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        prefix = max;
        if (parts.Length == 2 && (!int.TryParse(parts[1], out prefix) || prefix < 0 || prefix > max)) return false;
        network = addr;
        return true;
    }
}
