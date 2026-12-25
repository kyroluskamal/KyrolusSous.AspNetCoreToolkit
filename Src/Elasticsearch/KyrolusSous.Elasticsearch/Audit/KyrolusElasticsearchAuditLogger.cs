namespace KyrolusSous.Elasticsearch;

/// <summary>
/// Structured audit event payload for Elasticsearch.
/// </summary>
public record KyrolusElasticAuditEvent
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public string Action { get; init; } = string.Empty;
    public string? UserId { get; init; }
    public string? UserName { get; init; }
    public string? TenantId { get; init; }
    public string? Resource { get; init; }
    public string? IpAddress { get; init; }
    public string? CorrelationId { get; init; }
    public string? Details { get; init; }
    public Dictionary<string, object> Metadata { get; init; } = [];
}

/// <summary>
/// Enterprise audit logger interface for indexing audit events into Elasticsearch with date-partitioned indices.
/// </summary>
public interface IKyrolusElasticsearchAuditLogger
{
    Task LogAsync(KyrolusElasticAuditEvent auditEvent, CancellationToken cancellationToken = default);
    Task LogManyAsync(IEnumerable<KyrolusElasticAuditEvent> auditEvents, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default implementation of <see cref="IKyrolusElasticsearchAuditLogger"/>.
/// </summary>
public class KyrolusElasticsearchAuditLogger : IKyrolusElasticsearchAuditLogger
{
    private readonly ElasticsearchClient _client;
    private readonly KyrolusElasticsearchOptions _options;
    private readonly IKyrolusTenantProvider? _tenantProvider;
    private readonly ILogger<KyrolusElasticsearchAuditLogger>? _logger;

    public KyrolusElasticsearchAuditLogger(
        ElasticsearchClient client,
        IOptions<KyrolusElasticsearchOptions> options,
        IKyrolusTenantProvider? tenantProvider = null,
        ILogger<KyrolusElasticsearchAuditLogger>? logger = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _options = options?.Value ?? new KyrolusElasticsearchOptions();
        _tenantProvider = tenantProvider;
        _logger = logger;
    }

    public async Task LogAsync(KyrolusElasticAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);

        var indexName = GetIndexName(auditEvent.Timestamp, auditEvent.TenantId);
        var sanitizedEvent = SanitizeAuditEvent(auditEvent);
        var response = await _client.IndexAsync(sanitizedEvent, d => d.Index(indexName).Id(sanitizedEvent.Id), cancellationToken);

        if (!response.IsValidResponse)
        {
            var safeId = KyrolusElasticsearchSecurityHelper.StripControlCharacters(sanitizedEvent.Id);
            var safeError = KyrolusElasticsearchSecurityHelper.FormatSafeError(response);
            _logger?.LogError("Failed to index audit event '{Id}' to '{Index}': {Error}", safeId, indexName, safeError);
            throw new InvalidOperationException($"Failed to persist audit event to Elasticsearch index '{indexName}': {safeError}");
        }
    }

    public async Task LogManyAsync(IEnumerable<KyrolusElasticAuditEvent> auditEvents, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvents);

        var eventList = auditEvents.ToList();
        if (eventList.Count == 0) return;

        var grouped = eventList.GroupBy(e => GetIndexName(e.Timestamp, e.TenantId));

        foreach (var group in grouped)
        {
            var indexName = group.Key;
            var groupList = group.Select(SanitizeAuditEvent).ToList();
            var response = await _client.BulkAsync(b =>
            {
                b.Index(indexName);
                for (var i = 0; i < groupList.Count; i++)
                {
                    var ev = groupList[i];
                    b.Index(ev, d => d.Id(ev.Id));
                }
            }, cancellationToken);

            if (!response.IsValidResponse || response.Errors)
            {
                var safeError = KyrolusElasticsearchSecurityHelper.FormatSafeError(response);
                _logger?.LogError("Bulk audit logging failed for index '{Index}': {Error}", indexName, safeError);
                throw new InvalidOperationException($"Failed to persist audit event batch to Elasticsearch index '{indexName}': {safeError}");
            }
        }
    }

    private static KyrolusElasticAuditEvent SanitizeAuditEvent(KyrolusElasticAuditEvent auditEvent)
    {
        return auditEvent with
        {
            Details = auditEvent.Details is null ? null : KyrolusElasticsearchSecurityHelper.StripControlCharacters(auditEvent.Details),
            Metadata = KyrolusElasticsearchSecurityHelper.RedactMetadata(auditEvent.Metadata)
        };
    }

    private string GetIndexName(DateTimeOffset timestamp, string? eventTenantId)
    {
        var baseName = $"audit-logs-{timestamp:yyyy-MM}";
        return KyrolusElasticsearchSecurityHelper.ResolveScopedIndexName(
            baseName,
            _options,
            _tenantProvider,
            allowExplicitTenantFallback: true,
            explicitTenantId: eventTenantId,
            paramName: nameof(eventTenantId));
    }
}
