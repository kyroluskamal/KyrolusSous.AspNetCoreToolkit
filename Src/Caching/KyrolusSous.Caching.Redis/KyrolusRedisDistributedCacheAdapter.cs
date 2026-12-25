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
    private const string SlidingMetaPrefix = "__kyrolus_meta:sliding:";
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
        if (this.options.EnableEncryption)
        {
            throw new InvalidOperationException(
                "KyrolusRedisDistributedCacheAdapter does not support EnableEncryption. Disable encryption on this adapter or use IKyrolusCacheProvider.");
        }

        if (this.options.RequireRegion && string.IsNullOrWhiteSpace(this.options.DefaultRegion))
        {
            throw new InvalidOperationException("DefaultRegion is required when RequireRegion is enabled for KyrolusRedisDistributedCacheAdapter.");
        }

        if (this.options.RequireTenantId && string.IsNullOrWhiteSpace(this.options.DefaultTenantId))
        {
            throw new InvalidOperationException("DefaultTenantId is required when RequireTenantId is enabled for KyrolusRedisDistributedCacheAdapter.");
        }

        this.keyFactory = keyFactory ?? new KyrolusCacheKeyFactory(this.options.KeyPrefix);
    }

    private RedisKey ResolveKey(string key) => keyFactory.BuildKey(key, options.DefaultRegion, options.DefaultTenantId);
    private RedisKey ResolveSlidingKey(string key) => keyFactory.BuildKey($"{SlidingMetaPrefix}{key}", options.DefaultRegion, options.DefaultTenantId);

    /// <inheritdoc />
    public byte[]? Get(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var resolvedKey = ResolveKey(key);
        var slidingKey = ResolveSlidingKey(key);
        var value = database.StringGet(resolvedKey, options.ReadCommandFlags);
        if (value.IsNull) return null;
        RefreshSliding(resolvedKey, slidingKey);
        return (byte[]?)value;
    }

    /// <inheritdoc />
    public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        token.ThrowIfCancellationRequested();
        var resolvedKey = ResolveKey(key);
        var slidingKey = ResolveSlidingKey(key);
        var value = await database.StringGetAsync(resolvedKey, options.ReadCommandFlags).ConfigureAwait(false);
        if (value.IsNull) return null;
        await RefreshSlidingAsync(resolvedKey, slidingKey, token).ConfigureAwait(false);
        return (byte[]?)value;
    }

    /// <inheritdoc />
    public void Set(string key, byte[] value, DistributedCacheEntryOptions entryOptions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(entryOptions);

        var resolvedKey = ResolveKey(key);
        var slidingKey = ResolveSlidingKey(key);
        var (ttl, absoluteDeadline) = GetExpirationInfo(entryOptions);

        database.StringSet(resolvedKey, value, ttl, flags: options.WriteCommandFlags);

        if (entryOptions.SlidingExpiration is { } sliding)
        {
            var meta = SerializeSlidingMeta(sliding, absoluteDeadline);
            database.StringSet(slidingKey, meta, ttl, flags: options.WriteCommandFlags);
        }
        else
        {
            database.KeyDelete(slidingKey, options.WriteCommandFlags);
        }
    }

    /// <inheritdoc />
    public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions entryOptions, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(entryOptions);
        token.ThrowIfCancellationRequested();

        var resolvedKey = ResolveKey(key);
        var slidingKey = ResolveSlidingKey(key);
        var (ttl, absoluteDeadline) = GetExpirationInfo(entryOptions);

        await database.StringSetAsync(resolvedKey, value, ttl, flags: options.WriteCommandFlags).ConfigureAwait(false);

        if (entryOptions.SlidingExpiration is { } sliding)
        {
            var meta = SerializeSlidingMeta(sliding, absoluteDeadline);
            await database.StringSetAsync(slidingKey, meta, ttl, flags: options.WriteCommandFlags).ConfigureAwait(false);
        }
        else
        {
            await database.KeyDeleteAsync(slidingKey, options.WriteCommandFlags).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Refresh(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        RefreshSliding(ResolveKey(key), ResolveSlidingKey(key));
    }

    /// <inheritdoc />
    public async Task RefreshAsync(string key, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        token.ThrowIfCancellationRequested();
        await RefreshSlidingAsync(ResolveKey(key), ResolveSlidingKey(key), token).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        database.KeyDelete([ResolveKey(key), ResolveSlidingKey(key)], options.WriteCommandFlags);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(string key, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        token.ThrowIfCancellationRequested();
        await database.KeyDeleteAsync([ResolveKey(key), ResolveSlidingKey(key)], options.WriteCommandFlags).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public bool TryGet(string key, IBufferWriter<byte> destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(destination);

        var resolvedKey = ResolveKey(key);
        var slidingKey = ResolveSlidingKey(key);
        var value = database.StringGet(resolvedKey, options.ReadCommandFlags);
        if (value.IsNull) return false;

        WriteRedisValue(value, destination);
        RefreshSliding(resolvedKey, slidingKey);
        return true;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryGetAsync(string key, IBufferWriter<byte> destination, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(destination);
        token.ThrowIfCancellationRequested();

        var resolvedKey = ResolveKey(key);
        var slidingKey = ResolveSlidingKey(key);
        var value = await database.StringGetAsync(resolvedKey, options.ReadCommandFlags).ConfigureAwait(false);
        if (value.IsNull) return false;

        WriteRedisValue(value, destination);
        await RefreshSlidingAsync(resolvedKey, slidingKey, token).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public void Set(string key, ReadOnlySequence<byte> value, DistributedCacheEntryOptions entryOptions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(entryOptions);

        var resolvedKey = ResolveKey(key);
        var slidingKey = ResolveSlidingKey(key);
        var (ttl, absoluteDeadline) = GetExpirationInfo(entryOptions);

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
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }

        if (entryOptions.SlidingExpiration is { } sliding)
        {
            database.StringSet(slidingKey, SerializeSlidingMeta(sliding, absoluteDeadline), ttl, flags: options.WriteCommandFlags);
        }
        else
        {
            database.KeyDelete(slidingKey, options.WriteCommandFlags);
        }
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(string key, ReadOnlySequence<byte> value, DistributedCacheEntryOptions entryOptions, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(entryOptions);
        token.ThrowIfCancellationRequested();

        var resolvedKey = ResolveKey(key);
        var slidingKey = ResolveSlidingKey(key);
        var (ttl, absoluteDeadline) = GetExpirationInfo(entryOptions);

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
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }

        if (entryOptions.SlidingExpiration is { } sliding)
        {
            await database.StringSetAsync(slidingKey, SerializeSlidingMeta(sliding, absoluteDeadline), ttl, flags: options.WriteCommandFlags).ConfigureAwait(false);
        }
        else
        {
            await database.KeyDeleteAsync(slidingKey, options.WriteCommandFlags).ConfigureAwait(false);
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

    private (TimeSpan Ttl, DateTimeOffset? AbsoluteDeadline) GetExpirationInfo(DistributedCacheEntryOptions entryOptions)
    {
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? absDeadline = entryOptions.AbsoluteExpirationRelativeToNow.HasValue
            ? now.Add(entryOptions.AbsoluteExpirationRelativeToNow.Value)
            : entryOptions.AbsoluteExpiration;

        if (absDeadline.HasValue)
        {
            var remaining = absDeadline.Value - now;
            if (remaining <= TimeSpan.Zero) remaining = TimeSpan.FromMilliseconds(1);
            if (entryOptions.SlidingExpiration is { } s && s > TimeSpan.Zero && s < remaining)
            {
                return (s, absDeadline);
            }

            return (remaining, absDeadline);
        }

        if (entryOptions.SlidingExpiration.HasValue)
        {
            return (entryOptions.SlidingExpiration.Value, null);
        }

        return (options.DefaultTtl ?? KyrolusCacheDefaults.DefaultTtl, null);
    }

    private static string SerializeSlidingMeta(TimeSpan sliding, DateTimeOffset? absoluteDeadline)
    {
        var absTicks = absoluteDeadline?.UtcTicks ?? 0L;
        return $"{sliding.Ticks}|{absTicks}";
    }

    private static TimeSpan? ComputeRefreshedTtl(RedisValue slidingVal)
    {
        if (slidingVal.IsNullOrEmpty) return null;
        var text = slidingVal.ToString();
        var sep = text.IndexOf('|');
        if (sep < 0)
        {
            return long.TryParse(text, out var rawTicks) && rawTicks > 0 ? TimeSpan.FromTicks(rawTicks) : null;
        }

        if (!long.TryParse(text[..sep], out var slidingTicks) || slidingTicks <= 0)
        {
            return null;
        }

        var nextTtl = TimeSpan.FromTicks(slidingTicks);
        if (long.TryParse(text[(sep + 1)..], out var absTicks) && absTicks > 0)
        {
            var remaining = new DateTimeOffset(absTicks, TimeSpan.Zero) - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return TimeSpan.Zero;
            }

            if (remaining < nextTtl)
            {
                nextTtl = remaining;
            }
        }

        return nextTtl;
    }

    private void RefreshSliding(RedisKey resolvedKey, RedisKey slidingKey)
    {
        var slidingVal = database.StringGet(slidingKey, options.ReadCommandFlags);
        var nextTtl = ComputeRefreshedTtl(slidingVal);
        if (!nextTtl.HasValue) return;
        if (nextTtl.Value <= TimeSpan.Zero)
        {
            database.KeyDelete([resolvedKey, slidingKey], options.WriteCommandFlags);
            return;
        }

        database.KeyExpire(resolvedKey, nextTtl.Value, options.WriteCommandFlags);
        database.KeyExpire(slidingKey, nextTtl.Value, options.WriteCommandFlags);
    }

    private async Task RefreshSlidingAsync(RedisKey resolvedKey, RedisKey slidingKey, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var slidingVal = await database.StringGetAsync(slidingKey, options.ReadCommandFlags).ConfigureAwait(false);
        var nextTtl = ComputeRefreshedTtl(slidingVal);
        if (!nextTtl.HasValue) return;
        if (nextTtl.Value <= TimeSpan.Zero)
        {
            await database.KeyDeleteAsync([resolvedKey, slidingKey], options.WriteCommandFlags).ConfigureAwait(false);
            return;
        }

        await database.KeyExpireAsync(resolvedKey, nextTtl.Value, options.WriteCommandFlags).ConfigureAwait(false);
        await database.KeyExpireAsync(slidingKey, nextTtl.Value, options.WriteCommandFlags).ConfigureAwait(false);
    }
}
