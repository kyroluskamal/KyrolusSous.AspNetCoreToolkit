using System.Collections.Concurrent;
using KyrolusSous.Caching.Abstractions;

namespace KyrolusSous.Auth.MagicLink;

/// <summary>
/// Distributed implementation of <see cref="IKyrolusMagicLinkStore"/> backed by <see cref="IKyrolusCacheProvider"/> (e.g. Redis, HybridCache).
/// Uses atomic claim semantics (<see cref="IKyrolusCacheProvider.SetIfNotExistsAsync{T}"/>) to prevent concurrent single-use replay attacks.
/// </summary>
public sealed class KyrolusCacheMagicLinkStore(IKyrolusCacheProvider cacheProvider) : IKyrolusMagicLinkStore
{
    private const string KeyPrefix = "auth:magiclink:";
    private const string ConsumedClaimPrefix = "auth:magiclink:consumed:";

    private readonly IKyrolusCacheProvider _cache = cacheProvider ?? throw new ArgumentNullException(nameof(cacheProvider));
    private readonly ConcurrentDictionary<string, byte> _inFlightClaims = new(StringComparer.Ordinal);

    public async Task SaveTokenAsync(
        string tokenHash,
        string userId,
        string email,
        DateTimeOffset expiresAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(email);

        var now = DateTimeOffset.UtcNow;
        var ttl = expiresAtUtc - now;
        if (ttl <= TimeSpan.Zero)
        {
            return;
        }

        var record = new KyrolusMagicLinkRecord(tokenHash, userId, email, expiresAtUtc);
        var cacheKey = $"{KeyPrefix}{tokenHash}";
        await _cache.SetAsync(cacheKey, record, ttl, cancellationToken).ConfigureAwait(false);
    }

    public async Task<KyrolusMagicLinkRecord?> ConsumeTokenAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tokenHash))
        {
            return null;
        }

        // Prevent in-process concurrent replay even when backing cache uses default SetIfNotExistsAsync.
        if (!_inFlightClaims.TryAdd(tokenHash, 0))
        {
            return null;
        }

        try
        {
            var cacheKey = $"{KeyPrefix}{tokenHash}";
            var record = await _cache.GetAsync<KyrolusMagicLinkRecord>(cacheKey, cancellationToken).ConfigureAwait(false);
            if (record is null)
            {
                return null;
            }

            var claimTtl = record.ExpiresAtUtc - DateTimeOffset.UtcNow;
            if (claimTtl < TimeSpan.FromMinutes(1))
            {
                claimTtl = TimeSpan.FromMinutes(1);
            }

            var claimed = await _cache.SetIfNotExistsAsync(
                $"{ConsumedClaimPrefix}{tokenHash}",
                true,
                new KyrolusCacheEntryOptions { AbsoluteExpirationRelativeToNow = claimTtl },
                cancellationToken).ConfigureAwait(false);

            if (!claimed)
            {
                return null;
            }

            await _cache.RemoveAsync(cacheKey, cancellationToken).ConfigureAwait(false);

            if (DateTimeOffset.UtcNow > record.ExpiresAtUtc)
            {
                return null;
            }

            return record;
        }
        finally
        {
            _inFlightClaims.TryRemove(tokenHash, out _);
        }
    }

    public Task<int> PurgeExpiredTokensAsync(CancellationToken cancellationToken = default)
    {
        // Cache provider TTL eviction natively removes expired keys
        return Task.FromResult(0);
    }
}
