using System.Collections.Concurrent;
using KyrolusSous.Caching.Abstractions;
using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusDefaultWebhookReplayProtector(
    IKyrolusCacheProvider? cacheProvider = null,
    IKyrolusDistributedLockProvider? distributedLockProvider = null) : IKyrolusWebhookReplayProtector
{
    private const int MaxSeenEvents = 50_000;
    private static readonly TimeSpan DefaultTolerance = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seenEvents = new();
    private long _lastPruneTicks;

    private void PruneExpired(DateTimeOffset now)
    {
        var last = Interlocked.Read(ref _lastPruneTicks);
        if (_seenEvents.Count < MaxSeenEvents && (now.UtcTicks - last) < TimeSpan.FromMinutes(1).Ticks)
            return;

        if (Interlocked.CompareExchange(ref _lastPruneTicks, now.UtcTicks, last) != last)
            return;

        foreach (var kvp in _seenEvents)
        {
            if (now > kvp.Value)
                _seenEvents.TryRemove(kvp.Key, out _);
        }
    }

    public async Task<bool> ValidateAndRecordWebhookAsync(
        string eventId,
        DateTimeOffset eventTimestampUtc,
        TimeSpan? toleranceWindow = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(eventId)) return false;
        if (eventTimestampUtc == DateTimeOffset.MinValue) return false;

        var now = DateTimeOffset.UtcNow;
        var tolerance = toleranceWindow ?? DefaultTolerance;
        var age = now - eventTimestampUtc;

        // Check if event is too old or in future beyond tolerance
        if (age > tolerance || age < -tolerance)
        {
            return false;
        }

        var key = $"kyrolus:webhook:seen:{eventId}";

        if (cacheProvider is not null)
        {
            if (distributedLockProvider is not null)
            {
                await using var lockHandle = await distributedLockProvider.TryAcquireLockAsync(
                    $"kyrolus:webhook:lock:{eventId}",
                    TimeSpan.FromSeconds(2),
                    TimeSpan.FromSeconds(10),
                    cancellationToken).ConfigureAwait(false);
                if (lockHandle is null) return false;

                var exists = await cacheProvider.ExistsAsync(key, cancellationToken).ConfigureAwait(false);
                if (exists) return false;

                await cacheProvider.SetAsync(key, true, tolerance * 2, cancellationToken).ConfigureAwait(false);
                return true;
            }

            // Fallback atomic local gate around the cache check-and-set to avoid in-process TOCTOU races.
            var newLocalExpiry = now.Add(tolerance * 2);
            PruneExpired(now);
            if (!TryClaimLocal(eventId, now, newLocalExpiry))
                return false;

            var existsInCache = await cacheProvider.ExistsAsync(key, cancellationToken).ConfigureAwait(false);
            if (existsInCache) return false;

            await cacheProvider.SetAsync(key, true, tolerance * 2, cancellationToken).ConfigureAwait(false);
            return true;
        }

        // Atomic check-and-record (compare-and-swap loop) with bounded eviction.
        PruneExpired(now);
        if (_seenEvents.Count >= MaxSeenEvents && !_seenEvents.ContainsKey(eventId))
        {
            return false; // Fail closed when capacity is exhausted
        }

        var newExpiry = now.Add(tolerance * 2);
        return TryClaimLocal(eventId, now, newExpiry);
    }

    private bool TryClaimLocal(string eventId, DateTimeOffset now, DateTimeOffset newExpiry)
    {
        while (true)
        {
            if (_seenEvents.TryGetValue(eventId, out var existingExpiry))
            {
                if (now <= existingExpiry)
                {
                    return false; // Replay attack detected
                }

                if (_seenEvents.TryUpdate(eventId, newExpiry, existingExpiry))
                {
                    return true;
                }
            }
            else if (_seenEvents.TryAdd(eventId, newExpiry))
            {
                return true;
            }
        }
    }
}
