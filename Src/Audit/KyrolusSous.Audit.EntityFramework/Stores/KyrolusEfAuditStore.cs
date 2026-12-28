using System.Text.Json;
using KyrolusSous.Audit.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Audit.EntityFramework;

/// <summary>
/// Persistent Entity Framework Core implementation of <see cref="IKyrolusAuditStore"/>.
/// </summary>
/// <typeparam name="TContext">The <see cref="DbContext"/> type containing <see cref="KyrolusAuditRecord"/>.</typeparam>
public sealed class KyrolusEfAuditStore<TContext> : IKyrolusAuditStore
    where TContext : DbContext
{
    private readonly TContext _dbContext;
    private readonly IKyrolusAuditContextProvider? _contextProvider;
    private readonly int _maxPageSize;

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusEfAuditStore{TContext}"/>.
    /// </summary>
    /// <param name="dbContext">The Entity Framework Core context used to persist and query audit records.</param>
    /// <param name="options">Optional audit configuration options.</param>
    /// <param name="contextProvider">Optional context provider used to resolve the active tenant when none is explicitly supplied.</param>
    public KyrolusEfAuditStore(
        TContext dbContext,
        IOptions<KyrolusAuditOptions>? options = null,
        IKyrolusAuditContextProvider? contextProvider = null)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _contextProvider = contextProvider;
        var resolved = options?.Value;
        _maxPageSize = resolved is { MaxPageSize: > 0 }
            ? resolved.MaxPageSize
            : KyrolusAuditOptions.DefaultMaxPageSize;
    }

    /// <inheritdoc />
    public async Task SaveAuditEntriesAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var set = _dbContext.Set<KyrolusAuditRecord>();
        var added = 0;

        foreach (var entry in entries)
        {
            if (entry is null)
            {
                continue;
            }

            set.Add(ToRecord(entry));
            added++;
        }

        if (added > 0)
        {
            await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(
        string entityName,
        string entityId,
        CancellationToken cancellationToken = default)
        => GetEntityHistoryAsync(entityName, entityId, tenantId: null, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(
        string entityName,
        string entityId,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        var effectiveTenant = tenantId ?? _contextProvider?.GetCurrentTenantId();
        var query = _dbContext.Set<KyrolusAuditRecord>()
            .AsNoTracking()
            .Where(e => e.EntityName == entityName && e.EntityId == entityId);

        if (effectiveTenant is not null)
        {
            query = query.Where(e => e.TenantId == effectiveTenant);
        }

        var records = await query
            .OrderByDescending(e => e.TimestampUtc)
            .Take(_maxPageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return records.Select(ToEntry).ToList();
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(
        string userId,
        int limit = 50,
        CancellationToken cancellationToken = default)
        => GetUserActivityAsync(userId, tenantId: null, limit, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(
        string userId,
        string? tenantId,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return [];
        }

        var boundedLimit = Math.Min(limit, _maxPageSize);
        var effectiveTenant = tenantId ?? _contextProvider?.GetCurrentTenantId();
        var query = _dbContext.Set<KyrolusAuditRecord>()
            .AsNoTracking()
            .Where(e => e.UserId == userId);

        if (effectiveTenant is not null)
        {
            query = query.Where(e => e.TenantId == effectiveTenant);
        }

        var records = await query
            .OrderByDescending(e => e.TimestampUtc)
            .Take(boundedLimit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return records.Select(ToEntry).ToList();
    }

    /// <inheritdoc />
    public async Task<KyrolusAuditQueryResult> QueryAsync(KyrolusAuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(1, query.Page);
        var pageSize = query.PageSize <= 0 ? 0 : Math.Min(query.PageSize, _maxPageSize);

        var q = _dbContext.Set<KyrolusAuditRecord>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.EntityName))
        {
            q = q.Where(e => e.EntityName == query.EntityName);
        }
        if (!string.IsNullOrWhiteSpace(query.EntityId))
        {
            q = q.Where(e => e.EntityId == query.EntityId);
        }
        if (!string.IsNullOrWhiteSpace(query.UserId))
        {
            q = q.Where(e => e.UserId == query.UserId);
        }
        var effectiveTenant = query.TenantId ?? _contextProvider?.GetCurrentTenantId();
        if (effectiveTenant is not null)
        {
            q = q.Where(e => e.TenantId == effectiveTenant);
        }
        if (query.Action.HasValue)
        {
            q = q.Where(e => e.Action == query.Action.Value);
        }
        if (query.FromUtc.HasValue)
        {
            q = q.Where(e => e.TimestampUtc >= query.FromUtc.Value);
        }
        if (query.ToUtc.HasValue)
        {
            q = q.Where(e => e.TimestampUtc <= query.ToUtc.Value);
        }
        if (!string.IsNullOrWhiteSpace(query.CorrelationId))
        {
            q = q.Where(e => e.CorrelationId == query.CorrelationId);
        }

        var totalCount = await q.CountAsync(cancellationToken).ConfigureAwait(false);
        var offset = (long)(page - 1) * pageSize;
        var items = pageSize == 0 || offset >= totalCount || offset > int.MaxValue
            ? []
            : (await q
                .OrderByDescending(e => e.TimestampUtc)
                .Skip((int)offset)
                .Take(pageSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
                .Select(ToEntry)
                .ToList();

        return new KyrolusAuditQueryResult
        {
            Items = items,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize
        };
    }

    /// <inheritdoc />
    public async Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
    {
        var set = _dbContext.Set<KyrolusAuditRecord>();
        var oldRecords = await set
            .Where(e => e.TimestampUtc < cutoffUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (oldRecords.Count == 0)
        {
            return 0;
        }

        set.RemoveRange(oldRecords);
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return oldRecords.Count;
    }

    private static KyrolusAuditRecord ToRecord(KyrolusAuditEntry entry) => new()
    {
        Id = entry.Id,
        EntityName = entry.EntityName,
        EntityId = entry.EntityId,
        Action = entry.Action,
        UserId = entry.UserId,
        UserName = entry.UserName,
        TenantId = entry.TenantId,
        IpAddress = entry.IpAddress,
        UserAgent = entry.UserAgent,
        CorrelationId = entry.CorrelationId,
        TraceId = entry.TraceId,
        Reason = entry.Reason,
        MetadataJson = entry.Metadata is { Count: > 0 } ? JsonSerializer.Serialize(entry.Metadata) : null,
        PreviousHash = entry.PreviousHash,
        EntryHash = entry.EntryHash,
        TimestampUtc = entry.TimestampUtc,
        ChangesJson = JsonSerializer.Serialize(entry.Changes)
    };

    private static KyrolusAuditEntry ToEntry(KyrolusAuditRecord record)
    {
        IReadOnlyList<KyrolusPropertyChange> changes = string.IsNullOrWhiteSpace(record.ChangesJson)
            ? []
            : JsonSerializer.Deserialize<List<KyrolusPropertyChange>>(record.ChangesJson) ?? [];

        IReadOnlyDictionary<string, string?>? metadata = string.IsNullOrWhiteSpace(record.MetadataJson)
            ? null
            : JsonSerializer.Deserialize<Dictionary<string, string?>>(record.MetadataJson);

        return new KyrolusAuditEntry
        {
            Id = record.Id,
            EntityName = record.EntityName,
            EntityId = record.EntityId,
            Action = record.Action,
            UserId = record.UserId,
            UserName = record.UserName,
            TenantId = record.TenantId,
            IpAddress = record.IpAddress,
            UserAgent = record.UserAgent,
            CorrelationId = record.CorrelationId,
            TraceId = record.TraceId,
            Reason = record.Reason,
            Metadata = metadata,
            PreviousHash = record.PreviousHash,
            EntryHash = record.EntryHash,
            TimestampUtc = record.TimestampUtc,
            Changes = changes
        };
    }
}
