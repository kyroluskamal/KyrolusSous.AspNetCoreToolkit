using KyrolusSous.Auth.TokenRevocation;
using Marten;
using Marten.Internal.Sessions;
using Marten.Patching;

namespace KyrolusSous.Auth.Marten;

public class KyrolusMartenRevokedToken
{
    public string Id { get; set; } = string.Empty; // Jti
    public DateTimeOffset ExpiresAtUtc { get; set; }
}

public class KyrolusMartenUserRevocation
{
    public string Id { get; set; } = string.Empty; // UserId
    public DateTimeOffset RevokedBeforeUtc { get; set; }
}

public class KyrolusMartenTokenBlacklist(IDocumentSession session, KyrolusTokenRevocationOptions? options = null) : IKyrolusTokenBlacklist
{
    private readonly IDocumentSession _session = session ?? throw new ArgumentNullException(nameof(session));
    private readonly KyrolusTokenRevocationOptions _options = options ?? new KyrolusTokenRevocationOptions();

    public async Task RevokeTokenAsync(string jti, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        var effectiveExpiresAtUtc = expiresAtUtc.Add(_options.GetEffectiveClockSkew());
        if (effectiveExpiresAtUtc <= DateTimeOffset.UtcNow) return;

        var trimmedJti = jti.Trim();
        var existing = await _session.LoadAsync<KyrolusMartenRevokedToken>(trimmedJti, cancellationToken);
        if (existing is null || effectiveExpiresAtUtc > existing.ExpiresAtUtc)
        {
            _session.Store(new KyrolusMartenRevokedToken
            {
                Id = trimmedJti,
                ExpiresAtUtc = effectiveExpiresAtUtc
            });

            await _session.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<bool> IsTokenRevokedAsync(string jti, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jti)) return false;

        var token = await _session.LoadAsync<KyrolusMartenRevokedToken>(jti.Trim(), cancellationToken);
        if (token is null) return false;

        return DateTimeOffset.UtcNow < token.ExpiresAtUtc;
    }

    public async Task RevokeUserTokensAsync(string userId, DateTimeOffset revokedBeforeUtc, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var trimmedUserId = userId.Trim();

        var existing = await _session.LoadAsync<KyrolusMartenUserRevocation>(trimmedUserId, cancellationToken);
        if (existing is null)
        {
            _session.Store(new KyrolusMartenUserRevocation
            {
                Id = trimmedUserId,
                RevokedBeforeUtc = revokedBeforeUtc
            });
            await _session.SaveChangesAsync(cancellationToken);
            return;
        }

        if (revokedBeforeUtc > existing.RevokedBeforeUtc)
        {
            if (_session is DocumentSessionBase)
            {
                _session.Patch<KyrolusMartenUserRevocation>(u => u.Id == trimmedUserId && u.RevokedBeforeUtc < revokedBeforeUtc)
                    .Set(u => u.RevokedBeforeUtc, revokedBeforeUtc);
            }
            else
            {
                existing.RevokedBeforeUtc = revokedBeforeUtc;
                _session.Store(existing);
            }
            await _session.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<bool> IsUserTokenRevokedAsync(string userId, DateTimeOffset tokenIssuedAtUtc, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId)) return false;

        var userRev = await _session.LoadAsync<KyrolusMartenUserRevocation>(userId.Trim(), cancellationToken);
        if (userRev is null) return false;

        return tokenIssuedAtUtc.ToUnixTimeSeconds() <= userRev.RevokedBeforeUtc.ToUnixTimeSeconds();
    }

    public async Task<int> PurgeExpiredRevocationsAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var expired = await _session.Query<KyrolusMartenRevokedToken>()
            .Where(t => t.ExpiresAtUtc <= now)
            .ToListAsync(cancellationToken);

        foreach (var t in expired)
        {
            _session.Delete(t);
        }

        if (expired.Count > 0)
        {
            await _session.SaveChangesAsync(cancellationToken);
        }

        return expired.Count;
    }
}
