using System.Collections.Concurrent;
using KyrolusSous.FeatureManagement.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace KyrolusSous.FeatureManagement.Redis;

public sealed class KyrolusRedisFeatureStoreOptions
{
    public const string DefaultKeyPrefix = "kyrolus:features";

    public string KeyPrefix { get; set; } = DefaultKeyPrefix;
    public string? ApplicationName { get; set; }
    public string? TenantId { get; set; }
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromSeconds(30);
}

public sealed class KyrolusRedisFeatureStore : IKyrolusFeatureStore
{
    private readonly record struct CacheEntry(bool? Value, DateTimeOffset ExpiresAtUtc);

    private readonly IDatabase _db;
    private readonly string _hashKey;
    private readonly TimeSpan _cacheDuration;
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
    }

    public async Task<bool?> GetFeatureStateAsync(string featureName, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeFeatureName(featureName);
        if (_cacheDuration > TimeSpan.Zero &&
            _cache.TryGetValue(normalized, out var entry) &&
            entry.ExpiresAtUtc > DateTimeOffset.UtcNow)
        {
            return entry.Value;
        }

        var val = await _db.HashGetAsync(_hashKey, normalized).ConfigureAwait(false);
        bool? result = val.HasValue && bool.TryParse(val, out var enabled) ? enabled : null;

        if (_cacheDuration > TimeSpan.Zero)
        {
            _cache[normalized] = new CacheEntry(result, DateTimeOffset.UtcNow.Add(_cacheDuration));
        }

        return result;
    }

    public async Task SetFeatureStateAsync(string featureName, bool enabled, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeFeatureName(featureName);
        await _db.HashSetAsync(_hashKey, normalized, enabled.ToString()).ConfigureAwait(false);

        if (_cacheDuration > TimeSpan.Zero)
        {
            _cache[normalized] = new CacheEntry(enabled, DateTimeOffset.UtcNow.Add(_cacheDuration));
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
        var expiresAt = _cacheDuration > TimeSpan.Zero ? DateTimeOffset.UtcNow.Add(_cacheDuration) : DateTimeOffset.MinValue;

        foreach (var entry in entries)
        {
            if (entry.Name.HasValue && entry.Value.HasValue && bool.TryParse(entry.Value, out var enabled))
            {
                var key = entry.Name!.ToString().ToLowerInvariant();
                result[key] = enabled;
                if (_cacheDuration > TimeSpan.Zero)
                {
                    _cache[key] = new CacheEntry(enabled, expiresAt);
                }
            }
        }

        return result;
    }

    private static string NormalizeFeatureName(string featureName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(featureName);
        return featureName.Trim().ToLowerInvariant();
    }

    private static string BuildHashKey(KyrolusRedisFeatureStoreOptions options)
    {
        var prefix = string.IsNullOrWhiteSpace(options.KeyPrefix)
            ? KyrolusRedisFeatureStoreOptions.DefaultKeyPrefix
            : options.KeyPrefix.Trim().TrimEnd(':');

        var parts = new List<string> { prefix };
        if (!string.IsNullOrWhiteSpace(options.ApplicationName))
        {
            parts.Add(options.ApplicationName.Trim().ToLowerInvariant());
        }

        if (!string.IsNullOrWhiteSpace(options.TenantId))
        {
            parts.Add(options.TenantId.Trim().ToLowerInvariant());
        }

        parts.Add("states");
        return string.Join(':', parts);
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