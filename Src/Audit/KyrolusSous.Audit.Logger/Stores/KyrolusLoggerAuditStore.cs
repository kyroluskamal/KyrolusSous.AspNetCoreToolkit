using System.Text.Json;
using KyrolusSous.Audit.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Audit.Logger;

/// <summary>
/// Write-only <see cref="IKyrolusAuditStore"/> implementation that emits audit entries as structured <see cref="ILogger"/> events.
/// </summary>
public sealed class KyrolusLoggerAuditStore : IKyrolusAuditStore
{
    private readonly ILogger<KyrolusLoggerAuditStore> _logger;
    private readonly KyrolusLoggerAuditStoreOptions _options;

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusLoggerAuditStore"/>.
    /// </summary>
    /// <param name="logger">The logger receiving structured audit entries.</param>
    /// <param name="options">Optional logger audit store options.</param>
    public KyrolusLoggerAuditStore(
        ILogger<KyrolusLoggerAuditStore> logger,
        IOptions<KyrolusLoggerAuditStoreOptions>? options = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options?.Value ?? new KyrolusLoggerAuditStoreOptions();
    }

    /// <inheritdoc />
    public Task SaveAuditEntriesAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (!_logger.IsEnabled(_options.LogLevel))
        {
            return Task.CompletedTask;
        }

        foreach (var entry in entries)
        {
            if (entry is null)
            {
                continue;
            }

            var changesJson = _options.IncludeChangesPayload
                ? JsonSerializer.Serialize(entry.Changes)
                : "[]";
            var metadataJson = entry.Metadata is { Count: > 0 }
                ? JsonSerializer.Serialize(entry.Metadata)
                : "{}";

            _logger.Log(
                _options.LogLevel,
                "AuditEntry {AuditId} {Action} {EntityName}:{EntityId} User={UserId} ({UserName}) Tenant={TenantId} Ip={IpAddress} UserAgent={UserAgent} CorrelationId={CorrelationId} TraceId={TraceId} Reason={Reason} PreviousHash={PreviousHash} Hash={EntryHash} At={TimestampUtc:O} Metadata={Metadata} Changes={Changes}",
                StripControlChars(entry.Id),
                entry.Action,
                StripControlChars(entry.EntityName),
                StripControlChars(entry.EntityId),
                StripControlChars(entry.UserId),
                StripControlChars(entry.UserName),
                StripControlChars(entry.TenantId),
                StripControlChars(entry.IpAddress),
                StripControlChars(entry.UserAgent),
                StripControlChars(entry.CorrelationId),
                StripControlChars(entry.TraceId),
                StripControlChars(entry.Reason),
                StripControlChars(entry.PreviousHash),
                StripControlChars(entry.EntryHash),
                entry.TimestampUtc,
                metadataJson,
                changesJson);
        }

        return Task.CompletedTask;
    }

    private static string? StripControlChars(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var hasControl = false;
        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                hasControl = true;
                break;
            }
        }

        if (!hasControl)
        {
            return value;
        }

        return string.Concat(value.Where(static ch => !char.IsControl(ch)));
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(
        string entityName,
        string entityId,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>([]);

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(
        string userId,
        int limit = 50,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>([]);
}
