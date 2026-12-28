namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Defines persistence and query operations for storing and retrieving audit entries.
/// </summary>
public interface IKyrolusAuditStore
{
    /// <summary>
    /// Persists one or more audit entries to the backing store.
    /// </summary>
    /// <param name="entries">The audit entries to save.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task SaveAuditEntriesAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the audit history for a specific entity instance.
    /// </summary>
    /// <param name="entityName">The name of the entity type.</param>
    /// <param name="entityId">The unique identifier of the entity instance.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A list of audit entries ordered from newest to oldest.</returns>
    Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(string entityName, string entityId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves recent audit activity performed by a specific user.
    /// </summary>
    /// <param name="userId">The user identifier to filter by.</param>
    /// <param name="limit">The maximum number of entries to return.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A list of audit entries ordered from newest to oldest.</returns>
    Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(string userId, int limit = 50, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the audit history for a specific entity instance scoped to a tenant.
    /// </summary>
    /// <param name="entityName">The name of the entity type.</param>
    /// <param name="entityId">The unique identifier of the entity instance.</param>
    /// <param name="tenantId">The tenant identifier used to isolate results, or <see langword="null"/> for no explicit override.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A list of audit entries ordered from newest to oldest.</returns>
    Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(string entityName, string entityId, string? tenantId, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("This IKyrolusAuditStore implementation does not override tenant-scoped GetEntityHistoryAsync.");

    /// <summary>
    /// Retrieves recent audit activity performed by a specific user scoped to a tenant.
    /// </summary>
    /// <param name="userId">The user identifier to filter by.</param>
    /// <param name="tenantId">The tenant identifier used to isolate results, or <see langword="null"/> for no explicit override.</param>
    /// <param name="limit">The maximum number of entries to return.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A list of audit entries ordered from newest to oldest.</returns>
    Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(string userId, string? tenantId, int limit = 50, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("This IKyrolusAuditStore implementation does not override tenant-scoped GetUserActivityAsync.");

    /// <summary>
    /// Queries audit entries using filtering and pagination criteria.
    /// </summary>
    /// <param name="query">The filter and pagination options.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A paginated query result containing matching entries and total count.</returns>
    Task<KyrolusAuditQueryResult> QueryAsync(KyrolusAuditQuery query, CancellationToken cancellationToken = default)
        => Task.FromResult(new KyrolusAuditQueryResult { Page = Math.Max(1, query.Page), PageSize = Math.Max(0, query.PageSize) });

    /// <summary>
    /// Deletes audit entries older than the specified UTC cutoff timestamp.
    /// </summary>
    /// <param name="cutoffUtc">Entries with <see cref="KyrolusAuditEntry.TimestampUtc"/> earlier than this value are removed.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The number of deleted audit entries.</returns>
    Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
        => Task.FromResult(0);
}
