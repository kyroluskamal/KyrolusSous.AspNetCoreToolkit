using System.Collections.Concurrent;
using JasperFx;
using KyrolusSous.Auth.MagicLink;
using Marten;
using Marten.Exceptions;
using Marten.Internal.Sessions;
using Marten.Patching;

namespace KyrolusSous.Auth.Marten;

public class KyrolusMartenMagicLinkDocument
{
    public string Id { get; set; } = string.Empty; // TokenHash
    public string UserId { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public bool IsConsumed { get; set; }

    public KyrolusMagicLinkRecord ToRecord()
    {
        return new KyrolusMagicLinkRecord(Id, UserId, Email, ExpiresAtUtc);
    }
}

/// <summary>
/// Atomic consumption marker enforcing single-use magic-link redemption via PostgreSQL primary-key uniqueness.
/// </summary>
public class KyrolusMartenConsumedMagicLink
{
    public string Id { get; set; } = string.Empty; // TokenHash
    public DateTimeOffset ConsumedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
}

public class KyrolusMartenMagicLinkStore(IDocumentSession session) : IKyrolusMagicLinkStore
{
    private static readonly ConcurrentDictionary<string, byte> InFlightClaims = new(StringComparer.Ordinal);
    private readonly IDocumentSession _session = session ?? throw new ArgumentNullException(nameof(session));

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

        var doc = new KyrolusMartenMagicLinkDocument
        {
            Id = tokenHash.Trim(),
            UserId = userId.Trim(),
            Email = email.Trim(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = expiresAtUtc,
            IsConsumed = false
        };

        _session.Insert(doc);
        await _session.SaveChangesAsync(cancellationToken);
    }

    public async Task<KyrolusMagicLinkRecord?> ConsumeTokenAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tokenHash)) return null;

        var trimmedHash = tokenHash.Trim();
        if (!InFlightClaims.TryAdd(trimmedHash, 0))
        {
            return null;
        }

        try
        {
            var doc = await _session.LoadAsync<KyrolusMartenMagicLinkDocument>(trimmedHash, cancellationToken);
            if (doc is null || doc.IsConsumed) return null;

            var alreadyConsumed = await _session.LoadAsync<KyrolusMartenConsumedMagicLink>(trimmedHash, cancellationToken);
            if (alreadyConsumed is not null) return null;

            var now = DateTimeOffset.UtcNow;
            if (now > doc.ExpiresAtUtc)
            {
                return null;
            }

            _session.Insert(new KyrolusMartenConsumedMagicLink
            {
                Id = trimmedHash,
                ConsumedAtUtc = now,
                ExpiresAtUtc = doc.ExpiresAtUtc
            });

            if (_session is DocumentSessionBase)
            {
                _session.Patch<KyrolusMartenMagicLinkDocument>(trimmedHash).Set(m => m.IsConsumed, true);
            }
            else
            {
                doc.IsConsumed = true;
                _session.Store(doc);
            }

            try
            {
                await _session.SaveChangesAsync(cancellationToken);
            }
            catch (DocumentAlreadyExistsException)
            {
                return null;
            }
            catch (MartenCommandException ex) when (IsUniqueConstraintViolation(ex))
            {
                return null;
            }

            return doc.ToRecord();
        }
        finally
        {
            InFlightClaims.TryRemove(trimmedHash, out _);
        }
    }

    public async Task<int> PurgeExpiredTokensAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var expired = await _session.Query<KyrolusMartenMagicLinkDocument>()
            .Where(m => m.ExpiresAtUtc <= now || m.IsConsumed)
            .ToListAsync(cancellationToken);

        foreach (var d in expired)
        {
            _session.Delete(d);
        }

        var expiredMarkers = await _session.Query<KyrolusMartenConsumedMagicLink>()
            .Where(m => m.ExpiresAtUtc <= now)
            .ToListAsync(cancellationToken);

        foreach (var marker in expiredMarkers)
        {
            _session.Delete(marker);
        }

        if (expired.Count > 0 || expiredMarkers.Count > 0)
        {
            await _session.SaveChangesAsync(cancellationToken);
        }

        return expired.Count;
    }

    private static bool IsUniqueConstraintViolation(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current.Message.Contains("23505", StringComparison.Ordinal)
                || current.Message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
