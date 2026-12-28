namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Represents a paginated result returned from querying an audit store.
/// </summary>
public sealed record KyrolusAuditQueryResult
{
    /// <summary>
    /// Gets the audit entries for the requested page.
    /// </summary>
    public IReadOnlyList<KyrolusAuditEntry> Items { get; init; } = [];

    /// <summary>
    /// Gets the total number of entries matching the query before pagination.
    /// </summary>
    public int TotalCount { get; init; }

    /// <summary>
    /// Gets the 1-based page number returned.
    /// </summary>
    public int Page { get; init; } = 1;

    /// <summary>
    /// Gets the page size applied to the query.
    /// </summary>
    public int PageSize { get; init; } = 50;
}
