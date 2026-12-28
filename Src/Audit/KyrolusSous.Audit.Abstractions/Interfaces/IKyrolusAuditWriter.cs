namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Provides a storage-agnostic API for recording audit entries from any ORM, database, or application service.
/// </summary>
public interface IKyrolusAuditWriter
{
    /// <summary>
    /// Writes a pre-constructed audit entry to the underlying store.
    /// </summary>
    /// <param name="entry">The audit entry to persist.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task WriteAsync(KyrolusAuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes a batch of pre-constructed audit entries to the underlying store.
    /// </summary>
    /// <param name="entries">The audit entries to persist.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task WriteManyAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a custom audit action with optional property changes.
    /// </summary>
    /// <param name="entityName">The logical or type name of the entity.</param>
    /// <param name="entityId">The unique identifier of the entity.</param>
    /// <param name="action">The action performed.</param>
    /// <param name="changes">Optional list of property changes.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task LogActionAsync(string entityName, string entityId, KyrolusAuditAction action, IReadOnlyList<KyrolusPropertyChange>? changes = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a custom audit action with optional property changes, reason, and metadata.
    /// </summary>
    /// <param name="entityName">The logical or type name of the entity.</param>
    /// <param name="entityId">The unique identifier of the entity.</param>
    /// <param name="action">The action performed.</param>
    /// <param name="changes">Optional list of property changes.</param>
    /// <param name="reason">Optional reason describing why the action occurred.</param>
    /// <param name="metadata">Optional additional metadata key-value pairs.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task LogActionAsync(string entityName, string entityId, KyrolusAuditAction action, IReadOnlyList<KyrolusPropertyChange>? changes, string? reason, IReadOnlyDictionary<string, string?>? metadata = null, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("This IKyrolusAuditWriter implementation does not override the LogActionAsync overload accepting reason and metadata.");

    /// <summary>
    /// Records a <see cref="KyrolusAuditAction.Create"/> entry by capturing auditable properties from the entity.
    /// </summary>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <param name="entity">The newly created entity instance.</param>
    /// <param name="entityId">The unique identifier of the entity.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task LogCreateAsync<TEntity>(TEntity entity, string entityId, CancellationToken cancellationToken = default) where TEntity : class;

    /// <summary>
    /// Records a <see cref="KyrolusAuditAction.Update"/> entry containing only properties whose values changed.
    /// </summary>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <param name="original">The entity snapshot before the update.</param>
    /// <param name="updated">The entity snapshot after the update.</param>
    /// <param name="entityId">The unique identifier of the entity.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task LogUpdateAsync<TEntity>(TEntity original, TEntity updated, string entityId, CancellationToken cancellationToken = default) where TEntity : class;

    /// <summary>
    /// Records a <see cref="KyrolusAuditAction.Delete"/> entry capturing auditable properties from the deleted entity.
    /// </summary>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <param name="entity">The deleted entity instance.</param>
    /// <param name="entityId">The unique identifier of the entity.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task LogDeleteAsync<TEntity>(TEntity entity, string entityId, CancellationToken cancellationToken = default) where TEntity : class;
}
