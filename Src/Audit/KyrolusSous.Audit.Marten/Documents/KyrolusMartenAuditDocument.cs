using KyrolusSous.Audit.Abstractions;

namespace KyrolusSous.Audit.Marten;

/// <summary>
/// Marten document representing a persisted audit entry in PostgreSQL.
/// </summary>
public sealed class KyrolusMartenAuditDocument
{
    /// <summary>
    /// Gets or sets the unique identifier of this audit document.
    /// </summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Gets or sets the audited entity type name.
    /// </summary>
    public string EntityName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the audited entity identifier.
    /// </summary>
    public string EntityId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the action performed on the entity.
    /// </summary>
    public KyrolusAuditAction Action { get; set; }

    /// <summary>
    /// Gets or sets the identifier of the acting user.
    /// </summary>
    public string? UserId { get; set; }

    /// <summary>
    /// Gets or sets the display name of the acting user.
    /// </summary>
    public string? UserName { get; set; }

    /// <summary>
    /// Gets or sets the tenant identifier associated with the document.
    /// </summary>
    public string? TenantId { get; set; }

    /// <summary>
    /// Gets or sets the client IP address.
    /// </summary>
    public string? IpAddress { get; set; }

    /// <summary>
    /// Gets or sets the client user agent string.
    /// </summary>
    public string? UserAgent { get; set; }

    /// <summary>
    /// Gets or sets the correlation identifier linking this document to a request or workflow.
    /// </summary>
    public string? CorrelationId { get; set; }

    /// <summary>
    /// Gets or sets the distributed trace identifier.
    /// </summary>
    public string? TraceId { get; set; }

    /// <summary>
    /// Gets or sets an optional reason describing why the action occurred.
    /// </summary>
    public string? Reason { get; set; }

    /// <summary>
    /// Gets or sets optional custom metadata associated with the audit document.
    /// </summary>
    public Dictionary<string, string?>? Metadata { get; set; }

    /// <summary>
    /// Gets or sets the hash of the preceding audit entry when hash chaining is enabled.
    /// </summary>
    public string? PreviousHash { get; set; }

    /// <summary>
    /// Gets or sets the SHA-256 integrity hash of this audit document.
    /// </summary>
    public string? EntryHash { get; set; }

    /// <summary>
    /// Gets or sets the UTC timestamp when the audit document was created.
    /// </summary>
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Gets or sets the property-level changes recorded for the action.
    /// </summary>
    public List<KyrolusPropertyChange> Changes { get; set; } = [];
}
