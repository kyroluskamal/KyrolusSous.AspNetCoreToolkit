namespace KyrolusSous.Caching.Redis;

/// <summary>
/// Implements ASP.NET Core 7/8/9/10 <see cref="IOutputCacheStore"/> backed by Redis with atomic Lua tag-based invalidation.
/// </summary>
/// <remarks>
/// <b>Real-World Use Case (Full HTTP Response Output Caching):</b>
/// Allows decorating controller endpoints or Minimal APIs with <c>[OutputCache(Duration = 60, Tags = ["blog"])]</c>.
/// The entire HTTP response (headers, status code, JSON/HTML body) is stored in Redis. 
/// Subsequent HTTP GET requests are served directly from Redis in 1 millisecond without executing controller code or database queries.
/// Calling <c>IOutputCacheStore.EvictByTagAsync("blog")</c> instantly evicts all cached blog pages.
/// </remarks>
public sealed class KyrolusRedisOutputCacheStore : IOutputCacheStore
{
    private const string TagInvalidationScript =
        "local tagKey = KEYS[1] " +
        "local entryTagsPrefix = ARGV[1] " +
        "local keys = redis.call('SMEMBERS', tagKey) " +
        "for i=1,#keys do " +
        "  local key = keys[i] " +
        "  local entryTagsKey = entryTagsPrefix .. key " +
        "  local tagKeys = redis.call('SMEMBERS', entryTagsKey) " +
        "  for j=1,#tagKeys do " +
        "    redis.call('SREM', tagKeys[j], key) " +
        "  end " +
        "  redis.call('DEL', entryTagsKey) " +
        "  redis.call('DEL', key) " +
        "end " +
        "redis.call('DEL', tagKey) " +
        "return #keys";

    private readonly IConnectionMultiplexer multiplexer;
    private readonly IDatabase database;
    private readonly IKyrolusCacheKeyFactory keyFactory;
    private readonly KyrolusRedisCacheOptions options;

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusRedisOutputCacheStore"/>.
    /// </summary>
    /// <param name="multiplexer">The active Redis connection multiplexer.</param>
    /// <param name="keyFactory">Optional key factory.</param>
    /// <param name="options">Optional Redis options.</param>
    public KyrolusRedisOutputCacheStore(
        IConnectionMultiplexer multiplexer,
        IKyrolusCacheKeyFactory? keyFactory = null,
        KyrolusRedisCacheOptions? options = null)
    {
        this.multiplexer = multiplexer ?? throw new ArgumentNullException(nameof(multiplexer));
        this.database = multiplexer.GetDatabase();
        this.options = options ?? new KyrolusRedisCacheOptions();
        if (this.options.EnableEncryption)
        {
            throw new InvalidOperationException(
                "KyrolusRedisOutputCacheStore does not support EnableEncryption. Disable encryption on this store or encrypt payloads before caching.");
        }

        this.keyFactory = keyFactory ?? new KyrolusCacheKeyFactory(this.options.KeyPrefix);
    }

    private (string? Region, string? TenantId) ResolveNamespace()
    {
        var region = options.DefaultRegion;
        var tenantId = options.DefaultTenantId;
        if (options.RequireRegion && string.IsNullOrWhiteSpace(region))
        {
            throw new InvalidOperationException("Region is required for output cache operations.");
        }

        if (options.RequireTenantId && string.IsNullOrWhiteSpace(tenantId))
        {
            throw new InvalidOperationException("TenantId is required for output cache operations.");
        }

        return (region, tenantId);
    }

    /// <inheritdoc />
    public async ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();

        var (region, tenantId) = ResolveNamespace();
        var resolvedKey = keyFactory.BuildKey($"output:{key}", region, tenantId);
        var value = await database.StringGetAsync(resolvedKey, options.ReadCommandFlags).ConfigureAwait(false);
        return value.IsNull ? null : (byte[]?)value;
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        cancellationToken.ThrowIfCancellationRequested();

        var (region, tenantId) = ResolveNamespace();
        var resolvedKey = keyFactory.BuildKey($"output:{key}", region, tenantId);
        await database.StringSetAsync(resolvedKey, value, validFor, flags: options.WriteCommandFlags).ConfigureAwait(false);

        if (tags is { Length: > 0 })
        {
            var entryTagsKey = (RedisKey)keyFactory.BuildEntryTagsKey(resolvedKey);
            foreach (var tag in tags)
            {
                var tagKey = keyFactory.BuildTagKey($"output:tag:{tag}", region, tenantId);
                await database.SetAddAsync(tagKey, (RedisValue)resolvedKey.ToString(), options.WriteCommandFlags).ConfigureAwait(false);
                var existingTtl = await database.KeyTimeToLiveAsync(tagKey, options.ReadCommandFlags).ConfigureAwait(false);
                if (!existingTtl.HasValue || validFor > existingTtl.Value)
                {
                    await database.KeyExpireAsync(tagKey, validFor, options.WriteCommandFlags).ConfigureAwait(false);
                }

                await database.SetAddAsync(entryTagsKey, (RedisValue)tagKey.ToString(), options.WriteCommandFlags).ConfigureAwait(false);
            }
            await database.KeyExpireAsync(entryTagsKey, validFor, options.WriteCommandFlags).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        cancellationToken.ThrowIfCancellationRequested();

        var (region, tenantId) = ResolveNamespace();
        var tagKey = keyFactory.BuildTagKey($"output:tag:{tag}", region, tenantId);
        const string sentinel = "__kyrolus_entry_key__";
        var template = keyFactory.BuildEntryTagsKey(sentinel);
        var entryTagsPrefix = template.EndsWith(sentinel, StringComparison.Ordinal)
            ? template[..^sentinel.Length]
            : template;
        await database.ScriptEvaluateAsync(
            TagInvalidationScript,
            [tagKey],
            [(RedisValue)entryTagsPrefix],
            options.WriteCommandFlags).ConfigureAwait(false);
    }
}
