using Marten;

namespace KyrolusSous.Audit.Marten;

/// <summary>
/// Marten <see cref="StoreOptions"/> extensions for configuring audit document mapping and indexes.
/// </summary>
public static class KyrolusAuditMartenExtensions
{
    /// <summary>
    /// Configures identity and secondary indexes for <see cref="KyrolusMartenAuditDocument"/>.
    /// </summary>
    /// <param name="options">The Marten store options to configure.</param>
    /// <returns>The configured <paramref name="options"/> instance.</returns>
    public static StoreOptions ConfigureKyrolusAudit(this StoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.Schema.For<KyrolusMartenAuditDocument>()
            .Identity(x => x.Id)
            .Index(x => x.EntityName)
            .Index(x => x.EntityId)
            .Index(x => x.UserId)
            .Index(x => x.TenantId)
            .Index(x => x.CorrelationId)
            .Index(x => x.TimestampUtc);

        return options;
    }
}
