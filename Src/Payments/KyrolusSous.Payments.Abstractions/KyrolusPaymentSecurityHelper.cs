using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace KyrolusSous.Payments.Abstractions;

public static class KyrolusPaymentSecurityHelper
{
    public static string ValidateAndEscapePathSegment(string? value, string paramName = "id")
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{paramName} must not be null or empty.", paramName);

        if (value.Contains('/', StringComparison.Ordinal)
            || value.Contains('\\', StringComparison.Ordinal)
            || value.Contains('?', StringComparison.Ordinal)
            || value.Contains('#', StringComparison.Ordinal)
            || value.Contains('%', StringComparison.Ordinal)
            || value.Contains("..", StringComparison.Ordinal)
            || value.Any(static c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            throw new ArgumentException($"{paramName} contains invalid path characters.", paramName);
        }

        return Uri.EscapeDataString(value);
    }

    public static string EscapeQueryValue(string? value, string paramName = "value")
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{paramName} must not be null or empty.", paramName);

        if (value.Any(char.IsControl))
            throw new ArgumentException($"{paramName} contains invalid control characters.", paramName);

        return Uri.EscapeDataString(value);
    }

    public static bool TryValidatePathSegment(string? value, out string escaped)
    {
        escaped = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (value.Contains('/', StringComparison.Ordinal)
            || value.Contains('\\', StringComparison.Ordinal)
            || value.Contains('?', StringComparison.Ordinal)
            || value.Contains('#', StringComparison.Ordinal)
            || value.Contains('%', StringComparison.Ordinal)
            || value.Contains("..", StringComparison.Ordinal)
            || value.Any(static c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return false;
        }

        escaped = Uri.EscapeDataString(value);
        return true;
    }

    public static string SanitizeErrorMessage(HttpStatusCode statusCode, string operation)
        => $"{operation} failed with HTTP {(int)statusCode}.";

    public static bool FixedTimeEqualsString(string? expected, string? actual)
    {
        if (expected is null || actual is null) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(actual));
    }

    public static bool IsSafeExternalHttpsUrl(string? url, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)) return false;
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrEmpty(parsed.UserInfo)) return false;

        var host = parsed.DnsSafeHost;
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            if (IsDisallowedIp(ip)) return false;
        }
        else
        {
            try
            {
                var addresses = Dns.GetHostAddresses(host);
                if (addresses.Length == 0 || addresses.Any(IsDisallowedIp))
                    return false;
            }
            catch
            {
                return false;
            }
        }

        uri = parsed;
        return true;
    }

    public static bool IsDisallowedIp(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address)) return true;

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
        {
            return bytes[0] == 0
                || bytes[0] == 10
                || bytes[0] == 127
                || (bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 198 && bytes[1] is 18 or 19)
                || bytes[0] >= 224;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
        {
            return address.Equals(IPAddress.IPv6Any)
                || address.Equals(IPAddress.IPv6Loopback)
                || address.IsIPv6LinkLocal
                || address.IsIPv6Multicast
                || address.IsIPv6SiteLocal
                || (bytes[0] & 0xFE) == 0xFC; // ULA fc00::/7
        }

        return true;
    }

    public static bool IsTimestampFresh(DateTimeOffset timestampUtc, TimeSpan tolerance, DateTimeOffset? now = null)
    {
        if (timestampUtc == DateTimeOffset.MinValue) return false;
        if (tolerance <= TimeSpan.Zero) return true;
        var current = now ?? DateTimeOffset.UtcNow;
        var drift = (current - timestampUtc).Duration();
        return drift <= tolerance;
    }
}
