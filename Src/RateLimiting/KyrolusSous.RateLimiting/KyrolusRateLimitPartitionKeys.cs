namespace KyrolusSous.RateLimiting;

/// <summary>
/// Utility helper providing standardized partition key resolvers for ASP.NET Core RateLimiter policies.
/// Facilitates client partitioning across Network, Identity, Routing, Security, Payload, Protocol,
/// Client Hints, Hyperscale Architecture, AI Gateways, FinTech, gRPC, Database Topology, IoT, and Zero-Trust in enterprise multi-tenant reverse proxies.
/// </summary>
public static partial class KyrolusRateLimitPartitionKeys
{
    internal const int MaxSegmentLength = 64;
    internal const int MaxPartitionKeyLength = 256;

    /// <summary>
    /// Normalizes a string segment into a safe identifier suitable for composite partition keys.
    /// Allows only lowercase ASCII alphanumeric characters, underscores, and hyphens, bounded to <paramref name="maxLength"/>.
    /// </summary>
    /// <param name="segment">The raw input string segment.</param>
    /// <param name="maxLength">Maximum length of the sanitized segment. Defaults to <see cref="MaxSegmentLength"/>.</param>
    /// <returns>A sanitized string containing only lowercase ASCII alphanumeric characters, underscores, and hyphens.</returns>
    internal static string SanitizeSegment(string segment, int maxLength = MaxSegmentLength)
    {
        if (string.IsNullOrWhiteSpace(segment) || maxLength <= 0)
            return string.Empty;

        var trimmed = segment.Trim();
        var cap = Math.Min(trimmed.Length, maxLength);
        var sb = new StringBuilder(cap);
        var prevUnderscore = false;

        for (var i = 0; i < trimmed.Length && sb.Length < maxLength; i++)
        {
            var c = trimmed[i];
            if (c >= 'A' && c <= 'Z')
            {
                c = (char)(c + 32);
            }

            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-')
            {
                sb.Append(c);
                prevUnderscore = false;
            }
            else if (c == '_' || c == '/' || c == ':' || c == ' ' || c == '.')
            {
                if (!prevUnderscore && sb.Length > 0)
                {
                    sb.Append('_');
                    prevUnderscore = true;
                }
            }
            // All other characters (including control chars, newlines, non-ASCII, delimiters) are dropped.
        }

        while (sb.Length > 0 && sb[^1] == '_')
            sb.Length--;

        return sb.ToString();
    }

    /// <summary>
    /// Computes a fixed-length lowercase SHA-256 hex digest prefix for high-cardinality or sensitive inputs
    /// (such as API keys, session cookies, or idempotency keys) so raw secrets are never retained in partition keys.
    /// </summary>
    internal static string HashPartitionSegment(string raw, int hexLength = 16)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        var hex = Convert.ToHexStringLower(bytes);
        return hexLength >= hex.Length ? hex : hex[..hexLength];
    }

    /// <summary>
    /// Bounds an already-constructed partition key so oversized strings cannot inflate the rate limiter table.
    /// Strips control characters and hashes keys exceeding <paramref name="maxLength"/>.
    /// </summary>
    internal static string GuardPartitionKey(string? key, int maxLength = MaxPartitionKeyLength)
    {
        if (string.IsNullOrWhiteSpace(key))
            return "unknown";

        var trimmed = key.Trim();
        if (trimmed.Length > maxLength)
            return $"hk_{HashPartitionSegment(trimmed)}";

        var hasControl = false;
        for (var i = 0; i < trimmed.Length; i++)
        {
            if (char.IsControl(trimmed[i]))
            {
                hasControl = true;
                break;
            }
        }

        if (!hasControl)
            return trimmed;

        var sb = new StringBuilder(trimmed.Length);
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (!char.IsControl(c))
                sb.Append(c);
        }

        return sb.Length == 0 ? "unknown" : sb.ToString();
    }

    /// <summary>
    /// Returns <c>true</c> only when a non-null <paramref name="isTrustedProxy"/> predicate approves the direct connecting remote IP.
    /// Fails closed to <c>false</c>.
    /// </summary>
    internal static bool IsTrustedProxy(HttpContext context, Func<IPAddress, bool>? isTrustedProxy)
    {
        if (isTrustedProxy is null)
            return false;

        var remoteIp = context.Connection.RemoteIpAddress;
        return remoteIp is not null && isTrustedProxy(remoteIp);
    }

    /// <summary>
    /// Walks a comma-separated forwarded IP header right-to-left, skipping trusted proxy addresses,
    /// and returns the rightmost untrusted valid client IP (preventing leftmost-header spoofing behind appending proxies).
    /// </summary>
    internal static IPAddress? ExtractRightmostUntrustedIp(string rawHeader, Func<IPAddress, bool> isTrustedProxy)
    {
        var entries = rawHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IPAddress? fallbackValid = null;

        for (var i = entries.Length - 1; i >= 0; i--)
        {
            if (!IPAddress.TryParse(entries[i], out var ip))
                return null; // Malformed entry: fail closed

            fallbackValid = ip;
            if (!isTrustedProxy(ip))
                return ip;
        }

        return fallbackValid;
    }

    /// <summary>
    /// Escapes occurrences of <paramref name="delimiter"/> and backslash inside a composite key segment
    /// so distinct inputs cannot collide after joining.
    /// </summary>
    internal static string EscapeCompositePart(string part, string delimiter)
    {
        var safe = GuardPartitionKey(part, MaxSegmentLength * 2);
        if (delimiter.Length == 0)
            return safe;

        var escaped = safe.Replace("\\", "\\\\", StringComparison.Ordinal);
        return escaped.Replace(delimiter, "\\" + delimiter, StringComparison.Ordinal);
    }

    /// <summary>
    /// Safely parses a non-negative ASCII integer from a header/query value, rejecting Unicode digits and negatives.
    /// </summary>
    internal static bool TryParseNonNegativeInt(string? raw, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 10)
            return false;

        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (c < '0' || c > '9')
                return false;
        }

        return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
