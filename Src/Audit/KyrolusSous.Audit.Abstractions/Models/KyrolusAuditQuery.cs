namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Defines filtering and pagination criteria for querying audit entries.
/// </summary>
public sealed record KyrolusAuditQuery
{
    /// <summary>
    /// Gets the optional entity name filter.
    /// </summary>
    public string? EntityName { get; init; }

    /// <summary>
    /// Gets the optional entity identifier filter.
    /// </summary>
    public string? EntityId { get; init; }

    /// <summary>
    /// Gets the optional user identifier filter.
    /// </summary>
    public string? UserId { get; init; }

    /// <summary>
    /// Gets the optional tenant identifier filter.
    /// </summary>
    public string? TenantId { get; init; }

    /// <summary>
    /// Gets the optional audit action filter.
    /// </summary>
    public KyrolusAuditAction? Action { get; init; }

    /// <summary>
    /// Gets the inclusive lower bound UTC timestamp filter.
    /// </summary>
    public DateTimeOffset? FromUtc { get; init; }

    /// <summary>
    /// Gets the inclusive upper bound UTC timestamp filter.
    /// </summary>
    public DateTimeOffset? ToUtc { get; init; }

    /// <summary>
    /// Gets the optional correlation identifier filter.
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// Gets the 1-based page number to return.
    /// </summary>
    public int Page { get; init; } = 1;

    /// <summary>
    /// Gets the maximum number of entries to return per page.
    /// </summary>
    public int PageSize { get; init; } = 50;
}
