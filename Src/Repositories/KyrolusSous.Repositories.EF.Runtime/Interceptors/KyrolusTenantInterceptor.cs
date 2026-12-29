using KyrolusSous.Repositories.EF.Abstractions.MultiTenancy;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace KyrolusSous.Repositories.EF.Runtime.Interceptors;

/// <summary>
/// EF Core <see cref="SaveChangesInterceptor"/> that automatically assigns the ambient <see cref="IKyrolusCurrentTenantContext.TenantId"/> to newly created entities.
/// </summary>
public sealed class KyrolusTenantInterceptor : SaveChangesInterceptor
{
    private readonly IKyrolusCurrentTenantContext tenantContext;

    public KyrolusTenantInterceptor(IKyrolusCurrentTenantContext tenantContext)
    {
        this.tenantContext = tenantContext ?? throw new ArgumentNullException(nameof(tenantContext));
    }
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is not null)
        {
            ApplyTenantId(eventData.Context);
        }

        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is not null)
        {
            ApplyTenantId(eventData.Context);
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void ApplyTenantId(DbContext context)
    {
        var tenantId = tenantContext.TenantId;
        var entries = context.ChangeTracker.Entries<IKyrolusTenantScopedEntity>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();
        if (entries.Count == 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            throw new InvalidOperationException(
                "Tenant context is required to save changes for tenant-scoped entities.");
        }

        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added)
            {
                if (string.IsNullOrWhiteSpace(entry.Entity.TenantId))
                {
                    entry.Entity.TenantId = tenantId;
                }
                else if (!string.Equals(entry.Entity.TenantId, tenantId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Cannot create tenant-scoped entity '{entry.Metadata.ClrType.Name}' for a different tenant.");
                }
                continue;
            }

            var tenantProp = entry.Property(nameof(IKyrolusTenantScopedEntity.TenantId));
            var originalTenantId = tenantProp.OriginalValue as string;
            var currentTenantId = entry.Entity.TenantId;

            if (!string.Equals(originalTenantId, tenantId, StringComparison.Ordinal) ||
                !string.Equals(currentTenantId, tenantId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Cross-tenant modification or deletion denied for entity '{entry.Metadata.ClrType.Name}'.");
            }
        }
    }
}
