using KyrolusSous.Scheduling.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace KyrolusSous.Scheduling.Redis;

public sealed class KyrolusRedisJobLockOptions
{
    public const string DefaultKeyPrefix = "kyrolus:sched:lock";

    public string KeyPrefix { get; set; } = DefaultKeyPrefix;
    public string? ApplicationName { get; set; }
    public string? TenantId { get; set; }
}

public sealed class KyrolusRedisJobLockProvider : IKyrolusJobLockProvider
{
    private readonly IDatabase _db;
    private readonly string _prefix;

    public KyrolusRedisJobLockProvider(
        IConnectionMultiplexer redis,
        IOptions<KyrolusRedisJobLockOptions>? options = null)
        : this(redis, options?.Value)
    {
    }

    public KyrolusRedisJobLockProvider(
        IConnectionMultiplexer redis,
        KyrolusRedisJobLockOptions? options)
    {
        _db = (redis ?? throw new ArgumentNullException(nameof(redis))).GetDatabase();
        _prefix = BuildPrefix(options ?? new KyrolusRedisJobLockOptions());
    }

    private sealed class RedisLockReleaser(IDatabase db, string lockKey, string lockValue) : IAsyncDisposable
    {
        private const string UnlockScript = @"
            if redis.call('get', KEYS[1]) == ARGV[1] then
                return redis.call('del', KEYS[1])
            else
                return 0
            end";

        private int _disposed;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                await db.ScriptEvaluateAsync(UnlockScript, [new RedisKey(lockKey)], [new RedisValue(lockValue)]).ConfigureAwait(false);
            }
        }
    }

    public async ValueTask<IAsyncDisposable?> TryAcquireLockAsync(string lockKey, TimeSpan lockDuration, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockKey);
        if (lockDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lockDuration), lockDuration, "Lock duration must be positive.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var fullKey = $"{_prefix}:{lockKey.Trim()}";
        var lockValue = Guid.NewGuid().ToString("N");

        var acquired = await _db.StringSetAsync(fullKey, lockValue, lockDuration, When.NotExists).ConfigureAwait(false);
        if (acquired)
        {
            return new RedisLockReleaser(_db, fullKey, lockValue);
        }

        return null;
    }

    private static string BuildPrefix(KyrolusRedisJobLockOptions options)
    {
        var prefix = string.IsNullOrWhiteSpace(options.KeyPrefix)
            ? KyrolusRedisJobLockOptions.DefaultKeyPrefix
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

        return string.Join(':', parts);
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKyrolusRedisJobLock(
        this IServiceCollection services,
        Action<KyrolusRedisJobLockOptions>? configure = null)
    {
        var optionsBuilder = services.AddOptions<KyrolusRedisJobLockOptions>();
        if (configure is not null)
        {
            optionsBuilder.Configure(configure);
        }

        services.AddSingleton<IKyrolusJobLockProvider, KyrolusRedisJobLockProvider>();
        return services;
    }
}