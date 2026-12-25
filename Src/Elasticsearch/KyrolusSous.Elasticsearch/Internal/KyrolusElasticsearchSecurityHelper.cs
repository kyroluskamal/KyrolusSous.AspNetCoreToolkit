using System.Text;
using System.Text.RegularExpressions;

namespace KyrolusSous.Elasticsearch;

/// <summary>
/// Centralized security helpers for Elasticsearch index scoping, input validation,
/// log sanitization, and sensitive-data redaction.
/// </summary>
internal static partial class KyrolusElasticsearchSecurityHelper
{
    private const int MaxTenantIdLength = 63;
    private const int MaxIndexNameLength = 255;

    private static readonly string[] SensitiveKeyFragments =
    [
        "password", "passwd", "pwd", "secret", "token", "apikey", "api_key",
        "authorization", "auth", "cookie", "set-cookie", "credential", "bearer",
        "privatekey", "private_key", "ssn", "creditcard", "cardnumber", "cvv"
    ];

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9_-]{0,62}$", RegexOptions.Compiled)]
    private static partial Regex ValidTenantIdRegex();

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9_-]*$", RegexOptions.Compiled)]
    private static partial Regex ValidSingleIndexRegex();

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9_*-]*$", RegexOptions.Compiled)]
    private static partial Regex ValidIndexPatternRegex();

    public static string ValidateAndNormalizeTenantId(string? tenantId)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw new InvalidOperationException(
                "Multi-tenancy is enabled for Elasticsearch, but no tenant identifier was resolved.");
        }

        var trimmed = tenantId.Trim();
        if (trimmed.Length > MaxTenantIdLength || !ValidTenantIdRegex().IsMatch(trimmed))
        {
            throw new ArgumentException(
                "Tenant identifier contains invalid characters or exceeds maximum length.",
                nameof(tenantId));
        }

        return trimmed.ToLowerInvariant();
    }

    public static string ValidateSingleIndexName(string rawName, string paramName = "indexName")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawName, paramName);

        var trimmed = rawName.Trim();
        if (trimmed.Length > MaxIndexNameLength || !ValidSingleIndexRegex().IsMatch(trimmed))
        {
            throw new ArgumentException(
                $"Invalid Elasticsearch identifier for '{paramName}'. Only ASCII letters, digits, '-' and '_' are allowed, starting with a letter or digit.",
                paramName);
        }

        return trimmed.ToLowerInvariant();
    }

    public static string ValidateIndexPattern(
        string indexPattern,
        string? requiredPrefix,
        string? requiredSuffix,
        string paramName = "indexPattern")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(indexPattern, paramName);

        var trimmed = indexPattern.Trim().ToLowerInvariant();
        if (trimmed.Length > MaxIndexNameLength || !ValidIndexPatternRegex().IsMatch(trimmed))
        {
            throw new ArgumentException(
                $"Invalid Elasticsearch index pattern for '{paramName}'. Wildcards cannot be standalone and commas, exclusions, paths, or special characters are rejected.",
                paramName);
        }

        if (!string.IsNullOrWhiteSpace(requiredPrefix))
        {
            var normalizedPrefix = requiredPrefix.Trim().ToLowerInvariant();
            if (!trimmed.StartsWith(normalizedPrefix, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Index pattern must start with the configured prefix '{StripControlCharacters(normalizedPrefix)}'.",
                    paramName);
            }
        }

        if (!string.IsNullOrWhiteSpace(requiredSuffix))
        {
            var normalizedSuffix = requiredSuffix.Trim().ToLowerInvariant();
            if (!trimmed.EndsWith(normalizedSuffix, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Index pattern must end with the configured suffix '{StripControlCharacters(normalizedSuffix)}'.",
                    paramName);
            }
        }

        return trimmed;
    }

    public static string ResolveScopedIndexName(
        string rawName,
        KyrolusElasticsearchOptions options,
        IKyrolusTenantProvider? tenantProvider,
        bool allowExplicitTenantFallback = false,
        string? explicitTenantId = null,
        string paramName = "indexName")
    {
        var normalizedName = ValidateSingleIndexName(rawName, paramName);

        if (options.EnableMultiTenancy)
        {
            if (options.TenantIsolationMode != TenantIsolationMode.IndexPerTenant)
            {
                throw new NotSupportedException(
                    $"Tenant isolation mode '{options.TenantIsolationMode}' is not supported. Use '{nameof(TenantIsolationMode.IndexPerTenant)}' to guarantee tenant isolation.");
            }

            var candidateTenant = tenantProvider?.CurrentTenantId;
            if (string.IsNullOrWhiteSpace(candidateTenant) && allowExplicitTenantFallback)
            {
                candidateTenant = explicitTenantId;
            }

            var tenantId = ValidateAndNormalizeTenantId(candidateTenant);
            normalizedName = $"{tenantId}_{normalizedName}";
        }

        var prefix = (options.IndexPrefix ?? string.Empty).Trim().ToLowerInvariant();
        var suffix = (options.IndexSuffix ?? string.Empty).Trim().ToLowerInvariant();
        return $"{prefix}{normalizedName}{suffix}";
    }

    public static string ResolveTenantPrefix(
        KyrolusElasticsearchOptions options,
        IKyrolusTenantProvider? tenantProvider)
    {
        var prefix = (options.IndexPrefix ?? string.Empty).Trim().ToLowerInvariant();
        if (!options.EnableMultiTenancy)
        {
            return prefix;
        }

        if (options.TenantIsolationMode != TenantIsolationMode.IndexPerTenant)
        {
            throw new NotSupportedException(
                $"Tenant isolation mode '{options.TenantIsolationMode}' is not supported. Use '{nameof(TenantIsolationMode.IndexPerTenant)}'.");
        }

        var tenantId = ValidateAndNormalizeTenantId(tenantProvider?.CurrentTenantId);
        return $"{prefix}{tenantId}_";
    }

    public static string StripControlCharacters(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        StringBuilder? sb = null;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsControl(c))
            {
                sb ??= new StringBuilder(value.Length);
                if (sb.Length == 0 && i > 0)
                {
                    sb.Append(value, 0, i);
                }
                sb.Append(' ');
            }
            else if (sb is not null)
            {
                sb.Append(c);
            }
        }

        return sb?.ToString() ?? value;
    }

    public static string FormatSafeError(Elastic.Transport.Products.Elasticsearch.ElasticsearchResponse response)
    {
        var status = response.ElasticsearchServerError?.Status
            ?? response.ApiCallDetails?.HttpStatusCode;
        var errorType = StripControlCharacters(response.ElasticsearchServerError?.Error?.Type);

        if (status.HasValue && !string.IsNullOrWhiteSpace(errorType))
        {
            return $"HTTP {status.Value} ({errorType})";
        }

        if (status.HasValue)
        {
            return $"HTTP {status.Value}";
        }

        return !string.IsNullOrWhiteSpace(errorType) ? errorType : "Elasticsearch request failed";
    }

    public static Dictionary<string, object> RedactMetadata(Dictionary<string, object>? metadata)
    {
        if (metadata is null || metadata.Count == 0)
        {
            return [];
        }

        var sanitized = new Dictionary<string, object>(metadata.Count, metadata.Comparer);
        foreach (var (key, value) in metadata)
        {
            if (IsSensitiveKey(key))
            {
                sanitized[key] = "[REDACTED]";
            }
            else if (value is string str)
            {
                sanitized[key] = StripControlCharacters(str);
            }
            else
            {
                sanitized[key] = value;
            }
        }

        return sanitized;
    }

    public static bool IsSensitiveKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var lower = key.ToLowerInvariant();
        foreach (var fragment in SensitiveKeyFragments)
        {
            if (lower.Contains(fragment, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static void ValidateEndpointUri(Uri uri, KyrolusElasticsearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri)
        {
            throw new InvalidOperationException("Elasticsearch endpoint URL must be an absolute URI.");
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Unsupported Elasticsearch URL scheme '{uri.Scheme}'. Only 'https' (or 'http' when explicitly permitted) is supported.");
        }

        if (options.AllowInsecureHttp)
        {
            return;
        }

        var hasCredentials = !string.IsNullOrWhiteSpace(options.ApiKey)
            || (!string.IsNullOrWhiteSpace(options.Username) && !string.IsNullOrWhiteSpace(options.Password));

        if (!uri.IsLoopback || hasCredentials)
        {
            throw new InvalidOperationException(
                "Plaintext HTTP is disallowed for non-loopback Elasticsearch endpoints or when credentials (ApiKey/Username/Password) are configured. Use 'https://' or set AllowInsecureHttp = true explicitly.");
        }
    }

    public static void ValidateFieldName<TDocument>(string fieldName, string paramName = "fieldName")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName, paramName);

        var prop = typeof(TDocument).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(p => string.Equals(p.Name, fieldName, StringComparison.OrdinalIgnoreCase));

        if (prop is null)
        {
            throw new ArgumentException(
                $"Field '{StripControlCharacters(fieldName)}' does not exist on document type '{typeof(TDocument).Name}'.",
                paramName);
        }
    }
}
