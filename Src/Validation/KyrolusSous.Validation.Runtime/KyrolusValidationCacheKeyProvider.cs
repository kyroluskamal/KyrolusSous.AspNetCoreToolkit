using System.Security.Cryptography;
using System.Text;

namespace KyrolusSous.Validation.Runtime;

/// <summary>
/// Default <see cref="IKyrolusValidationCacheKeyProvider"/>: opts a request into caching only when it implements
/// <see cref="IKyrolusValidationCacheable"/> with a non-blank <see cref="IKyrolusValidationCacheable.CacheKey"/>,
/// a <see cref="IKyrolusValidationCacheable.CacheMode"/> other than <see cref="KyrolusValidationCacheMode.None"/>,
/// and a positive TTL. Registered automatically by <see cref="ServiceCollectionExtensions.AddKyrolusValidationRuntime"/>.
/// </summary>
public sealed class KyrolusValidationCacheKeyProvider : IKyrolusValidationCacheKeyProvider
{
    /// <inheritdoc />
    public KyrolusValidationCacheEntry? GetCacheEntry(object request, KyrolusValidationContext context)
    {
        if (request is not IKyrolusValidationCacheable cacheable
            || string.IsNullOrWhiteSpace(cacheable.CacheKey)
            || cacheable.CacheMode == KyrolusValidationCacheMode.None
            || cacheable.CacheTtl <= TimeSpan.Zero)
            return null;

        var ttl = cacheable.CacheTtl ?? KyrolusValidationCacheDefaults.DefaultTtl;
        var scopedKey = BuildScopedKey(request.GetType(), cacheable.CacheKey, context);
        return new KyrolusValidationCacheEntry(scopedKey, cacheable.CacheMode, ttl);
    }

    private static string BuildScopedKey(Type requestType, string rawKey, KyrolusValidationContext context)
    {
        var sb = new StringBuilder();
        AppendLengthPrefixed(sb, requestType.AssemblyQualifiedName ?? requestType.FullName ?? requestType.Name);
        AppendLengthPrefixed(sb, context.MinimumSeverity?.ToString() ?? string.Empty);

        var ruleSets = context.RuleSets?
            .Where(static r => !string.IsNullOrWhiteSpace(r))
            .Select(static r => r.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static r => r, StringComparer.Ordinal)
            .ToArray() ?? [];
        sb.Append(ruleSets.Length).Append(':');
        foreach (var rs in ruleSets)
            AppendLengthPrefixed(sb, rs);

        var groups = context.Groups?
            .Where(static g => !string.IsNullOrWhiteSpace(g))
            .Select(static g => g.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static g => g, StringComparer.Ordinal)
            .ToArray() ?? [];
        sb.Append(groups.Length).Append(':');
        foreach (var grp in groups)
            AppendLengthPrefixed(sb, grp);

        AppendLengthPrefixed(sb, rawKey);

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return $"val:v1:{Convert.ToHexStringLower(digest)}";
    }

    private static void AppendLengthPrefixed(StringBuilder sb, string value)
        => sb.Append(value.Length).Append(':').Append(value).Append('|');
}
