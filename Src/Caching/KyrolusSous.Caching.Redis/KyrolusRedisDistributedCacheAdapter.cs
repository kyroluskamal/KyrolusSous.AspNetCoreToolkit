using System.Buffers;

namespace KyrolusSous.Caching.Redis;

/// <summary>
/// Adapts the Kyrolus Redis Cache infrastructure to Microsoft's <see cref="IDistributedCache"/> and
/// <see cref="IBufferDistributedCache"/> interfaces (enabling zero-copy L2 buffer support for .NET 11 <c>HybridCache</c>).
/// </summary>
/// <remarks>
/// <b>Real-World Use Case (ASP.NET Core HybridCache, Session State &amp; Identity):</b>
/// Allows <c>HybridCache</c>, <c>app.UseSession()</c>, distributed Identity tokens, and ASP.NET Data Protection keys
/// to leverage the underlying Kyrolus Redis connection seamlessly with buffer-writer efficiency and no duplicate connections.
/// </remarks>
public sealed class KyrolusRedisDistributedCacheAdapter : IBufferDistributedCache
{
    private const string SlidingSuffix = ":sliding";
    private readonly IConnectionMultiplexer multiplexer;
    private readonly IDatabase database;
    private readonly IKyrolusCacheKeyFactory keyFactory;
    private readonly KyrolusRedisCacheOptions options;

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusRedisDistributedCacheAdapter"/>.
    /// </summary>
    /// <param name="multiplexer">The Redis connection multiplexer.</param>
    /// <param name="keyFactory">Optional key factory.</param>
    /// <param name="options">Optional Redis cache options.</param>
    public KyrolusRedisDistributedCacheAdapter(
        IConnectionMultiplexer multiplexer,
        IKyrolusCacheKeyFactory? keyFactory = null,
        KyrolusRedisCacheOptions? options = null)
    {
        this.multiplexer = multiplexer ?? throw new ArgumentNullException(nameof(multiplexer));
        this.database = multiplexer.GetDatabase();
        this.options = options ?? new KyrolusRedisCacheOptions();
        this.keyFactory = keyFactory ?? new KyrolusCacheKeyFactory(this.options.KeyPrefix);
    }

    /// <inheritdoc />
    public byte[]? Get(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var resolvedKey = keyFactory.BuildKey(key);
        var value = database.StringGet(resolvedKey, options.ReadCommandFlags);
        if (value.IsNull) return null;
        RefreshSliding(resolvedKey);
        return (byte[]?)value;
    }

    /// <inheritdoc />
    public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        token.ThrowIfCancellationRequested();
        var resolvedKey = keyFactory.BuildKey(key);
        var value = await database.StringGetAsync(resolvedKey, options.ReadCommandFlags).ConfigureAwait(false);
        if (value.IsNull) return null;
        await RefreshSlidingAsync(resolvedKey, token).ConfigureAwait(false);
        return (byte[]?)value;
    }

    /// <inheritdoc />
    public void Set(string key, byte[] value, DistributedCacheEntryOptions entryOptions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(entryOptions);

        var resolvedKey = keyFactory.BuildKey(key);
        var ttl = GetExpiration(entryOptions);

        database.StringSet(resolvedKey, value, ttl, flags: options.WriteCommandFlags);

        if (entryOptions.SlidingExpiration is { } sliding)
        {
            var slidingKey = keyFactory.BuildKey($"{key}{SlidingSuffix}");
            database.StringSet(slidingKey, sliding.Ticks, ttl, flags: options.WriteCommandFlags);
        }
    }

    /// <inheritdoc />
    public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions entryOptions, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(entryOptions);
        token.ThrowIfCancellationRequested();

        var resolvedKey = keyFactory.BuildKey(key);
        var ttl = GetExpiration(entryOptions);

        await database.StringSetAsync(resolvedKey, value, ttl, flags: options.WriteCommandFlags).ConfigureAwait(false);

        if (entryOptions.SlidingExpiration is { } sliding)
        {
            var slidingKey = keyFactory.BuildKey($"{key}{SlidingSuffix}");
            await database.StringSetAsync(slidingKey, sliding.Ticks, ttl, flags: options.WriteCommandFlags).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Refresh(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var resolvedKey = keyFactory.BuildKey(key);
        RefreshSliding(resolvedKey);
    }

    /// <inheritdoc />
    public async Task RefreshAsync(string key, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        token.ThrowIfCancellationRequested();
        var resolvedKey = keyFactory.BuildKey(key);
        await RefreshSlidingAsync(resolvedKey, token).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var resolvedKey = keyFactory.BuildKey(key);
        var slidingKey = keyFactory.BuildKey($"{key}{SlidingSuffix}");
        database.KeyDelete([resolvedKey, slidingKey], options.WriteCommandFlags);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(string key, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        token.ThrowIfCancellationRequested();
        var resolvedKey = keyFactory.BuildKey(key);
        var slidingKey = keyFactory.BuildKey($"{key}{SlidingSuffix}");
        await database.KeyDeleteAsync([resolvedKey, slidingKey], options.WriteCommandFlags).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public bool TryGet(string key, IBufferWriter<byte> destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(destination);

        var resolvedKey = keyFactory.BuildKey(key);
        var value = database.StringGet(resolvedKey, options.ReadCommandFlags);
        if (value.IsNull) return false;

        WriteRedisValue(value, destination);
        RefreshSliding(resolvedKey);
        return true;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryGetAsync(string key, IBufferWriter<byte> destination, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(destination);
        token.ThrowIfCancellationRequested();

        var resolvedKey = keyFactory.BuildKey(key);
        var value = await database.StringGetAsync(resolvedKey, options.ReadCommandFlags).ConfigureAwait(false);
        if (value.IsNull) return false;

        WriteRedisValue(value, destination);
        await RefreshSlidingAsync(resolvedKey, token).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public void Set(string key, ReadOnlySequence<byte> value, DistributedCacheEntryOptions entryOptions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(entryOptions);

        var resolvedKey = keyFactory.BuildKey(key);
        var ttl = GetExpiration(entryOptions);

        if (value.IsSingleSegment)
        {
            database.StringSet(resolvedKey, value.First, ttl, flags: options.WriteCommandFlags);
        }
        else
        {
            var length = checked((int)value.Length);
            var rented = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                value.CopyTo(rented);
                database.StringSet(resolvedKey, rented.AsMemory(0, length), ttl, flags: options.WriteCommandFlags);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        if (entryOptions.SlidingExpiration is { } sliding)
        {
            var slidingKey = keyFactory.BuildKey($"{key}{SlidingSuffix}");
            database.StringSet(slidingKey, sliding.Ticks, ttl, flags: options.WriteCommandFlags);
        }
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(string key, ReadOnlySequence<byte> value, DistributedCacheEntryOptions entryOptions, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(entryOptions);
        token.ThrowIfCancellationRequested();

        var resolvedKey = keyFactory.BuildKey(key);
        var ttl = GetExpiration(entryOptions);

        if (value.IsSingleSegment)
        {
            await database.StringSetAsync(resolvedKey, value.First, ttl, flags: options.WriteCommandFlags).ConfigureAwait(false);
        }
        else
        {
            var length = checked((int)value.Length);
            var rented = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                value.CopyTo(rented);
                await database.StringSetAsync(resolvedKey, rented.AsMemory(0, length), ttl, flags: options.WriteCommandFlags).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        if (entryOptions.SlidingExpiration is { } sliding)
        {
            var slidingKey = keyFactory.BuildKey($"{key}{SlidingSuffix}");
            await database.StringSetAsync(slidingKey, sliding.Ticks, ttl, flags: options.WriteCommandFlags).ConfigureAwait(false);
        }
    }

    private static void WriteRedisValue(RedisValue value, IBufferWriter<byte> destination)
    {
        ReadOnlyMemory<byte> memory = value;
        if (memory.IsEmpty) return;

        var span = destination.GetSpan(memory.Length);
        memory.Span.CopyTo(span);
        destination.Advance(memory.Length);
    }

    private TimeSpan GetExpiration(DistributedCacheEntryOptions entryOptions)
    {
        if (entryOptions.AbsoluteExpirationRelativeToNow.HasValue)
            return entryOptions.AbsoluteExpirationRelativeToNow.Value;

        if (entryOptions.AbsoluteExpiration.HasValue)
            return entryOptions.AbsoluteExpiration.Value - DateTimeOffset.UtcNow;

        if (entryOptions.SlidingExpiration.HasValue)
            return entryOptions.SlidingExpiration.Value;

        return options.DefaultTtl ?? KyrolusCacheDefaults.DefaultTtl;
    }

    private void RefreshSliding(RedisKey resolvedKey)
    {
        var slidingKey = (RedisKey)$"{resolvedKey}{SlidingSuffix}";
        var slidingVal = database.StringGet(slidingKey, options.ReadCommandFlags);
        if (slidingVal.IsNullOrEmpty) return;
        if (long.TryParse(slidingVal.ToString(), out var ticks))
        {
            var sliding = TimeSpan.FromTicks(ticks);
            database.KeyExpire(resolvedKey, sliding, options.WriteCommandFlags);
            database.KeyExpire(slidingKey, sliding, options.WriteCommandFlags);
        }
    }

    private async Task RefreshSlidingAsync(RedisKey resolvedKey, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var slidingKey = (RedisKey)$"{resolvedKey}{SlidingSuffix}";
        var slidingVal = await database.StringGetAsync(slidingKey, options.ReadCommandFlags).ConfigureAwait(false);
        if (slidingVal.IsNullOrEmpty) return;
        if (long.TryParse(slidingVal.ToString(), out var ticks))
        {
            var sliding = TimeSpan.FromTicks(ticks);
            await database.KeyExpireAsync(resolvedKey, sliding, options.WriteCommandFlags).ConfigureAwait(false);
            await database.KeyExpireAsync(slidingKey, sliding, options.WriteCommandFlags).ConfigureAwait(false);
        }
    }
}
