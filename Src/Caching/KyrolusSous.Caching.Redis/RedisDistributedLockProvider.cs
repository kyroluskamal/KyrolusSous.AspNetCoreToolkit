namespace KyrolusSous.Caching.Redis;

/// <summary>
/// Production-grade implementation of <see cref="IKyrolusDistributedLockProvider"/> using Redis Lua scripts (Redlock mutual exclusion).
/// </summary>
/// <remarks>
/// <b>Real-World Concurrency Protection:</b>
/// Guarantees that only one server instance can acquire the lock on a given key at any instant.
/// Lock release is performed atomically via a Lua script that verifies the cryptographic owner token 
/// to ensure a slow instance never accidentally releases a lock that has expired and been acquired by another instance.
/// </remarks>
public sealed class KyrolusRedisDistributedLockProvider : IKyrolusDistributedLockProvider
{
    private const string AcquireLockScript =
        "if redis.call('exists', KEYS[1]) == 0 then redis.call('psetex', KEYS[1], ARGV[2], ARGV[1]); return 1 else return 0 end";
    private const string ReleaseLockScript =
        "if redis.call('get', KEYS[1]) == ARGV[1] then return redis.call('del', KEYS[1]) else return 0 end";
    private const string LockSuffix = ":lock";

    private readonly IConnectionMultiplexer multiplexer;
    private readonly IDatabase database;
    private readonly IKyrolusCacheKeyFactory keyFactory;
    private readonly KyrolusRedisCacheOptions options;

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusRedisDistributedLockProvider"/>.
    /// </summary>
    /// <param name="multiplexer">The active Redis connection multiplexer.</param>
    /// <param name="keyFactory">Optional key factory.</param>
    /// <param name="options">Optional Redis options.</param>
    public KyrolusRedisDistributedLockProvider(
        IConnectionMultiplexer multiplexer,
        IKyrolusCacheKeyFactory? keyFactory = null,
        KyrolusRedisCacheOptions? options = null)
    {
        this.multiplexer = multiplexer ?? throw new ArgumentNullException(nameof(multiplexer));
        this.database = multiplexer.GetDatabase();
        this.options = options ?? new KyrolusRedisCacheOptions();
        KyrolusRedisCacheOptionsValidator.Validate(this.options);
        this.keyFactory = keyFactory ?? new KyrolusCacheKeyFactory(this.options.KeyPrefix);
    }

    /// <inheritdoc />
    public async Task<IKyrolusDistributedLockHandle?> TryAcquireLockAsync(
        string key,
        TimeSpan timeout,
        TimeSpan? lockExpiry = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (timeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be non-negative.");

        var region = options.DefaultRegion;
        var tenantId = options.DefaultTenantId;
        if (options.RequireRegion && string.IsNullOrWhiteSpace(region))
        {
            throw new InvalidOperationException("Region is required for distributed lock operations.");
        }

        if (options.RequireTenantId && string.IsNullOrWhiteSpace(tenantId))
        {
            throw new InvalidOperationException("TenantId is required for distributed lock operations.");
        }

        var resolvedKey = keyFactory.BuildKey($"{key}{LockSuffix}", region, tenantId);
        var token = Guid.NewGuid().ToString("N");
        var expiry = lockExpiry ?? options.LockTtl ?? KyrolusCacheDefaults.DefaultLockTtl;
        var expiryMs = (long)Math.Max(1, expiry.TotalMilliseconds);

        var waitUntil = DateTimeOffset.UtcNow + timeout;
        var attempt = 0;

        while (DateTimeOffset.UtcNow <= waitUntil)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attempt++;

            var result = await database.ScriptEvaluateAsync(
                AcquireLockScript,
                [resolvedKey],
                [(RedisValue)token, expiryMs],
                options.WriteCommandFlags).ConfigureAwait(false);

            if ((int)result == 1)
            {
                return new KyrolusRedisDistributedLockHandle(database, resolvedKey, token, key, options.WriteCommandFlags);
            }

            var delay = GetRetryDelay(attempt, waitUntil);
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                break;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async Task<IKyrolusDistributedLockHandle> AcquireLockAsync(
        string key,
        TimeSpan timeout,
        TimeSpan? lockExpiry = null,
        CancellationToken cancellationToken = default)
    {
        var handle = await TryAcquireLockAsync(key, timeout, lockExpiry, cancellationToken).ConfigureAwait(false);
        if (handle is null)
        {
            throw new TimeoutException($"Failed to acquire distributed lock for key '{key}' within timeout of {timeout}.");
        }
        return handle;
    }

    private TimeSpan GetRetryDelay(int attempt, DateTimeOffset waitUntil)
    {
        var remaining = waitUntil - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return TimeSpan.Zero;

        var baseDelay = options.LockRetryDelay ?? KyrolusCacheDefaults.DefaultLockRetryDelay;
        if (baseDelay <= TimeSpan.Zero) baseDelay = TimeSpan.FromMilliseconds(50);

        TimeSpan delay;
        if (options.LockBackoffMode == KyrolusRedisLockBackoffMode.Exponential)
        {
            var multiplier = Math.Max(1, options.LockBackoffMultiplier);
            var factor = Math.Pow(multiplier, Math.Max(0, attempt - 1));
            delay = TimeSpan.FromMilliseconds(baseDelay.TotalMilliseconds * factor);
            if (options.LockMaxRetryDelay is { } max && max > TimeSpan.Zero && delay > max)
                delay = max;
        }
        else
        {
            delay = baseDelay;
        }

        return delay < remaining ? delay : remaining;
    }

    private sealed class KyrolusRedisDistributedLockHandle : IKyrolusDistributedLockHandle
    {
        private readonly IDatabase database;
        private readonly RedisKey resolvedKey;
        private readonly CommandFlags writeFlags;
        private int released;

        public string LockKey { get; }
        public string LockToken { get; }
        public bool IsAcquired => released == 0;

        public KyrolusRedisDistributedLockHandle(
            IDatabase database,
            RedisKey resolvedKey,
            string token,
            string originalKey,
            CommandFlags writeFlags)
        {
            this.database = database;
            this.resolvedKey = resolvedKey;
            this.LockToken = token;
            this.LockKey = originalKey;
            this.writeFlags = writeFlags;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                await database.ScriptEvaluateAsync(
                    ReleaseLockScript,
                    [resolvedKey],
                    [(RedisValue)LockToken],
                    writeFlags).ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                database.ScriptEvaluate(
                    ReleaseLockScript,
                    [resolvedKey],
                    [(RedisValue)LockToken],
                    writeFlags);
            }
        }
    }
}
