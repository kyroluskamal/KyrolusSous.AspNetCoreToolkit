using KyrolusSous.Auth.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace KyrolusSous.Auth.EntityFramework;

/// <summary>
/// Entity Framework Core implementation of <see cref="IKyrolusAuthUserStore"/>,
/// <see cref="IKyrolusAtomicAuthUserLockoutStore"/>, and <see cref="IKyrolusAuthUserPasswordStore"/>.
/// </summary>
public class KyrolusEfAuthUserStore<TDbContext>
    : IKyrolusAuthUserStore, IKyrolusAtomicAuthUserLockoutStore, IKyrolusAuthUserPasswordStore
    where TDbContext : DbContext
{
    protected readonly TDbContext Db;

    public KyrolusEfAuthUserStore(TDbContext db)
    {
        Db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async ValueTask<KyrolusAuthUser?> FindByIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var entity = await Db.Set<KyrolusEfAuthUserEntity>()
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        return entity?.ToAuthUser();
    }

    public async ValueTask<KyrolusAuthUser?> FindByUserNameAsync(string userName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);

        var normalized = KyrolusEfAuthUserEntity.NormalizeIdentifier(userName);
        var entity = await Db.Set<KyrolusEfAuthUserEntity>()
            .AsNoTracking()
            .Where(u => u.NormalizedUserName == normalized
                || (u.NormalizedUserName == "" && u.UserName.ToUpper() == normalized))
            .OrderBy(u => u.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return entity?.ToAuthUser();
    }

    public async ValueTask<KyrolusAuthUser?> FindByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);

        var normalized = KyrolusEfAuthUserEntity.NormalizeIdentifier(email);
        var entity = await Db.Set<KyrolusEfAuthUserEntity>()
            .AsNoTracking()
            .Where(u => u.NormalizedEmail == normalized
                || (u.NormalizedEmail == null && u.Email != null && u.Email.ToUpper() == normalized))
            .OrderBy(u => u.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return entity?.ToAuthUser();
    }

    public async ValueTask<KyrolusAuthUser?> FindByExternalLoginAsync(string provider, string providerKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);

        var login = await Db.Set<KyrolusEfExternalLoginEntity>()
            .AsNoTracking()
            .Include(l => l.User)
            .FirstOrDefaultAsync(l => l.Provider == provider && l.ProviderKey == providerKey, cancellationToken);

        return login?.User?.ToAuthUser();
    }

    public async ValueTask<KyrolusAuthUser> CreateAsync(KyrolusAuthUser user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(user.UserName);

        if (string.IsNullOrWhiteSpace(user.Id))
        {
            user.Id = Guid.NewGuid().ToString("N");
        }

        var entity = new KyrolusEfAuthUserEntity();
        entity.CopyFrom(user);

        var duplicateId = await Db.Set<KyrolusEfAuthUserEntity>()
            .AsNoTracking()
            .AnyAsync(u => u.Id == entity.Id, cancellationToken);
        if (duplicateId)
        {
            throw new InvalidOperationException($"A user with ID '{entity.Id}' already exists.");
        }

        var duplicateUserName = await Db.Set<KyrolusEfAuthUserEntity>()
            .AsNoTracking()
            .AnyAsync(u => u.NormalizedUserName == entity.NormalizedUserName
                || (u.NormalizedUserName == "" && u.UserName.ToUpper() == entity.NormalizedUserName), cancellationToken);
        if (duplicateUserName)
        {
            throw new InvalidOperationException($"A user with username '{entity.UserName}' already exists.");
        }

        if (entity.NormalizedEmail is not null)
        {
            var duplicateEmail = await Db.Set<KyrolusEfAuthUserEntity>()
                .AsNoTracking()
                .AnyAsync(u => u.NormalizedEmail == entity.NormalizedEmail
                    || (u.NormalizedEmail == null && u.Email != null && u.Email.ToUpper() == entity.NormalizedEmail), cancellationToken);
            if (duplicateEmail)
            {
                throw new InvalidOperationException($"A user with email '{entity.Email}' already exists.");
            }
        }

        await Db.Set<KyrolusEfAuthUserEntity>().AddAsync(entity, cancellationToken);
        await Db.SaveChangesAsync(cancellationToken);

        return entity.ToAuthUser();
    }

    public async ValueTask AddExternalLoginAsync(string userId, string provider, string providerKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);

        var existing = await Db.Set<KyrolusEfExternalLoginEntity>()
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.Provider == provider && l.ProviderKey == providerKey, cancellationToken);

        if (existing is not null)
        {
            if (string.Equals(existing.UserId, userId, StringComparison.Ordinal))
            {
                return;
            }

            throw new InvalidOperationException(
                $"External login '{provider}' is already linked to another user.");
        }

        var login = new KyrolusEfExternalLoginEntity
        {
            UserId = userId,
            Provider = provider,
            ProviderKey = providerKey
        };

        await Db.Set<KyrolusEfExternalLoginEntity>().AddAsync(login, cancellationToken);
        await Db.SaveChangesAsync(cancellationToken);
    }

    private bool SupportsExecuteUpdate() =>
        !string.IsNullOrEmpty(Db.Database.ProviderName)
        && !string.Equals(Db.Database.ProviderName, "Microsoft.EntityFrameworkCore.InMemory", StringComparison.Ordinal);

    public async ValueTask RecordFailedAttemptAsync(string userId, int accessFailedCount, DateTimeOffset? lockoutEnd, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var clampedCount = Math.Max(0, accessFailedCount);

        if (SupportsExecuteUpdate())
        {
            await Db.Set<KyrolusEfAuthUserEntity>()
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(
                        u => u.AccessFailedCount,
                        u => u.AccessFailedCount > clampedCount ? u.AccessFailedCount : clampedCount)
                    .SetProperty(
                        u => u.LockoutEnd,
                        u => lockoutEnd != null && (u.LockoutEnd == null || lockoutEnd > u.LockoutEnd)
                            ? lockoutEnd
                            : u.LockoutEnd),
                    cancellationToken);
            return;
        }

        var entity = await Db.Set<KyrolusEfAuthUserEntity>().FindAsync([userId], cancellationToken);
        if (entity is not null)
        {
            if (clampedCount > entity.AccessFailedCount)
            {
                entity.AccessFailedCount = clampedCount;
            }

            if (lockoutEnd.HasValue && (!entity.LockoutEnd.HasValue || lockoutEnd.Value > entity.LockoutEnd.Value))
            {
                entity.LockoutEnd = lockoutEnd;
            }

            await Db.SaveChangesAsync(cancellationToken);
        }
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

        if (SupportsExecuteUpdate())
        {
            await Db.Set<KyrolusEfAuthUserEntity>()
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(u => u.AccessFailedCount, u => u.AccessFailedCount + 1)
                    .SetProperty(
                        u => u.LockoutEnd,
                        u => u.AccessFailedCount + 1 >= threshold
                            && (u.LockoutEnd == null || candidateLockoutEnd > u.LockoutEnd)
                            ? candidateLockoutEnd
                            : u.LockoutEnd),
                    cancellationToken);

            return await Db.Set<KyrolusEfAuthUserEntity>()
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => u.AccessFailedCount)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var entity = await Db.Set<KyrolusEfAuthUserEntity>().FindAsync([userId], cancellationToken);
        if (entity is null)
        {
            return 0;
        }

        entity.AccessFailedCount++;
        if (entity.AccessFailedCount >= threshold
            && (!entity.LockoutEnd.HasValue || candidateLockoutEnd > entity.LockoutEnd.Value))
        {
            entity.LockoutEnd = candidateLockoutEnd;
        }

        await Db.SaveChangesAsync(cancellationToken);
        return entity.AccessFailedCount;
    }

    public async ValueTask ResetFailedAttemptsAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        if (SupportsExecuteUpdate())
        {
            await Db.Set<KyrolusEfAuthUserEntity>()
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(u => u.AccessFailedCount, 0)
                    .SetProperty(u => u.LockoutEnd, (DateTimeOffset?)null),
                    cancellationToken);
            return;
        }

        var entity = await Db.Set<KyrolusEfAuthUserEntity>().FindAsync([userId], cancellationToken);
        if (entity is not null)
        {
            entity.AccessFailedCount = 0;
            entity.LockoutEnd = null;
            await Db.SaveChangesAsync(cancellationToken);
        }
    }

    public async ValueTask UpdatePasswordHashAsync(string userId, string newPasswordHash, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPasswordHash);

        if (SupportsExecuteUpdate())
        {
            await Db.Set<KyrolusEfAuthUserEntity>()
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(u => u.PasswordHash, newPasswordHash),
                    cancellationToken);
            return;
        }

        var entity = await Db.Set<KyrolusEfAuthUserEntity>().FindAsync([userId], cancellationToken);
        if (entity is not null)
        {
            entity.PasswordHash = newPasswordHash;
            await Db.SaveChangesAsync(cancellationToken);
        }
    }
}
