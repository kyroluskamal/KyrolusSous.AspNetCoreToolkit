using System.Collections.Concurrent;

namespace KyrolusSous.Resilience;

/// <summary>
/// In-memory thread-safe implementation of <see cref="IKyrolusResilienceQuarantine"/>.
/// Hardened against unbounded memory growth.
/// </summary>
public class KyrolusResilienceQuarantine : IKyrolusResilienceQuarantine
{
    private const int MaxTrackedQuarantines = 10000;

    private sealed class QuarantineRecord
    {
        public int ConsecutiveFailures;
        public DateTimeOffset? QuarantinedUntilUtc;
    }

    private readonly ConcurrentDictionary<string, QuarantineRecord> _records = new(StringComparer.Ordinal);
    private readonly TimeSpan _defaultQuarantineDuration = TimeSpan.FromMinutes(1);
    private int _pruning;

    public bool IsQuarantined(string requestKey)
    {
        if (string.IsNullOrWhiteSpace(requestKey)) return false;

        var key = ResilienceSecurityHelper.NormalizeBoundedKey(requestKey.Trim());
        if (_records.TryGetValue(key, out var record) && record.QuarantinedUntilUtc.HasValue)
        {
            if (DateTimeOffset.UtcNow < record.QuarantinedUntilUtc.Value)
            {
                return true;
            }

            // Quarantine expired
            record.QuarantinedUntilUtc = null;
            Interlocked.Exchange(ref record.ConsecutiveFailures, 0);
        }

        return false;
    }

    public void RecordFailure(string requestKey, int failureThreshold = 3, TimeSpan? quarantineDuration = null)
    {
        if (string.IsNullOrWhiteSpace(requestKey)) return;

        var key = ResilienceSecurityHelper.NormalizeBoundedKey(requestKey.Trim());
        if (!_records.TryGetValue(key, out var record))
        {
            if (_records.Count >= MaxTrackedQuarantines)
            {
                PruneExpiredRecords();
                if (_records.Count >= MaxTrackedQuarantines)
                {
                    return;
                }
            }

            record = _records.GetOrAdd(key, _ => new QuarantineRecord());
        }

        var failures = Interlocked.Increment(ref record.ConsecutiveFailures);

        if (failures >= failureThreshold)
        {
            var duration = quarantineDuration ?? _defaultQuarantineDuration;
            record.QuarantinedUntilUtc = DateTimeOffset.UtcNow.Add(duration);
        }
    }

    public void RecordSuccess(string requestKey)
    {
        if (string.IsNullOrWhiteSpace(requestKey)) return;

        var key = ResilienceSecurityHelper.NormalizeBoundedKey(requestKey.Trim());
        if (_records.TryGetValue(key, out var record))
        {
            Interlocked.Exchange(ref record.ConsecutiveFailures, 0);
            record.QuarantinedUntilUtc = null;
        }
    }

    private void PruneExpiredRecords()
    {
        if (Interlocked.Exchange(ref _pruning, 1) != 0)
        {
            return;
        }

        try
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var kvp in _records)
            {
                // Only prune expired quarantined entries; preserve active sub-threshold failure counters.
                if (kvp.Value.QuarantinedUntilUtc is { } until && until < now)
                {
                    _records.TryRemove(kvp.Key, out _);
                }
            }
        }
        finally
        {
            Volatile.Write(ref _pruning, 0);
        }
    }
}
