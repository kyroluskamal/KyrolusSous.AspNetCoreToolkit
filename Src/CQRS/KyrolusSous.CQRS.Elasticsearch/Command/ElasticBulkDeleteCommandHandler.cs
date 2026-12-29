namespace KyrolusSous.CQRS.Elasticsearch.Command;

/// <summary>
/// Generic CQRS command handler executing <see cref="ElasticBulkDeleteCommand{TDocument, TId}"/> using <see cref="IKyrolusElasticRepository{TDocument, TId}"/>.
/// </summary>
public sealed class ElasticBulkDeleteCommandHandler<TDocument, TId>(
    IKyrolusElasticRepository<TDocument, TId> repository,
    ILogger<ElasticBulkDeleteCommandHandler<TDocument, TId>>? logger = null)
    : IKyrolusCommandHandler<ElasticBulkDeleteCommand<TDocument, TId>, KyrolusBulkResult>
    where TDocument : class
{
    public async Task<KyrolusBulkResult> Handle(ElasticBulkDeleteCommand<TDocument, TId> command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Ids);

        var ids = new List<TId>();
        foreach (var id in command.Ids)
        {
            if (ids.Count >= KyrolusElasticBulkLimits.MaxBatchSize)
            {
                throw new InvalidOperationException(
                    $"[Kyrolus CQRS Elasticsearch] Bulk delete batch exceeds the maximum of " +
                    $"{KyrolusElasticBulkLimits.MaxBatchSize}. Split the batch into smaller chunks.");
            }
            ids.Add(id);
        }

        logger?.LogDebug(
            "[Kyrolus CQRS Elasticsearch] Executing bulk delete for '{DocumentType}'",
            typeof(TDocument).Name);

        return await repository.BulkDeleteAsync(ids, cancellationToken).ConfigureAwait(false);
    }
}
