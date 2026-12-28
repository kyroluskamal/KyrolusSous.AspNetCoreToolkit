using KyrolusSous.Audit.Abstractions;

namespace KyrolusSous.Audit.Core;

/// <summary>
/// Fans out audit writes and purges across multiple <see cref="IKyrolusAuditStore"/> sinks while delegating reads to the first store.
/// </summary>
/// <param name="stores">The ordered collection of target audit stores.</param>
public sealed class KyrolusCompositeAuditStore(IEnumerable<IKyrolusAuditStore> stores) : IKyrolusAuditStore
{
    private readonly IReadOnlyList<IKyrolusAuditStore> _stores = stores?.Where(s => s is not null).ToList()
        ?? throw new ArgumentNullException(nameof(stores));

    /// <inheritdoc />
    public async Task SaveAuditEntriesAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = entries as IReadOnlyCollection<KyrolusAuditEntry> ?? entries.ToList();
        if (list.Count == 0 || _stores.Count == 0)
        {
            return;
        }

        foreach (var store in _stores)
        {
            await store.SaveAuditEntriesAsync(list, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(string entityName, string entityId, CancellationToken cancellationToken = default)
        => _stores.Count == 0
            ? Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>([])
            : _stores[0].GetEntityHistoryAsync(entityName, entityId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(string entityName, string entityId, string? tenantId, CancellationToken cancellationToken = default)
        => _stores.Count == 0
            ? Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>([])
            : _stores[0].GetEntityHistoryAsync(entityName, entityId, tenantId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(string userId, int limit = 50, CancellationToken cancellationToken = default)
        => _stores.Count == 0
            ? Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>([])
            : _stores[0].GetUserActivityAsync(userId, limit, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(string userId, string? tenantId, int limit = 50, CancellationToken cancellationToken = default)
        => _stores.Count == 0
            ? Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>([])
            : _stores[0].GetUserActivityAsync(userId, tenantId, limit, cancellationToken);

    /// <inheritdoc />
    public Task<KyrolusAuditQueryResult> QueryAsync(KyrolusAuditQuery query, CancellationToken cancellationToken = default)
        => _stores.Count == 0
            ? Task.FromResult(new KyrolusAuditQueryResult { Page = Math.Max(1, query.Page), PageSize = Math.Max(0, query.PageSize) })
            : _stores[0].QueryAsync(query, cancellationToken);

    /// <inheritdoc />
    public async Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
    {
        var maxRemoved = 0;
        foreach (var store in _stores)
        {
            var removed = await store.PurgeOlderThanAsync(cutoffUtc, cancellationToken).ConfigureAwait(false);
            if (removed > maxRemoved)
            {
                maxRemoved = removed;
            }
        }
        return maxRemoved;
    }
}
