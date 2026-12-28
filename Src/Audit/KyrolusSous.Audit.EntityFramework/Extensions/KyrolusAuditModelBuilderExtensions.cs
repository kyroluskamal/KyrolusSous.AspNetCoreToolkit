using Microsoft.EntityFrameworkCore;

namespace KyrolusSous.Audit.EntityFramework;

/// <summary>
/// Entity Framework Core <see cref="ModelBuilder"/> extensions for configuring the audit table and indexes.
/// </summary>
public static class KyrolusAuditModelBuilderExtensions
{
    /// <summary>
    /// Configures the <see cref="KyrolusAuditRecord"/> entity mapping, column constraints, and query indexes.
    /// </summary>
    /// <param name="modelBuilder">The model builder to configure.</param>
    /// <param name="tableName">The database table name for audit records.</param>
    /// <param name="schema">Optional database schema name.</param>
    /// <returns>The configured <paramref name="modelBuilder"/> instance.</returns>
    public static ModelBuilder ApplyKyrolusAuditModel(
        this ModelBuilder modelBuilder,
        string tableName = "KyrolusAuditEntries",
        string? schema = null)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        modelBuilder.Entity<KyrolusAuditRecord>(entity =>
        {
            if (string.IsNullOrWhiteSpace(schema))
            {
                entity.ToTable(tableName);
            }
            else
            {
                entity.ToTable(tableName, schema);
            }

            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasMaxLength(64);
            entity.Property(e => e.EntityName).IsRequired().HasMaxLength(512);
            entity.Property(e => e.EntityId).IsRequired().HasMaxLength(512);
            entity.Property(e => e.UserId).HasMaxLength(512);
            entity.Property(e => e.UserName).HasMaxLength(512);
            entity.Property(e => e.TenantId).HasMaxLength(512);
            entity.Property(e => e.IpAddress).HasMaxLength(512);
            entity.Property(e => e.UserAgent).HasMaxLength(512);
            entity.Property(e => e.CorrelationId).HasMaxLength(512);
            entity.Property(e => e.TraceId).HasMaxLength(512);
            entity.Property(e => e.Reason).HasMaxLength(512);
            entity.Property(e => e.PreviousHash).HasMaxLength(128);
            entity.Property(e => e.EntryHash).HasMaxLength(128);
            entity.Property(e => e.ChangesJson).IsRequired();

            entity.HasIndex(e => new { e.EntityName, e.EntityId, e.TenantId, e.TimestampUtc });
            entity.HasIndex(e => new { e.UserId, e.TenantId, e.TimestampUtc });
            entity.HasIndex(e => e.CorrelationId);
            entity.HasIndex(e => e.TimestampUtc);
        });

        return modelBuilder;
    }
}
