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
}

public sealed class KyrolusRedisFeatureStore : IKyrolusFeatureStore
{
    private readonly IDatabase _db;
    private readonly string _hashKey;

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
    }

    public async Task<bool?> GetFeatureStateAsync(string featureName, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeFeatureName(featureName);
        var val = await _db.HashGetAsync(_hashKey, normalized).ConfigureAwait(false);
        if (val.HasValue && bool.TryParse(val, out var enabled))
        {
            return enabled;
        }
        return null;
    }

    public async Task SetFeatureStateAsync(string featureName, bool enabled, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeFeatureName(featureName);
        await _db.HashSetAsync(_hashKey, normalized, enabled.ToString()).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, bool>> GetAllStatesAsync(CancellationToken cancellationToken = default)
    {
        var entries = await _db.HashGetAllAsync(_hashKey).ConfigureAwait(false);
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            if (entry.Name.HasValue && entry.Value.HasValue && bool.TryParse(entry.Value, out var enabled))
            {
                result[entry.Name!.ToString().ToLowerInvariant()] = enabled;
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