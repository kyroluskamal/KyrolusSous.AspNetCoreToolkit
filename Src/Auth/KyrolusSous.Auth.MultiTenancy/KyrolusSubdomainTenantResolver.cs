using Microsoft.AspNetCore.Http;

namespace KyrolusSous.Auth.MultiTenancy;

/// <summary>
/// Resolves tenant ID from the first subdomain segment (e.g. <c>acme.api.example.com</c> -> <c>acme</c>),
/// safely filtering out reserved infrastructure subdomains (e.g. <c>www</c>, <c>api</c>, <c>admin</c>).
/// </summary>
public sealed class KyrolusSubdomainTenantResolver : IKyrolusTenantResolver
{
    private static readonly HashSet<string> DefaultReserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "www", "api", "admin", "app", "mail", "staging", "dev", "test", "gateway", "proxy"
    };

    private readonly HashSet<string> _reserved;
    private readonly string[] _allowedBaseSuffixes;

    /// <summary>
    /// Initializes a new instance of the <see cref="KyrolusSubdomainTenantResolver"/> class.
    /// </summary>
    /// <param name="reservedSubdomains">Optional custom collection of reserved subdomain prefixes to ignore.</param>
    /// <param name="allowedBaseDomains">Optional allowlist of authoritative base domains (e.g. <c>"example.com"</c>).</param>
    public KyrolusSubdomainTenantResolver(
        IEnumerable<string>? reservedSubdomains = null,
        IEnumerable<string>? allowedBaseDomains = null)
    {
        _reserved = reservedSubdomains != null
            ? new HashSet<string>(reservedSubdomains, StringComparer.OrdinalIgnoreCase)
            : DefaultReserved;

        _allowedBaseSuffixes = allowedBaseDomains?
            .Where(static d => !string.IsNullOrWhiteSpace(d))
            .Select(static d =>
            {
                var trimmed = d.Trim().TrimStart('.');
                return trimmed.Length > 0 ? "." + trimmed : string.Empty;
            })
            .Where(static s => s.Length > 1)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];
    }

    /// <inheritdoc />
    public ValueTask<string?> ResolveTenantIdAsync(HttpContext httpContext)
    {
        // Authenticated callers must resolve tenancy from their verified claims, not an untrusted Host header.
        if (httpContext.User?.Identity is { IsAuthenticated: true })
        {
            return ValueTask.FromResult<string?>(null);
        }

        var host = httpContext.Request.Host.Host;
        if (string.IsNullOrWhiteSpace(host) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            System.Net.IPAddress.TryParse(host, out _))
        {
            return ValueTask.FromResult<string?>(null);
        }

        if (_allowedBaseSuffixes.Length > 0 && !MatchesAllowedBaseDomain(host))
        {
            return ValueTask.FromResult<string?>(null);
        }

        var parts = host.Split('.');
        if (parts.Length >= 3)
        {
            var subdomain = parts[0].Trim();
            if (!_reserved.Contains(subdomain) && KyrolusTenantIdValidator.IsValid(subdomain))
            {
                return ValueTask.FromResult<string?>(subdomain);
            }
        }

        return ValueTask.FromResult<string?>(null);
    }

    private bool MatchesAllowedBaseDomain(string host)
    {
        for (var i = 0; i < _allowedBaseSuffixes.Length; i++)
        {
            var suffix = _allowedBaseSuffixes[i];
            if (host.Length > suffix.Length && host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
