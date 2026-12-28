using KyrolusSous.Audit.Abstractions;
using Marten;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Audit.Marten;

/// <summary>
/// Persistent Marten (PostgreSQL document database) implementation of <see cref="IKyrolusAuditStore"/>.
/// </summary>
public sealed class KyrolusMartenAuditStore : IKyrolusAuditStore
{
    private readonly IDocumentStore _documentStore;
    private readonly IKyrolusAuditContextProvider? _contextProvider;
    private readonly int _maxPageSize;

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusMartenAuditStore"/>.
    /// </summary>
    /// <param name="documentStore">The Marten document store used to persist and query audit documents.</param>
    /// <param name="options">Optional audit configuration options.</param>
    /// <param name="contextProvider">Optional context provider used to resolve the active tenant when none is explicitly supplied.</param>
    public KyrolusMartenAuditStore(
        IDocumentStore documentStore,
        IOptions<KyrolusAuditOptions>? options = null,
        IKyrolusAuditContextProvider? contextProvider = null)
    {
        _documentStore = documentStore ?? throw new ArgumentNullException(nameof(documentStore));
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

        var docs = entries
            .Where(e => e is not null)
            .Select(ToDocument)
            .ToArray();

        if (docs.Length == 0)
        {
            return;
        }

        await using var session = _documentStore.LightweightSession();
        session.StoreObjects(docs);
        await session.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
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
        await using var session = _documentStore.QuerySession();
        IQueryable<KyrolusMartenAuditDocument> query = session.Query<KyrolusMartenAuditDocument>()
            .Where(e => e.EntityName == entityName && e.EntityId == entityId);

        if (effectiveTenant is not null)
        {
            query = query.Where(e => e.TenantId == effectiveTenant);
        }

        var docs = await query
            .OrderByDescending(e => e.TimestampUtc)
            .Take(_maxPageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return docs.Select(ToEntry).ToList();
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
        await using var session = _documentStore.QuerySession();
        IQueryable<KyrolusMartenAuditDocument> query = session.Query<KyrolusMartenAuditDocument>()
            .Where(e => e.UserId == userId);

        if (effectiveTenant is not null)
        {
            query = query.Where(e => e.TenantId == effectiveTenant);
        }

        var docs = await query
            .OrderByDescending(e => e.TimestampUtc)
            .Take(boundedLimit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return docs.Select(ToEntry).ToList();
    }

    /// <inheritdoc />
    public async Task<KyrolusAuditQueryResult> QueryAsync(KyrolusAuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(1, query.Page);
        var pageSize = query.PageSize <= 0 ? 0 : Math.Min(query.PageSize, _maxPageSize);

        await using var session = _documentStore.QuerySession();
        IQueryable<KyrolusMartenAuditDocument> q = session.Query<KyrolusMartenAuditDocument>();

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
        await using var session = _documentStore.LightweightSession();
        var oldIds = await session.Query<KyrolusMartenAuditDocument>()
            .Where(e => e.TimestampUtc < cutoffUtc)
            .Select(e => e.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (oldIds.Count == 0)
        {
            return 0;
        }

        foreach (var id in oldIds)
        {
            session.Delete<KyrolusMartenAuditDocument>(id);
        }

        await session.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return oldIds.Count;
    }

    private static KyrolusMartenAuditDocument ToDocument(KyrolusAuditEntry entry) => new()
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
        Metadata = entry.Metadata is { Count: > 0 } ? new Dictionary<string, string?>(entry.Metadata) : null,
        PreviousHash = entry.PreviousHash,
        EntryHash = entry.EntryHash,
        TimestampUtc = entry.TimestampUtc,
        Changes = entry.Changes.ToList()
    };

    private static KyrolusAuditEntry ToEntry(KyrolusMartenAuditDocument doc) => new()
    {
        Id = doc.Id,
        EntityName = doc.EntityName,
        EntityId = doc.EntityId,
        Action = doc.Action,
        UserId = doc.UserId,
        UserName = doc.UserName,
        TenantId = doc.TenantId,
        IpAddress = doc.IpAddress,
        UserAgent = doc.UserAgent,
        CorrelationId = doc.CorrelationId,
        TraceId = doc.TraceId,
        Reason = doc.Reason,
        Metadata = doc.Metadata,
        PreviousHash = doc.PreviousHash,
        EntryHash = doc.EntryHash,
        TimestampUtc = doc.TimestampUtc,
        Changes = doc.Changes.AsReadOnly()
    };
}
