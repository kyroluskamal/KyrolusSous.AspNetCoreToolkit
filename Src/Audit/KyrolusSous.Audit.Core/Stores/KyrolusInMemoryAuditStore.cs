using KyrolusSous.Audit.Abstractions;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Audit.Core;

/// <summary>
/// Thread-safe, bounded in-memory implementation of <see cref="IKyrolusAuditStore"/> intended for development and testing.
/// </summary>
public sealed class KyrolusInMemoryAuditStore : IKyrolusAuditStore
{
    private readonly Lock _sync = new();
    private readonly Queue<KyrolusAuditEntry> _entries = new();
    private readonly IKyrolusAuditContextProvider? _contextProvider;
    private readonly Func<string?>? _tenantResolver;
    private readonly int _maxEntries;
    private readonly TimeSpan? _retention;
    private readonly int _maxPageSize;

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusInMemoryAuditStore"/> using options from dependency injection.
    /// </summary>
    /// <param name="contextProvider">Optional context provider used to resolve the active tenant during queries.</param>
    /// <param name="options">Optional audit configuration options.</param>
    public KyrolusInMemoryAuditStore(
        IKyrolusAuditContextProvider? contextProvider = null,
        IOptions<KyrolusAuditOptions>? options = null)
        : this(contextProvider, options?.Value, tenantResolver: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusInMemoryAuditStore"/> with explicit options.
    /// </summary>
    /// <param name="contextProvider">Optional context provider used to resolve the active tenant during queries.</param>
    /// <param name="options">Optional audit configuration options.</param>
    public KyrolusInMemoryAuditStore(
        IKyrolusAuditContextProvider? contextProvider,
        KyrolusAuditOptions? options)
        : this(contextProvider, options, tenantResolver: null)
    {
    }

    internal KyrolusInMemoryAuditStore(
        IKyrolusAuditContextProvider? contextProvider,
        KyrolusAuditOptions? options,
        Func<string?>? tenantResolver)
    {
        _contextProvider = contextProvider;
        _tenantResolver = tenantResolver;
        var resolved = options ?? new KyrolusAuditOptions();
        _maxEntries = resolved.MaxInMemoryEntries > 0
            ? resolved.MaxInMemoryEntries
            : KyrolusAuditOptions.DefaultMaxInMemoryEntries;
        _retention = resolved.InMemoryRetention is { } ttl && ttl > TimeSpan.Zero ? ttl : null;
        _maxPageSize = resolved.MaxPageSize > 0
            ? resolved.MaxPageSize
            : KyrolusAuditOptions.DefaultMaxPageSize;
    }

    private string? ResolveEffectiveTenant(string? tenantId)
        => tenantId ?? _contextProvider?.GetCurrentTenantId() ?? _tenantResolver?.Invoke();

    /// <inheritdoc />
    public Task SaveAuditEntriesAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var now = DateTimeOffset.UtcNow;

        lock (_sync)
        {
            PruneExpiredLocked(now);
            foreach (var entry in entries)
            {
                if (entry is null)
                {
                    continue;
                }

                _entries.Enqueue(entry);
                while (_entries.Count > _maxEntries)
                {
                    _entries.Dequeue();
                }
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(
        string entityName,
        string entityId,
        CancellationToken cancellationToken = default)
        => GetEntityHistoryAsync(entityName, entityId, tenantId: null, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(
        string entityName,
        string entityId,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        var effectiveTenant = ResolveEffectiveTenant(tenantId);
        var now = DateTimeOffset.UtcNow;

        List<KyrolusAuditEntry> result;
        lock (_sync)
        {
            PruneExpiredLocked(now);
            result = _entries
                .Where(e =>
                    string.Equals(e.EntityName, entityName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.EntityId, entityId, StringComparison.OrdinalIgnoreCase) &&
                    MatchesTenant(e.TenantId, effectiveTenant))
                .OrderByDescending(e => e.TimestampUtc)
                .Take(_maxPageSize)
                .ToList();
        }

        return Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>(result);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(
        string userId,
        int limit = 50,
        CancellationToken cancellationToken = default)
        => GetUserActivityAsync(userId, tenantId: null, limit, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(
        string userId,
        string? tenantId,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>([]);
        }

        var boundedLimit = Math.Min(limit, _maxPageSize);
        var effectiveTenant = ResolveEffectiveTenant(tenantId);
        var now = DateTimeOffset.UtcNow;

        List<KyrolusAuditEntry> result;
        lock (_sync)
        {
            PruneExpiredLocked(now);
            result = _entries
                .Where(e =>
                    string.Equals(e.UserId, userId, StringComparison.OrdinalIgnoreCase) &&
                    MatchesTenant(e.TenantId, effectiveTenant))
                .OrderByDescending(e => e.TimestampUtc)
                .Take(boundedLimit)
                .ToList();
        }

        return Task.FromResult<IReadOnlyList<KyrolusAuditEntry>>(result);
    }

    /// <inheritdoc />
    public Task<KyrolusAuditQueryResult> QueryAsync(KyrolusAuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var page = Math.Max(1, query.Page);
        var pageSize = query.PageSize <= 0 ? 0 : Math.Min(query.PageSize, _maxPageSize);
        var effectiveTenant = ResolveEffectiveTenant(query.TenantId);
        var now = DateTimeOffset.UtcNow;

        List<KyrolusAuditEntry> filtered;
        lock (_sync)
        {
            PruneExpiredLocked(now);
            IEnumerable<KyrolusAuditEntry> seq = _entries;

            if (!string.IsNullOrWhiteSpace(query.EntityName))
            {
                seq = seq.Where(e => string.Equals(e.EntityName, query.EntityName, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(query.EntityId))
            {
                seq = seq.Where(e => string.Equals(e.EntityId, query.EntityId, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(query.UserId))
            {
                seq = seq.Where(e => string.Equals(e.UserId, query.UserId, StringComparison.OrdinalIgnoreCase));
            }
            if (effectiveTenant is not null)
            {
                seq = seq.Where(e => MatchesTenant(e.TenantId, effectiveTenant));
            }
            if (query.Action.HasValue)
            {
                seq = seq.Where(e => e.Action == query.Action.Value);
            }
            if (query.FromUtc.HasValue)
            {
                seq = seq.Where(e => e.TimestampUtc >= query.FromUtc.Value);
            }
            if (query.ToUtc.HasValue)
            {
                seq = seq.Where(e => e.TimestampUtc <= query.ToUtc.Value);
            }
            if (!string.IsNullOrWhiteSpace(query.CorrelationId))
            {
                seq = seq.Where(e => string.Equals(e.CorrelationId, query.CorrelationId, StringComparison.Ordinal));
            }

            filtered = seq.OrderByDescending(e => e.TimestampUtc).ToList();
        }

        var offset = (long)(page - 1) * pageSize;
        var items = pageSize == 0 || offset >= filtered.Count || offset > int.MaxValue
            ? []
            : filtered.Skip((int)offset).Take(pageSize).ToList();

        return Task.FromResult(new KyrolusAuditQueryResult
        {
            Items = items,
            TotalCount = filtered.Count,
            Page = page,
            PageSize = pageSize
        });
    }

    /// <inheritdoc />
    public Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
    {
        var removed = 0;
        lock (_sync)
        {
            var remaining = new Queue<KyrolusAuditEntry>();
            while (_entries.Count > 0)
            {
                var item = _entries.Dequeue();
                if (item.TimestampUtc < cutoffUtc)
                {
                    removed++;
                }
                else
                {
                    remaining.Enqueue(item);
                }
            }

            while (remaining.Count > 0)
            {
                _entries.Enqueue(remaining.Dequeue());
            }
        }

        return Task.FromResult(removed);
    }

    private void PruneExpiredLocked(DateTimeOffset now)
    {
        if (_retention is not { } ttl)
        {
            return;
        }

        var cutoff = now - ttl;
        while (_entries.Count > 0 && _entries.Peek().TimestampUtc < cutoff)
        {
            _entries.Dequeue();
        }
    }

    private static bool MatchesTenant(string? entryTenantId, string? effectiveTenantId)
    {
        if (effectiveTenantId is null)
        {
            return true;
        }

        return string.Equals(entryTenantId, effectiveTenantId, StringComparison.Ordinal);
    }
}
