namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Represents an immutable audit record describing an action performed on an entity.
/// </summary>
public sealed record KyrolusAuditEntry
{
    /// <summary>
    /// Gets the unique identifier of this audit entry.
    /// </summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Gets the logical or CLR type name of the audited entity.
    /// </summary>
    public required string EntityName { get; init; }

    /// <summary>
    /// Gets the serialized identifier of the audited entity.
    /// </summary>
    public required string EntityId { get; init; }

    /// <summary>
    /// Gets the action performed on the entity.
    /// </summary>
    public required KyrolusAuditAction Action { get; init; }

    /// <summary>
    /// Gets the identifier of the user who triggered the action, if available.
    /// </summary>
    public string? UserId { get; init; }

    /// <summary>
    /// Gets the display name of the user who triggered the action, if available.
    /// </summary>
    public string? UserName { get; init; }

    /// <summary>
    /// Gets the tenant identifier associated with the action, if applicable.
    /// </summary>
    public string? TenantId { get; init; }

    /// <summary>
    /// Gets the client IP address from which the action originated, if available.
    /// </summary>
    public string? IpAddress { get; init; }

    /// <summary>
    /// Gets the client user agent string, if available.
    /// </summary>
    public string? UserAgent { get; init; }

    /// <summary>
    /// Gets the correlation identifier linking this audit entry to a request or workflow.
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// Gets the distributed tracing identifier captured from <see cref="System.Diagnostics.Activity.Current"/>, if available.
    /// </summary>
    public string? TraceId { get; init; }

    /// <summary>
    /// Gets an optional human-readable reason explaining why the action occurred.
    /// </summary>
    public string? Reason { get; init; }

    /// <summary>
    /// Gets optional custom metadata associated with the audit entry.
    /// </summary>
    public IReadOnlyDictionary<string, string?>? Metadata { get; init; }

    /// <summary>
    /// Gets the SHA-256 hash of the preceding audit entry when hash chaining is enabled.
    /// </summary>
    public string? PreviousHash { get; init; }

    /// <summary>
    /// Gets the SHA-256 integrity hash computed for this audit entry when hash chaining is enabled.
    /// </summary>
    public string? EntryHash { get; init; }

    /// <summary>
    /// Gets the UTC timestamp when the audit entry was recorded.
    /// </summary>
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Gets the list of property-level changes associated with the action.
    /// </summary>
    public IReadOnlyList<KyrolusPropertyChange> Changes { get; init; } = [];
}
