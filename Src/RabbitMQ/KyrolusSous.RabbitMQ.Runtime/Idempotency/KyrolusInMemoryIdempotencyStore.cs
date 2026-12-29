using System.Collections.Concurrent;
using KyrolusSous.RabbitMQ.Abstractions.Idempotency;

namespace KyrolusSous.RabbitMQ.Runtime.Idempotency;

/// <summary>
/// Thread-safe in-memory implementation of <see cref="IKyrolusIdempotencyStore"/> with expiration, lock renewal, and bounded memory management.
/// </summary>
public class KyrolusInMemoryIdempotencyStore : IKyrolusIdempotencyStore
{
    private sealed record LockEntry(DateTimeOffset Expiry, string? OwnerToken = null);
    private sealed record ResultEntry(string Result, DateTimeOffset? Expiry);

    private readonly ConcurrentDictionary<string, LockEntry> _locks = new();
    private readonly ConcurrentDictionary<string, ResultEntry> _results = new();
    private const int MaxEntriesBeforePurge = 5000;
    private const int HardMaxEntries = 50000;
    private static readonly TimeSpan DefaultResultExpiry = TimeSpan.FromHours(24);
    private long _lastPurgeTicks;

    public Task<bool> TryAcquireLockAsync(string idempotencyKey, TimeSpan lockDuration, CancellationToken cancellationToken = default)
        => TryAcquireLockCoreAsync(idempotencyKey, lockDuration, ownerToken: null, cancellationToken);

    public Task<bool> TryAcquireLockAsync(string idempotencyKey, TimeSpan lockDuration, string ownerToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerToken);
        return TryAcquireLockCoreAsync(idempotencyKey, lockDuration, ownerToken, cancellationToken);
    }

    private Task<bool> TryAcquireLockCoreAsync(string idempotencyKey, TimeSpan lockDuration, string? ownerToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (lockDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lockDuration), lockDuration, "Lock duration must be greater than zero.");
        }

        if (_locks.Count > MaxEntriesBeforePurge)
        {
            MaybePurgeExpired();
        }

        if (_locks.Count >= HardMaxEntries && !_locks.ContainsKey(idempotencyKey))
        {
            return Task.FromResult(false);
        }

        var now = DateTimeOffset.UtcNow;
        var newExpiry = now.Add(lockDuration);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_locks.TryGetValue(idempotencyKey, out var existing))
            {
                if (existing.Expiry > now)
                {
                    return Task.FromResult(false); // Lock is active
                }

                // Expired lock: try to update
                if (_locks.TryUpdate(idempotencyKey, new LockEntry(newExpiry, ownerToken), existing))
                {
                    return Task.FromResult(true);
                }
            }
            else
            {
                // Try to insert
                if (_locks.TryAdd(idempotencyKey, new LockEntry(newExpiry, ownerToken)))
                {
                    return Task.FromResult(true);
                }
            }
        }
    }

    public Task<bool> TryExtendLockAsync(string idempotencyKey, TimeSpan additionalDuration, CancellationToken cancellationToken = default)
        => TryExtendLockCoreAsync(idempotencyKey, additionalDuration, ownerToken: null, cancellationToken);

    public Task<bool> TryExtendLockAsync(string idempotencyKey, TimeSpan additionalDuration, string ownerToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerToken);
        return TryExtendLockCoreAsync(idempotencyKey, additionalDuration, ownerToken, cancellationToken);
    }

    private Task<bool> TryExtendLockCoreAsync(string idempotencyKey, TimeSpan additionalDuration, string? ownerToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (additionalDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(additionalDuration), additionalDuration, "Additional duration must be greater than zero.");
        }

        var now = DateTimeOffset.UtcNow;
        if (_locks.TryGetValue(idempotencyKey, out var existing) && existing.Expiry > now)
        {
            if (existing.OwnerToken is not null && !string.Equals(existing.OwnerToken, ownerToken, StringComparison.Ordinal))
            {
                return Task.FromResult(false);
            }

            var extendedExpiry = existing.Expiry.Add(additionalDuration);
            var updated = _locks.TryUpdate(idempotencyKey, new LockEntry(extendedExpiry, existing.OwnerToken), existing);
            return Task.FromResult(updated);
        }

        return Task.FromResult(false);
    }

    public Task SetResultAsync(string idempotencyKey, string result, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);

        var effectiveExpiry = expiry ?? DefaultResultExpiry;
        var expiryTime = effectiveExpiry > TimeSpan.Zero
            ? DateTimeOffset.UtcNow.Add(effectiveExpiry)
            : DateTimeOffset.UtcNow.Add(DefaultResultExpiry);

        if (_results.Count >= MaxEntriesBeforePurge)
        {
            MaybePurgeExpired();
        }

        if (_results.Count >= HardMaxEntries && !_results.ContainsKey(idempotencyKey))
        {
            var oldest = _results.OrderBy(kvp => kvp.Value.Expiry ?? DateTimeOffset.MaxValue).FirstOrDefault();
            if (oldest.Key is not null)
            {
                _results.TryRemove(oldest.Key, out _);
            }
        }

        _results[idempotencyKey] = new ResultEntry(result, expiryTime);

        // Release lock upon setting result
        _locks.TryRemove(idempotencyKey, out _);

        return Task.CompletedTask;
    }

    public Task<string?> GetResultAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);

        if (_results.TryGetValue(idempotencyKey, out var entry))
        {
            if (entry.Expiry.HasValue && entry.Expiry.Value < DateTimeOffset.UtcNow)
            {
                _results.TryRemove(idempotencyKey, out _);
                return Task.FromResult<string?>(null);
            }

            return Task.FromResult<string?>(entry.Result);
        }

        return Task.FromResult<string?>(null);
    }

    public Task ReleaseLockAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (_locks.TryGetValue(idempotencyKey, out var existing) && existing.OwnerToken is null)
        {
            _locks.TryRemove(new KeyValuePair<string, LockEntry>(idempotencyKey, existing));
        }

        return Task.CompletedTask;
    }

    public Task<bool> ReleaseLockAsync(string idempotencyKey, string ownerToken, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerToken);
        if (_locks.TryGetValue(idempotencyKey, out var existing) &&
            string.Equals(existing.OwnerToken, ownerToken, StringComparison.Ordinal))
        {
            return Task.FromResult(_locks.TryRemove(new KeyValuePair<string, LockEntry>(idempotencyKey, existing)));
        }

        return Task.FromResult(false);
    }

    private void MaybePurgeExpired()
    {
        var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
        var last = Interlocked.Read(ref _lastPurgeTicks);
        if (nowTicks - last < TimeSpan.FromSeconds(5).Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastPurgeTicks, nowTicks, last) != last)
        {
            return;
        }

        PurgeExpired();
    }

    private void PurgeExpired()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (key, entry) in _results)
        {
            if (entry.Expiry.HasValue && entry.Expiry.Value < now)
            {
                _results.TryRemove(key, out _);
            }
        }

        foreach (var (key, entry) in _locks)
        {
            if (entry.Expiry < now)
            {
                _locks.TryRemove(key, out _);
            }
        }
    }
}
