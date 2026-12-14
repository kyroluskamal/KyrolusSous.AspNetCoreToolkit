using System.Collections.Concurrent;

namespace KyrolusSous.Auth.TokenRevocation;

/// <summary>
/// Thread-safe in-memory implementation of <see cref="IKyrolusTokenBlacklist"/> with lazy expiration cleanup.
/// </summary>
public sealed class KyrolusInMemoryTokenBlacklist(KyrolusTokenRevocationOptions? options = null) : IKyrolusTokenBlacklist
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _revokedJtis = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _userRevocations = new(StringComparer.Ordinal);
    private readonly KyrolusTokenRevocationOptions _options = options ?? new KyrolusTokenRevocationOptions();

    public Task RevokeTokenAsync(string jti, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        var effectiveExpiresAtUtc = expiresAtUtc.Add(_options.GetEffectiveClockSkew());
        if (effectiveExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            return Task.CompletedTask;
        }

        var trimmedJti = jti.Trim();
        _revokedJtis.AddOrUpdate(
            trimmedJti,
            effectiveExpiresAtUtc,
            (_, existing) => effectiveExpiresAtUtc > existing ? effectiveExpiresAtUtc : existing);
        return Task.CompletedTask;
    }

    public Task<bool> IsTokenRevokedAsync(string jti, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jti))
        {
            return Task.FromResult(false);
        }

        var trimmedJti = jti.Trim();
        if (_revokedJtis.TryGetValue(trimmedJti, out var expiresAtUtc))
        {
            if (DateTimeOffset.UtcNow < expiresAtUtc)
            {
                return Task.FromResult(true);
            }

            // Clean up expired entry safely with value check to prevent race deletion
            _revokedJtis.TryRemove(new KeyValuePair<string, DateTimeOffset>(trimmedJti, expiresAtUtc));
        }

        return Task.FromResult(false);
    }

    public Task RevokeUserTokensAsync(string userId, DateTimeOffset revokedBeforeUtc, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var trimmedUserId = userId.Trim();
        _userRevocations.AddOrUpdate(
            trimmedUserId,
            revokedBeforeUtc,
            (_, existing) => revokedBeforeUtc > existing ? revokedBeforeUtc : existing);

        return Task.CompletedTask;
    }

    public Task<bool> IsUserTokenRevokedAsync(string userId, DateTimeOffset tokenIssuedAtUtc, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Task.FromResult(false);
        }

        if (_userRevocations.TryGetValue(userId.Trim(), out var revokedBeforeUtc))
        {
            return Task.FromResult(tokenIssuedAtUtc.ToUnixTimeSeconds() <= revokedBeforeUtc.ToUnixTimeSeconds());
        }

        return Task.FromResult(false);
    }

    public Task<int> PurgeExpiredRevocationsAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var count = 0;
        foreach (var entry in _revokedJtis)
        {
            if (now >= entry.Value)
            {
                if (_revokedJtis.TryRemove(entry))
                {
                    count++;
                }
            }
        }
        return Task.FromResult(count);
    }
}
