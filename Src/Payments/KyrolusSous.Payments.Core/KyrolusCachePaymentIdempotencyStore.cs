using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using KyrolusSous.Caching.Abstractions;
using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusCachePaymentIdempotencyStore(
    IKyrolusCacheProvider? cacheProvider = null,
    IKyrolusDistributedLockProvider? distributedLockProvider = null) : IKyrolusPaymentIdempotencyStore
{
    private const int MaxMemoryEntries = 10_000;
    private const int MaxKeyLength = 512;
    private readonly ConcurrentDictionary<string, (KyrolusPaymentResult Result, DateTimeOffset Expiry)> _memoryStore = new();
    private readonly ConcurrentDictionary<string, (DateTimeOffset Expiry, string OwnerToken)> _activeLocks = new();
    private readonly ConcurrentDictionary<string, IKyrolusDistributedLockHandle> _distributedLocks = new();

    private static string NormalizeKey(string idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return string.Empty;
        var trimmed = idempotencyKey.Trim();
        if (trimmed.Length > MaxKeyLength)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(trimmed));
            return $"sha256:{Convert.ToHexString(hash).ToLowerInvariant()}";
        }
        return trimmed;
    }

    private static string ResultCacheKey(string normalizedKey)
        => $"kyrolus:payment:idempotency:result:{normalizedKey}";

    private static string LockCacheKey(string normalizedKey)
        => $"kyrolus:payment:idempotency:lock:{normalizedKey}";

    private void PruneExpired(DateTimeOffset now)
    {
        if (_memoryStore.Count >= MaxMemoryEntries)
        {
            foreach (var kvp in _memoryStore)
            {
                if (now > kvp.Value.Expiry)
                    _memoryStore.TryRemove(kvp.Key, out _);
            }
            if (_memoryStore.Count >= MaxMemoryEntries)
            {
                var toRemove = _memoryStore.OrderBy(k => k.Value.Expiry).Take(_memoryStore.Count - MaxMemoryEntries + 1).Select(k => k.Key).ToList();
                foreach (var k in toRemove) _memoryStore.TryRemove(k, out _);
            }
        }

        if (_activeLocks.Count >= MaxMemoryEntries)
        {
            foreach (var kvp in _activeLocks)
            {
                if (now >= kvp.Value.Expiry)
                    _activeLocks.TryRemove(kvp.Key, out _);
            }
        }
    }

    public async Task<KyrolusPaymentResult?> GetResultAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeKey(idempotencyKey);
        if (normalized.Length == 0) return null;

        var key = ResultCacheKey(normalized);
        if (cacheProvider is not null)
        {
            var cached = await cacheProvider.GetAsync<KyrolusPaymentResult>(key, cancellationToken).ConfigureAwait(false);
            if (cached is not null) return cached;
        }

        if (_memoryStore.TryGetValue(normalized, out var entry))
        {
            if (DateTimeOffset.UtcNow <= entry.Expiry)
            {
                return entry.Result;
            }
            _memoryStore.TryRemove(normalized, out _);
        }

        return null;
    }

    public async Task SaveResultAsync(string idempotencyKey, KyrolusPaymentResult result, TimeSpan? expiration = null, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeKey(idempotencyKey);
        if (normalized.Length == 0) return;

        var ttl = expiration ?? TimeSpan.FromHours(24);
        var key = ResultCacheKey(normalized);

        if (cacheProvider is not null)
        {
            await cacheProvider.SetAsync(key, result, ttl, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var now = DateTimeOffset.UtcNow;
            PruneExpired(now);
            _memoryStore[normalized] = (result, now.Add(ttl));
        }

        await ReleaseLockAsync(idempotencyKey, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> TryAcquireLockAsync(string idempotencyKey, TimeSpan lockDuration, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeKey(idempotencyKey);
        if (normalized.Length == 0) return false;

        if (distributedLockProvider is not null)
        {
            var lockKey = LockCacheKey(normalized);
            var handle = await distributedLockProvider.TryAcquireLockAsync(lockKey, TimeSpan.Zero, lockDuration, cancellationToken).ConfigureAwait(false);
            if (handle is null) return false;
            _distributedLocks[normalized] = handle;
            return true;
        }

        var now = DateTimeOffset.UtcNow;
        PruneExpired(now);
        var expiry = now.Add(lockDuration);
        var ownerToken = Guid.NewGuid().ToString("N");

        while (true)
        {
            if (_activeLocks.TryGetValue(normalized, out var current))
            {
                if (now < current.Expiry)
                {
                    return false; // Locked
                }

                if (_activeLocks.TryUpdate(normalized, (expiry, ownerToken), current))
                {
                    return true;
                }
            }
            else
            {
                if (_activeLocks.TryAdd(normalized, (expiry, ownerToken)))
                {
                    return true;
                }
            }
        }
    }

    public async Task ReleaseLockAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeKey(idempotencyKey);
        if (normalized.Length == 0) return;

        if (_distributedLocks.TryRemove(normalized, out var handle))
        {
            await handle.DisposeAsync().ConfigureAwait(false);
            return;
        }

        _activeLocks.TryRemove(normalized, out _);
    }
}
