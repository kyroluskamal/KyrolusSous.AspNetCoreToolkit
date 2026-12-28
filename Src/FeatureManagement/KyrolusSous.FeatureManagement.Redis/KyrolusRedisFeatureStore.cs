using System.Collections.Concurrent;
using KyrolusSous.FeatureManagement.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace KyrolusSous.FeatureManagement.Redis;

public sealed class KyrolusRedisFeatureStoreOptions
{
    public const string DefaultKeyPrefix = "kyrolus:features";
    public const int DefaultMaxCacheEntries = 10_000;

    public string KeyPrefix { get; set; } = DefaultKeyPrefix;
    public string? ApplicationName { get; set; }
    public string? TenantId { get; set; }
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromSeconds(30);
    public int MaxCacheEntries { get; set; } = DefaultMaxCacheEntries;
    public bool CacheNegativeLookups { get; set; } = false;
}

public sealed class KyrolusRedisFeatureStore : IKyrolusFeatureStore
{
    private readonly record struct CacheEntry(bool? Value, DateTimeOffset ExpiresAtUtc);

    private readonly IDatabase _db;
    private readonly string _hashKey;
    private readonly TimeSpan _cacheDuration;
    private readonly int _maxCacheEntries;
    private readonly bool _cacheNegativeLookups;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);

    public KyrolusRedisFeatureStore(
        IConnectionMultiplexer redis,
        IOptions<KyrolusRedisFeatureStoreOptions>? options = null)
        : this(redis, options?.Value)
    {
    }

    public KyrolusRedisFeatureStore(
        IConnectionMultiplexer redis,
        KyrolusRedisFeatureStoreOptions? options)
    {
        _db = (redis ?? throw new ArgumentNullException(nameof(redis))).GetDatabase();
        var resolved = options ?? new KyrolusRedisFeatureStoreOptions();
        _hashKey = BuildHashKey(resolved);
        _cacheDuration = resolved.CacheDuration > TimeSpan.Zero ? resolved.CacheDuration : TimeSpan.Zero;
        _maxCacheEntries = resolved.MaxCacheEntries > 0 ? resolved.MaxCacheEntries : KyrolusRedisFeatureStoreOptions.DefaultMaxCacheEntries;
        _cacheNegativeLookups = resolved.CacheNegativeLookups;
    }

    public async Task<bool?> GetFeatureStateAsync(string featureName, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeFeatureName(featureName);
        var now = DateTimeOffset.UtcNow;
        if (_cacheDuration > TimeSpan.Zero &&
            _cache.TryGetValue(normalized, out var entry) &&
            entry.ExpiresAtUtc > now)
        {
            return entry.Value;
        }

        var val = await _db.HashGetAsync(_hashKey, normalized).ConfigureAwait(false);
        bool? result = val.HasValue && bool.TryParse(val, out var enabled) ? enabled : null;

        if (_cacheDuration > TimeSpan.Zero && (result.HasValue || _cacheNegativeLookups))
        {
            SetCacheEntry(normalized, result, now.Add(_cacheDuration), now);
        }

        return result;
    }

    public async Task SetFeatureStateAsync(string featureName, bool enabled, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeFeatureName(featureName);
        await _db.HashSetAsync(_hashKey, normalized, enabled.ToString()).ConfigureAwait(false);

        if (_cacheDuration > TimeSpan.Zero)
        {
            var now = DateTimeOffset.UtcNow;
            SetCacheEntry(normalized, enabled, now.Add(_cacheDuration), now);
        }
    }

    public async Task RemoveFeatureStateAsync(string featureName, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeFeatureName(featureName);
        await _db.HashDeleteAsync(_hashKey, normalized).ConfigureAwait(false);
        _cache.TryRemove(normalized, out _);
    }

    public async Task<IReadOnlyDictionary<string, bool>> GetAllStatesAsync(CancellationToken cancellationToken = default)
    {
        var entries = await _db.HashGetAllAsync(_hashKey).ConfigureAwait(false);
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var now = DateTimeOffset.UtcNow;
        var expiresAt = _cacheDuration > TimeSpan.Zero ? now.Add(_cacheDuration) : DateTimeOffset.MinValue;

        foreach (var entry in entries)
        {
            if (entry.Name.HasValue && entry.Value.HasValue && bool.TryParse(entry.Value, out var enabled))
            {
                var key = entry.Name!.ToString().ToLowerInvariant();
                result[key] = enabled;
                if (_cacheDuration > TimeSpan.Zero)
                {
                    SetCacheEntry(key, enabled, expiresAt, now);
                }
            }
        }

        return result;
    }

    private void SetCacheEntry(string key, bool? value, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        if (!_cache.ContainsKey(key) && _cache.Count >= _maxCacheEntries)
        {
            foreach (var kvp in _cache)
            {
                if (kvp.Value.ExpiresAtUtc <= now)
                {
                    _cache.TryRemove(kvp.Key, out _);
                }
            }

            if (_cache.Count >= _maxCacheEntries)
            {
                return;
            }
        }

        _cache[key] = new CacheEntry(value, expiresAt);
    }

    private static string NormalizeFeatureName(string featureName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(featureName);
        return featureName.Trim().ToLowerInvariant();
    }

    private static string ValidateNamespaceSegment(string value, string paramName)
    {
        var trimmed = value.Trim().ToLowerInvariant();
        if (trimmed.Contains(':') || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException($"Redis feature namespace segment '{paramName}' must not contain ':' or control characters.", paramName);
        }

        return trimmed;
    }

    private static string BuildHashKey(KyrolusRedisFeatureStoreOptions options)
    {
        var prefix = string.IsNullOrWhiteSpace(options.KeyPrefix)
            ? KyrolusRedisFeatureStoreOptions.DefaultKeyPrefix
            : options.KeyPrefix.Trim().TrimEnd(':');

        var appSegment = string.IsNullOrWhiteSpace(options.ApplicationName)
            ? "_"
            : ValidateNamespaceSegment(options.ApplicationName, nameof(options.ApplicationName));
        var tenantSegment = string.IsNullOrWhiteSpace(options.TenantId)
            ? "_"
            : ValidateNamespaceSegment(options.TenantId, nameof(options.TenantId));

        return $"{prefix}:app:{appSegment}:tenant:{tenantSegment}:states";
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKyrolusRedisFeatureStore(
        this IServiceCollection services,
        Action<KyrolusRedisFeatureStoreOptions>? configure = null)
    {
        var optionsBuilder = services.AddOptions<KyrolusRedisFeatureStoreOptions>();
        if (configure is not null)
        {
            optionsBuilder.Configure(configure);
        }

        services.AddSingleton<IKyrolusFeatureStore, KyrolusRedisFeatureStore>();
        return services;
    }
}