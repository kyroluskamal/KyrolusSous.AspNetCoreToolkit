using Microsoft.EntityFrameworkCore;

namespace KyrolusSous.Audit.EntityFramework;

/// <summary>
/// Dedicated Entity Framework Core <see cref="DbContext"/> for storing <see cref="KyrolusAuditRecord"/> rows.
/// </summary>
/// <param name="options">The options used to configure this context.</param>
public sealed class KyrolusAuditDbContext(DbContextOptions<KyrolusAuditDbContext> options) : DbContext(options)
{
    /// <summary>
    /// Gets the set of persisted audit records.
    /// </summary>
    public DbSet<KyrolusAuditRecord> AuditEntries => Set<KyrolusAuditRecord>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyKyrolusAuditModel();
        base.OnModelCreating(modelBuilder);
    }
}
