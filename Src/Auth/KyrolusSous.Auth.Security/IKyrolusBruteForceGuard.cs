using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace KyrolusSous.Auth.Security;

/// <summary>
/// Service contract for protecting authentication endpoints against brute-force and credential-stuffing attacks.
/// </summary>
public interface IKyrolusBruteForceGuard
{
    ValueTask<bool> IsLockedOutAsync(string key, CancellationToken cancellationToken = default);
    ValueTask RecordFailedAttemptAsync(string key, CancellationToken cancellationToken = default);
    ValueTask ResetAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>
/// Options for configuring brute-force lockout rules.
/// </summary>
public sealed class KyrolusBruteForceOptions
{
    public int MaxFailedAttempts { get; set; } = 5;
    public TimeSpan LockoutDuration { get; set; } = TimeSpan.FromMinutes(15);
    public int MaxTrackedKeys { get; set; } = 50_000;
    public int MaxKeyLength { get; set; } = 256;
}

/// <summary>
/// High-performance in-memory implementation of <see cref="IKyrolusBruteForceGuard"/>.
/// </summary>
public sealed class KyrolusInMemoryBruteForceGuard : IKyrolusBruteForceGuard
{
    private sealed record AttemptRecord(int FailedCount, DateTimeOffset? LockoutUntil, DateTimeOffset LastFailedAt);

    private readonly ConcurrentDictionary<string, AttemptRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    private readonly KyrolusBruteForceOptions _options;
    private long _lastPurgeTicks;

    public KyrolusInMemoryBruteForceGuard(KyrolusBruteForceOptions? options = null)
    {
        _options = options ?? new KyrolusBruteForceOptions();
    }

    public ValueTask<bool> IsLockedOutAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var cleanKey = NormalizeKey(key);
        if (_records.TryGetValue(cleanKey, out var record) && record.LockoutUntil.HasValue)
        {
            if (DateTimeOffset.UtcNow < record.LockoutUntil.Value)
            {
                return ValueTask.FromResult(true);
            }

            // Lockout has expired; remove only if unchanged to avoid wiping a concurrent new failure
            _records.TryRemove(KeyValuePair.Create(cleanKey, record));
        }

        return ValueTask.FromResult(false);
    }

    public ValueTask RecordFailedAttemptAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var cleanKey = NormalizeKey(key);
        var now = DateTimeOffset.UtcNow;
        var maxTracked = Math.Max(1, _options.MaxTrackedKeys);

        if (!_records.ContainsKey(cleanKey) && _records.Count >= maxTracked)
        {
            var nowTicks = now.UtcTicks;
            var lastTicks = Volatile.Read(ref _lastPurgeTicks);
            if (nowTicks - lastTicks >= TimeSpan.FromSeconds(30).Ticks &&
                Interlocked.CompareExchange(ref _lastPurgeTicks, nowTicks, lastTicks) == lastTicks)
            {
                PurgeExpiredRecords();
            }

            if (_records.Count >= maxTracked)
            {
                foreach (var entry in _records.OrderBy(static kv => kv.Value.LastFailedAt).Take(Math.Max(1, maxTracked / 20)))
                {
                    _records.TryRemove(entry);
                }
            }
        }

        DateTimeOffset? initialLockout = 1 >= _options.MaxFailedAttempts ? now.Add(_options.LockoutDuration) : null;

        _records.AddOrUpdate(
            cleanKey,
            _ => new AttemptRecord(1, initialLockout, now),
            (_, existing) =>
            {
                // If previous lockout expired, reset counter to 1 (honoring MaxFailedAttempts == 1)
                if (existing.LockoutUntil.HasValue && now >= existing.LockoutUntil.Value)
                {
                    return new AttemptRecord(1, initialLockout, now);
                }

                var newCount = existing.FailedCount + 1;
                if (newCount >= _options.MaxFailedAttempts)
                {
                    return new AttemptRecord(newCount, now.Add(_options.LockoutDuration), now);
                }

                return new AttemptRecord(newCount, null, now);
            });

        if (_records.Count > 5000)
        {
            var nowTicks = now.UtcTicks;
            var lastTicks = Volatile.Read(ref _lastPurgeTicks);
            if (nowTicks - lastTicks >= TimeSpan.FromSeconds(30).Ticks &&
                Interlocked.CompareExchange(ref _lastPurgeTicks, nowTicks, lastTicks) == lastTicks)
            {
                PurgeExpiredRecords();
            }
        }

        return ValueTask.CompletedTask;
    }

    public void PurgeExpiredRecords()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in _records)
        {
            var v = entry.Value;
            if ((v.LockoutUntil.HasValue && now >= v.LockoutUntil.Value) ||
                (!v.LockoutUntil.HasValue && now - v.LastFailedAt > _options.LockoutDuration))
            {
                _records.TryRemove(entry);
            }
        }
    }

    public ValueTask ResetAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _records.TryRemove(NormalizeKey(key), out _);
        return ValueTask.CompletedTask;
    }

    private string NormalizeKey(string key)
    {
        var trimmed = key.Trim();
        var maxLen = Math.Max(32, _options.MaxKeyLength);
        if (trimmed.Length <= maxLen)
        {
            return trimmed;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(trimmed.ToUpperInvariant()));
        return "sha256:" + Convert.ToHexString(hash);
    }
}
