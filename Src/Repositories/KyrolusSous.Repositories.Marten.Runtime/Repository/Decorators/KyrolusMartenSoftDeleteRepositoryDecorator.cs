namespace KyrolusSous.Repositories.Marten.Runtime.Repository.Decorators;

/// <summary>
/// Soft-delete decorator ensuring soft-delete and restore operations also pass through
/// validation, authorization, resilience, and tracing guards.
/// </summary>
public class KyrolusMartenSoftDeleteRepositoryDecorator<TSession, TEntity, TKey>(
    IKyrolusMartenSoftDeleteRepositoryAsync<TSession, TEntity, TKey> inner,
    IKyrolusCacheProvider? cache = null,
    IKyrolusMartenResiliencePolicy? resilience = null,
    IKyrolusMartenTracing? tracing = null)
    : KyrolusMartenRepositoryDecorator<TSession, TEntity, TKey>(inner, cache, resilience, tracing),
      IKyrolusMartenSoftDeleteRepositoryAsync<TSession, TEntity, TKey>
    where TSession : IDocumentSession
    where TEntity : class
    where TKey : IEquatable<TKey>
{
    private readonly IKyrolusMartenSoftDeleteRepositoryAsync<TSession, TEntity, TKey> softDeleteInner =
        inner ?? throw new ArgumentNullException(nameof(inner));

    public Task<IEnumerable<TEntity>> GetAllIncludingDeletedAsync(MartenQueryOptions<TEntity>? options = null, CancellationToken cancellationToken = default)
        => ExecAsync("GetAllIncludingDeleted", () => softDeleteInner.GetAllIncludingDeletedAsync(options, cancellationToken), options, cancellationToken);

    public Task<MartenEntityResult<TEntity>?> GetByIdIncludingDeletedAsync(TKey id, MartenQueryOptions<TEntity>? options = null, CancellationToken cancellationToken = default)
        => ExecAsync("GetByIdIncludingDeleted", () => softDeleteInner.GetByIdIncludingDeletedAsync(id, options, cancellationToken), id, cancellationToken);

    public Task<IEnumerable<TEntity>> GetDeletedOnlyAsync(MartenQueryOptions<TEntity>? options = null, CancellationToken cancellationToken = default)
        => ExecAsync("GetDeletedOnly", () => softDeleteInner.GetDeletedOnlyAsync(options, cancellationToken), options, cancellationToken);

    public Task<bool> RestoreAsync(TKey id, string? tenantId = null, CancellationToken cancellationToken = default)
        => ExecAsync("Restore", () => softDeleteInner.RestoreAsync(id, tenantId, cancellationToken), id, cancellationToken);

    public Task<bool> RestoreRangeAsync(IEnumerable<TEntity> entities, string? tenantId = null, CancellationToken cancellationToken = default)
        => ExecAsync("RestoreRange", () => softDeleteInner.RestoreRangeAsync(entities, tenantId, cancellationToken), entities, cancellationToken);

    public Task<int> RestoreWhereAsync(Expression<Func<TEntity, bool>> filter, string? tenantId = null, CancellationToken cancellationToken = default)
        => ExecAsync("RestoreWhere", () => softDeleteInner.RestoreWhereAsync(filter, tenantId, cancellationToken), filter, cancellationToken);
}
