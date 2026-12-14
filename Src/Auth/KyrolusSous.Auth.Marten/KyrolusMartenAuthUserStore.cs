using KyrolusSous.Auth.Abstractions;
using Marten;
using Marten.Internal.Sessions;
using Marten.Patching;

namespace KyrolusSous.Auth.Marten;

/// <summary>
/// Marten document store implementation of <see cref="IKyrolusAuthUserStore"/>,
/// <see cref="IKyrolusAtomicAuthUserLockoutStore"/>, and <see cref="IKyrolusAuthUserPasswordStore"/>.
/// </summary>
public class KyrolusMartenAuthUserStore
    : IKyrolusAuthUserStore, IKyrolusAtomicAuthUserLockoutStore, IKyrolusAuthUserPasswordStore
{
    private readonly IDocumentSession _session;

    public KyrolusMartenAuthUserStore(IDocumentSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public async ValueTask<KyrolusAuthUser?> FindByIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var doc = await _session.LoadAsync<KyrolusMartenAuthUser>(userId, cancellationToken);
        return doc?.ToAuthUser();
    }

    public async ValueTask<KyrolusAuthUser?> FindByUserNameAsync(string userName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);

        var normalized = KyrolusMartenAuthUser.NormalizeIdentifier(userName);
        var unique = await _session.LoadAsync<KyrolusMartenUniqueUserName>(normalized, cancellationToken);
        if (unique is not null)
        {
            var mapped = await _session.LoadAsync<KyrolusMartenAuthUser>(unique.UserId, cancellationToken);
            if (mapped is not null)
            {
                return mapped.ToAuthUser();
            }
        }

        var doc = await _session.Query<KyrolusMartenAuthUser>()
            .Where(u => u.NormalizedUserName == normalized
                || (u.NormalizedUserName == "" && u.UserName.ToUpper() == normalized))
            .OrderBy(u => u.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return doc?.ToAuthUser();
    }

    public async ValueTask<KyrolusAuthUser?> FindByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);

        var normalized = KyrolusMartenAuthUser.NormalizeIdentifier(email);
        var unique = await _session.LoadAsync<KyrolusMartenUniqueEmail>(normalized, cancellationToken);
        if (unique is not null)
        {
            var mapped = await _session.LoadAsync<KyrolusMartenAuthUser>(unique.UserId, cancellationToken);
            if (mapped is not null)
            {
                return mapped.ToAuthUser();
            }
        }

        var doc = await _session.Query<KyrolusMartenAuthUser>()
            .Where(u => u.NormalizedEmail == normalized
                || (u.NormalizedEmail == null && u.Email != null && u.Email.ToUpper() == normalized))
            .OrderBy(u => u.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return doc?.ToAuthUser();
    }

    public async ValueTask<KyrolusAuthUser?> FindByExternalLoginAsync(string provider, string providerKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);

        var mappingId = KyrolusMartenAuthUser.BuildExternalLoginId(provider, providerKey);
        var mapping = await _session.LoadAsync<KyrolusMartenExternalLoginMapping>(mappingId, cancellationToken);
        if (mapping is not null)
        {
            var mapped = await _session.LoadAsync<KyrolusMartenAuthUser>(mapping.UserId, cancellationToken);
            if (mapped is not null)
            {
                return mapped.ToAuthUser();
            }
        }

        var doc = await _session.Query<KyrolusMartenAuthUser>()
            .Where(u => u.ExternalLogins.Any(l => l.Provider == provider && l.ProviderKey == providerKey))
            .OrderBy(u => u.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return doc?.ToAuthUser();
    }

    public async ValueTask<KyrolusAuthUser> CreateAsync(KyrolusAuthUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(user.UserName);

        if (string.IsNullOrWhiteSpace(user.Id))
        {
            user.Id = Guid.NewGuid().ToString("N");
        }

        var doc = new KyrolusMartenAuthUser();
        doc.CopyFrom(user);

        var existingId = await _session.LoadAsync<KyrolusMartenAuthUser>(doc.Id, cancellationToken);
        if (existingId is not null)
        {
            throw new InvalidOperationException($"A user with ID '{doc.Id}' already exists.");
        }

        var existingUserName = await _session.LoadAsync<KyrolusMartenUniqueUserName>(doc.NormalizedUserName, cancellationToken);
        if (existingUserName is not null)
        {
            throw new InvalidOperationException($"A user with username '{doc.UserName}' already exists.");
        }

        if (doc.NormalizedEmail is not null)
        {
            var existingEmail = await _session.LoadAsync<KyrolusMartenUniqueEmail>(doc.NormalizedEmail, cancellationToken);
            if (existingEmail is not null)
            {
                throw new InvalidOperationException($"A user with email '{doc.Email}' already exists.");
            }
        }

        _session.Insert(doc);
        _session.Insert(new KyrolusMartenUniqueUserName
        {
            Id = doc.NormalizedUserName,
            UserId = doc.Id
        });

        if (doc.NormalizedEmail is not null)
        {
            _session.Insert(new KyrolusMartenUniqueEmail
            {
                Id = doc.NormalizedEmail,
                UserId = doc.Id
            });
        }

        await _session.SaveChangesAsync(cancellationToken);

        return doc.ToAuthUser();
    }

    public async ValueTask AddExternalLoginAsync(string userId, string provider, string providerKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);

        var trimmedProvider = provider.Trim();
        var trimmedKey = providerKey.Trim();
        var mappingId = KyrolusMartenAuthUser.BuildExternalLoginId(trimmedProvider, trimmedKey);

        var existingMapping = await _session.LoadAsync<KyrolusMartenExternalLoginMapping>(mappingId, cancellationToken);
        if (existingMapping is not null)
        {
            if (string.Equals(existingMapping.UserId, userId, StringComparison.Ordinal))
            {
                return;
            }

            throw new InvalidOperationException(
                $"External login '{trimmedProvider}' is already linked to another user.");
        }

        var doc = await _session.LoadAsync<KyrolusMartenAuthUser>(userId, cancellationToken);
        if (doc is null)
        {
            throw new InvalidOperationException($"User with ID '{userId}' was not found.");
        }

        _session.Insert(new KyrolusMartenExternalLoginMapping
        {
            Id = mappingId,
            UserId = userId,
            Provider = trimmedProvider,
            ProviderKey = trimmedKey
        });

        if (!doc.ExternalLogins.Any(l => l.Provider == trimmedProvider && l.ProviderKey == trimmedKey))
        {
            var entry = new KyrolusMartenExternalLogin
            {
                Provider = trimmedProvider,
                ProviderKey = trimmedKey
            };

            if (_session is DocumentSessionBase)
            {
                _session.Patch<KyrolusMartenAuthUser>(userId).Append(u => u.ExternalLogins, entry);
            }
            else
            {
                doc.ExternalLogins.Add(entry);
                _session.Store(doc);
            }
        }

        await _session.SaveChangesAsync(cancellationToken);
    }

    public async ValueTask RecordFailedAttemptAsync(string userId, int accessFailedCount, DateTimeOffset? lockoutEnd, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var clampedCount = Math.Max(0, accessFailedCount);

        var doc = await _session.LoadAsync<KyrolusMartenAuthUser>(userId, cancellationToken);
        if (doc is null)
        {
            return;
        }

        var nextCount = Math.Max(doc.AccessFailedCount, clampedCount);
        var nextLockoutEnd = lockoutEnd.HasValue && (!doc.LockoutEnd.HasValue || lockoutEnd.Value > doc.LockoutEnd.Value)
            ? lockoutEnd
            : doc.LockoutEnd;

        if (_session is DocumentSessionBase)
        {
            var patch = _session.Patch<KyrolusMartenAuthUser>(userId);
            if (nextCount > doc.AccessFailedCount)
            {
                patch.Set(u => u.AccessFailedCount, nextCount);
            }

            if (nextLockoutEnd != doc.LockoutEnd)
            {
                patch.Set(u => u.LockoutEnd, nextLockoutEnd);
            }

            await _session.SaveChangesAsync(cancellationToken);
            return;
        }

        doc.AccessFailedCount = nextCount;
        doc.LockoutEnd = nextLockoutEnd;
        _session.Store(doc);
        await _session.SaveChangesAsync(cancellationToken);
    }

    public async ValueTask<int> IncrementFailedAttemptAsync(
        string userId,
        int maxFailedAttempts,
        TimeSpan lockoutDuration,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var threshold = Math.Max(1, maxFailedAttempts);
        var candidateLockoutEnd = now.Add(lockoutDuration);

        if (_session is DocumentSessionBase)
        {
            _session.Patch<KyrolusMartenAuthUser>(userId).Increment(u => u.AccessFailedCount, 1);
            await _session.SaveChangesAsync(cancellationToken);

            var current = await _session.Query<KyrolusMartenAuthUser>()
                .Where(u => u.Id == userId)
                .Select(u => new { u.AccessFailedCount, u.LockoutEnd })
                .FirstOrDefaultAsync(cancellationToken);

            if (current is null)
            {
                return 0;
            }

            if (current.AccessFailedCount >= threshold
                && (!current.LockoutEnd.HasValue || candidateLockoutEnd > current.LockoutEnd.Value))
            {
                _session.Patch<KyrolusMartenAuthUser>(userId).Set(u => u.LockoutEnd, candidateLockoutEnd);
                await _session.SaveChangesAsync(cancellationToken);
            }

            return current.AccessFailedCount;
        }

        var doc = await _session.LoadAsync<KyrolusMartenAuthUser>(userId, cancellationToken);
        if (doc is null)
        {
            return 0;
        }

        doc.AccessFailedCount++;
        if (doc.AccessFailedCount >= threshold
            && (!doc.LockoutEnd.HasValue || candidateLockoutEnd > doc.LockoutEnd.Value))
        {
            doc.LockoutEnd = candidateLockoutEnd;
        }

        _session.Store(doc);
        await _session.SaveChangesAsync(cancellationToken);
        return doc.AccessFailedCount;
    }

    public async ValueTask ResetFailedAttemptsAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        if (_session is DocumentSessionBase)
        {
            _session.Patch<KyrolusMartenAuthUser>(userId)
                .Set(u => u.AccessFailedCount, 0)
                .Set(u => u.LockoutEnd, (DateTimeOffset?)null);
            await _session.SaveChangesAsync(cancellationToken);
            return;
        }

        var doc = await _session.LoadAsync<KyrolusMartenAuthUser>(userId, cancellationToken);
        if (doc is not null)
        {
            doc.AccessFailedCount = 0;
            doc.LockoutEnd = null;
            _session.Store(doc);
            await _session.SaveChangesAsync(cancellationToken);
        }
    }

    public async ValueTask UpdatePasswordHashAsync(string userId, string newPasswordHash, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPasswordHash);

        if (_session is DocumentSessionBase)
        {
            _session.Patch<KyrolusMartenAuthUser>(userId)
                .Set(u => u.PasswordHash, newPasswordHash);
            await _session.SaveChangesAsync(cancellationToken);
            return;
        }

        var doc = await _session.LoadAsync<KyrolusMartenAuthUser>(userId, cancellationToken);
        if (doc is not null)
        {
            doc.PasswordHash = newPasswordHash;
            _session.Store(doc);
            await _session.SaveChangesAsync(cancellationToken);
        }
    }
}
