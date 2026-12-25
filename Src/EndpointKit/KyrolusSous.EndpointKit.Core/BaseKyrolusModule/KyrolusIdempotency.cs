using KyrolusSous.Caching.Abstractions;
using System.Collections.Concurrent;

namespace KyrolusSous.EndpointKit.Core.BaseKyrolusModule;

public sealed record KyrolusIdempotencyEntry(object? Value, int StatusCode, string? ContentType);

public interface IKyrolusIdempotencyStore
{
    Task<KyrolusIdempotencyEntry?> GetAsync(string key, CancellationToken cancellationToken = default);
    Task SetAsync(string key, KyrolusIdempotencyEntry entry, TimeSpan ttl, CancellationToken cancellationToken = default);
}

public sealed class KyrolusInMemoryIdempotencyStore : IKyrolusIdempotencyStore
{
    private const int DefaultMaxEntries = 10_000;
    private readonly int maxEntries;
    private readonly ConcurrentDictionary<string, (KyrolusIdempotencyEntry Entry, DateTimeOffset ExpiresAt)> store = new();
    private readonly object trimLock = new();

    public KyrolusInMemoryIdempotencyStore(int maxEntries = DefaultMaxEntries)
    {
        this.maxEntries = maxEntries > 0 ? maxEntries : DefaultMaxEntries;
    }

    public Task<KyrolusIdempotencyEntry?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (!store.TryGetValue(key, out var entry))
        {
            return Task.FromResult<KyrolusIdempotencyEntry?>(null);
        }

        if (entry.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            store.TryRemove(key, out _);
            return Task.FromResult<KyrolusIdempotencyEntry?>(null);
        }

        return Task.FromResult<KyrolusIdempotencyEntry?>(entry.Entry);
    }

    public Task SetAsync(string key, KyrolusIdempotencyEntry entry, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (store.Count >= maxEntries)
        {
            lock (trimLock)
            {
                if (store.Count >= maxEntries)
                {
                    foreach (var (k, v) in store)
                    {
                        if (v.ExpiresAt <= now)
                        {
                            store.TryRemove(k, out _);
                        }
                    }

                    if (store.Count >= maxEntries)
                    {
                        var toRemove = store.OrderBy(kv => kv.Value.ExpiresAt).Take(Math.Max(1, store.Count - maxEntries + 1)).Select(kv => kv.Key).ToList();
                        foreach (var k in toRemove)
                        {
                            store.TryRemove(k, out _);
                        }
                    }
                }
            }
        }

        var expiresAt = now.Add(ttl);
        store[key] = (entry, expiresAt);
        return Task.CompletedTask;
    }
}

public sealed class KyrolusCacheIdempotencyStore : IKyrolusIdempotencyStore
{
    private const string KeyPrefix = "idempotency";
    private static readonly KyrolusInMemoryIdempotencyStore SharedFallback = new();
    private readonly IKyrolusCacheProvider cache;
    private readonly IKyrolusCacheKeyContext? cacheKeyContext;
    private readonly KyrolusInMemoryIdempotencyStore fallback;

    public KyrolusCacheIdempotencyStore(IKyrolusCacheProvider cache, IKyrolusCacheKeyContext? cacheKeyContext = null, KyrolusInMemoryIdempotencyStore? fallback = null)
    {
        this.cache = cache ?? throw new ArgumentNullException(nameof(cache));
        this.cacheKeyContext = cacheKeyContext;
        this.fallback = fallback ?? SharedFallback;
    }

    public Task<KyrolusIdempotencyEntry?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (cache is KyrolusNullCacheProvider)
        {
            return fallback.GetAsync(key, cancellationToken);
        }

        var cacheKey = BuildKey(key);
        return cache.GetAsync<KyrolusIdempotencyEntry>(cacheKey, cancellationToken);
    }

    public Task SetAsync(string key, KyrolusIdempotencyEntry entry, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        if (cache is KyrolusNullCacheProvider)
        {
            return fallback.SetAsync(key, entry, ttl, cancellationToken);
        }

        var options = new KyrolusCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = ttl,
            Region = ResolveRegion(),
            TenantId = cacheKeyContext?.TenantId
        };
        var cacheKey = BuildKey(key);
        return cache.SetAsync(cacheKey, entry, options, cancellationToken);
    }

    private string BuildKey(string key)
    {
        var tenant = cacheKeyContext?.TenantId ?? string.Empty;
        var scope = cacheKeyContext?.ScopeKey ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(scope) || !string.IsNullOrWhiteSpace(tenant))
        {
            return $"{KeyPrefix}:t={Uri.EscapeDataString(tenant)}:s={Uri.EscapeDataString(scope)}:{key}";
        }

        return $"{KeyPrefix}:{key}";
    }

    private string? ResolveRegion()
    {
        if (!string.IsNullOrWhiteSpace(cacheKeyContext?.Region)) return cacheKeyContext.Region;
        if (!string.IsNullOrWhiteSpace(cacheKeyContext?.ScopeKey)) return cacheKeyContext.ScopeKey;
        return cacheKeyContext?.TenantId;
    }
}
