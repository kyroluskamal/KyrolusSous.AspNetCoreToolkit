using KyrolusSous.Auth.TokenRevocation;
using Microsoft.EntityFrameworkCore;

namespace KyrolusSous.Auth.EntityFramework;

public class KyrolusEfTokenBlacklist<TContext>(TContext context, KyrolusTokenRevocationOptions? options = null) : IKyrolusTokenBlacklist where TContext : DbContext
{
    private readonly TContext _context = context ?? throw new ArgumentNullException(nameof(context));
    private readonly KyrolusTokenRevocationOptions _options = options ?? new KyrolusTokenRevocationOptions();

    public async Task RevokeTokenAsync(string jti, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        var effectiveExpiresAtUtc = expiresAtUtc.Add(_options.GetEffectiveClockSkew());
        if (effectiveExpiresAtUtc <= DateTimeOffset.UtcNow) return;

        var trimmedJti = jti.Trim();
        var existing = await _context.Set<KyrolusEfRevokedTokenEntity>().FindAsync([trimmedJti], cancellationToken);
        if (existing is null)
        {
            _context.Set<KyrolusEfRevokedTokenEntity>().Add(new KyrolusEfRevokedTokenEntity
            {
                Jti = trimmedJti,
                ExpiresAtUtc = effectiveExpiresAtUtc
            });
            await _context.SaveChangesAsync(cancellationToken);
        }
        else if (effectiveExpiresAtUtc > existing.ExpiresAtUtc)
        {
            existing.ExpiresAtUtc = effectiveExpiresAtUtc;
            await _context.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<bool> IsTokenRevokedAsync(string jti, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jti)) return false;

        var entity = await _context.Set<KyrolusEfRevokedTokenEntity>()
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Jti == jti.Trim(), cancellationToken);

        if (entity is null) return false;

        return DateTimeOffset.UtcNow < entity.ExpiresAtUtc;
    }

    private bool SupportsExecuteUpdate() =>
        !string.IsNullOrEmpty(_context.Database.ProviderName)
        && !string.Equals(_context.Database.ProviderName, "Microsoft.EntityFrameworkCore.InMemory", StringComparison.Ordinal);

    public async Task RevokeUserTokensAsync(string userId, DateTimeOffset revokedBeforeUtc, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var trimmedUserId = userId.Trim();

        if (SupportsExecuteUpdate())
        {
            var updated = await _context.Set<KyrolusEfUserRevocationEntity>()
                .Where(u => u.UserId == trimmedUserId && u.RevokedBeforeUtc < revokedBeforeUtc)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.RevokedBeforeUtc, revokedBeforeUtc), cancellationToken);
            if (updated > 0) return;

            var exists = await _context.Set<KyrolusEfUserRevocationEntity>()
                .AsNoTracking()
                .AnyAsync(u => u.UserId == trimmedUserId, cancellationToken);
            if (exists) return;

            _context.Set<KyrolusEfUserRevocationEntity>().Add(new KyrolusEfUserRevocationEntity
            {
                UserId = trimmedUserId,
                RevokedBeforeUtc = revokedBeforeUtc
            });
            await _context.SaveChangesAsync(cancellationToken);
            return;
        }

        var existing = await _context.Set<KyrolusEfUserRevocationEntity>().FindAsync([trimmedUserId], cancellationToken);
        if (existing is null)
        {
            _context.Set<KyrolusEfUserRevocationEntity>().Add(new KyrolusEfUserRevocationEntity
            {
                UserId = trimmedUserId,
                RevokedBeforeUtc = revokedBeforeUtc
            });
            await _context.SaveChangesAsync(cancellationToken);
        }
        else if (revokedBeforeUtc > existing.RevokedBeforeUtc)
        {
            existing.RevokedBeforeUtc = revokedBeforeUtc;
            await _context.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<bool> IsUserTokenRevokedAsync(string userId, DateTimeOffset tokenIssuedAtUtc, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId)) return false;

        var entity = await _context.Set<KyrolusEfUserRevocationEntity>()
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserId == userId.Trim(), cancellationToken);

        if (entity is null) return false;

        return tokenIssuedAtUtc.ToUnixTimeSeconds() <= entity.RevokedBeforeUtc.ToUnixTimeSeconds();
    }

    public async Task<int> PurgeExpiredRevocationsAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var expired = await _context.Set<KyrolusEfRevokedTokenEntity>()
            .Where(t => t.ExpiresAtUtc <= now)
            .ToListAsync(cancellationToken);

        if (expired.Count > 0)
        {
            _context.Set<KyrolusEfRevokedTokenEntity>().RemoveRange(expired);
            return await _context.SaveChangesAsync(cancellationToken);
        }

        return 0;
    }
}
