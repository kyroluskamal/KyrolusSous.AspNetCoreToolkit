using KyrolusSous.Auth.MagicLink;
using Microsoft.EntityFrameworkCore;

namespace KyrolusSous.Auth.EntityFramework;

public class KyrolusEfMagicLinkStore<TContext>(TContext context) : IKyrolusMagicLinkStore where TContext : DbContext
{
    private readonly TContext _context = context ?? throw new ArgumentNullException(nameof(context));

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

        var entity = new KyrolusEfMagicLinkEntity
        {
            TokenHash = tokenHash.Trim(),
            UserId = userId.Trim(),
            Email = email.Trim(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = expiresAtUtc,
            IsConsumed = false
        };

        _context.Set<KyrolusEfMagicLinkEntity>().Add(entity);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<KyrolusMagicLinkRecord?> ConsumeTokenAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tokenHash)) return null;

        var trimmedHash = tokenHash.Trim();
        var now = DateTimeOffset.UtcNow;

        if (!string.IsNullOrEmpty(_context.Database.ProviderName)
            && !string.Equals(_context.Database.ProviderName, "Microsoft.EntityFrameworkCore.InMemory", StringComparison.Ordinal))
        {
            var affected = await _context.Set<KyrolusEfMagicLinkEntity>()
                .Where(m => m.TokenHash == trimmedHash && !m.IsConsumed && m.ExpiresAtUtc >= now)
                .ExecuteUpdateAsync(setters => setters.SetProperty(m => m.IsConsumed, true), cancellationToken);

            if (affected != 1)
            {
                return null;
            }

            var consumed = await _context.Set<KyrolusEfMagicLinkEntity>()
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.TokenHash == trimmedHash, cancellationToken);

            return consumed?.ToRecord();
        }

        var entity = await _context.Set<KyrolusEfMagicLinkEntity>()
            .FirstOrDefaultAsync(m => m.TokenHash == trimmedHash && !m.IsConsumed, cancellationToken);

        if (entity is null) return null;

        entity.IsConsumed = true;
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return null;
        }

        if (now > entity.ExpiresAtUtc)
        {
            return null;
        }

        return entity.ToRecord();
    }

    public async Task<int> PurgeExpiredTokensAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var expired = await _context.Set<KyrolusEfMagicLinkEntity>()
            .Where(m => m.ExpiresAtUtc <= now || m.IsConsumed)
            .ToListAsync(cancellationToken);

        if (expired.Count > 0)
        {
            _context.Set<KyrolusEfMagicLinkEntity>().RemoveRange(expired);
            return await _context.SaveChangesAsync(cancellationToken);
        }

        return 0;
    }
}
