using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using KyrolusSous.Audit.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Audit.Core;

/// <summary>
/// Default implementation of <see cref="IKyrolusAuditWriter"/> that works with any database, ORM, or application service.
/// </summary>
public sealed class KyrolusAuditWriter : IKyrolusAuditWriter
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> PropertyCache = new();
    private static readonly ConditionalWeakTable<IKyrolusAuditStore, HashChainState> HashChainStates = new();

    private readonly IKyrolusAuditStore _auditStore;
    private readonly IKyrolusAuditContextProvider? _contextProvider;
    private readonly ILogger<KyrolusAuditWriter>? _logger;
    private readonly KyrolusAuditOptions _options;

    private sealed class HashChainState
    {
        public readonly Lock Sync = new();
        public string? LastHash;
    }

    internal static async Task PersistWithOptionalHashChainAsync(
        IKyrolusAuditStore auditStore,
        List<KyrolusAuditEntry> list,
        KyrolusAuditOptions options,
        CancellationToken cancellationToken)
    {
        if (!options.EnableHashChain)
        {
            await auditStore.SaveAuditEntriesAsync(list, cancellationToken).ConfigureAwait(false);
            return;
        }

        var state = HashChainStates.GetValue(auditStore, static _ => new HashChainState());
        string? prev;
        string? newTail;
        lock (state.Sync)
        {
            prev = state.LastHash;
            newTail = prev;
            for (var i = 0; i < list.Count; i++)
            {
                var stamped = KyrolusAuditHashChain.StampEntry(list[i], newTail);
                list[i] = stamped;
                newTail = stamped.EntryHash;
            }
        }

        await auditStore.SaveAuditEntriesAsync(list, cancellationToken).ConfigureAwait(false);

        lock (state.Sync)
        {
            if (state.LastHash == prev)
            {
                state.LastHash = newTail;
            }
        }
    }

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusAuditWriter"/>.
    /// </summary>
    /// <param name="auditStore">The backing audit store used to persist entries.</param>
    /// <param name="contextProvider">Optional provider supplying actor and request context.</param>
    /// <param name="logger">Optional logger for reporting persistence failures.</param>
    /// <param name="options">Optional audit configuration options.</param>
    public KyrolusAuditWriter(
        IKyrolusAuditStore auditStore,
        IKyrolusAuditContextProvider? contextProvider = null,
        ILogger<KyrolusAuditWriter>? logger = null,
        IOptions<KyrolusAuditOptions>? options = null)
    {
        _auditStore = auditStore ?? throw new ArgumentNullException(nameof(auditStore));
        _contextProvider = contextProvider;
        _logger = logger;
        _options = options?.Value ?? new KyrolusAuditOptions();
    }

    /// <inheritdoc />
    public Task WriteAsync(KyrolusAuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return WriteManyAsync([entry], cancellationToken);
    }

    /// <inheritdoc />
    public async Task WriteManyAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = entries.Where(e => e is not null).ToList();
        if (list.Count == 0)
        {
            return;
        }

        try
        {
            await PersistWithOptionalHashChainAsync(_auditStore, list, _options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to persist {Count} audit entries.", list.Count);
            if (_options.FailClosedOnStoreError)
            {
                throw;
            }
        }
    }

    /// <inheritdoc />
    public Task LogActionAsync(
        string entityName,
        string entityId,
        KyrolusAuditAction action,
        IReadOnlyList<KyrolusPropertyChange>? changes = null,
        CancellationToken cancellationToken = default)
        => LogActionAsync(entityName, entityId, action, changes, reason: null, metadata: null, cancellationToken);

    /// <inheritdoc />
    public Task LogActionAsync(
        string entityName,
        string entityId,
        KyrolusAuditAction action,
        IReadOnlyList<KyrolusPropertyChange>? changes,
        string? reason,
        IReadOnlyDictionary<string, string?>? metadata = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityName);
        ArgumentNullException.ThrowIfNull(entityId);

        var maskedChanges = changes is { Count: > 0 }
            ? changes.Select(c =>
            {
                var sensitive = KyrolusAuditHelper.IsSensitiveProperty(c.PropertyName, _options);
                return sensitive
                    ? c with
                    {
                        OriginalValue = KyrolusAuditHelper.MaskIfSensitive(c.OriginalValue, true, _options),
                        NewValue = KyrolusAuditHelper.MaskIfSensitive(c.NewValue, true, _options)
                    }
                    : c;
            }).ToArray()
            : [];

        return WriteAsync(BuildEntry(entityName, entityId, action, maskedChanges, reason, metadata), cancellationToken);
    }

    /// <inheritdoc />
    public Task LogCreateAsync<TEntity>(TEntity entity, string entityId, CancellationToken cancellationToken = default)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(entityId);

        var entityType = entity.GetType();
        var props = GetReadableProperties(entityType);
        if (!KyrolusAuditHelper.ShouldAuditEntity(entityType, props, out var classAuditable))
        {
            return Task.CompletedTask;
        }

        var changes = new List<KyrolusPropertyChange>();
        foreach (var prop in props)
        {
            if (!KyrolusAuditHelper.ShouldAuditProperty(prop.Name, prop, classAuditable, _options))
            {
                continue;
            }

            var isSensitive = KyrolusAuditHelper.IsSensitiveProperty(prop.Name, _options);
            changes.Add(new KyrolusPropertyChange
            {
                PropertyName = prop.Name,
                OriginalValue = null,
                NewValue = KyrolusAuditHelper.MaskIfSensitive(prop.GetValue(entity), isSensitive, _options)
            });
        }

        return WriteAsync(BuildEntry(entityType.Name, entityId, KyrolusAuditAction.Create, changes), cancellationToken);
    }

    /// <inheritdoc />
    public Task LogUpdateAsync<TEntity>(TEntity original, TEntity updated, string entityId, CancellationToken cancellationToken = default)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(entityId);

        var entityType = updated.GetType();
        var props = GetReadableProperties(entityType);
        if (!KyrolusAuditHelper.ShouldAuditEntity(entityType, props, out var classAuditable))
        {
            return Task.CompletedTask;
        }

        var changes = new List<KyrolusPropertyChange>();
        foreach (var prop in props)
        {
            if (!KyrolusAuditHelper.ShouldAuditProperty(prop.Name, prop, classAuditable, _options))
            {
                continue;
            }

            var oldValue = prop.GetValue(original);
            var newValue = prop.GetValue(updated);
            if (Equals(oldValue, newValue))
            {
                continue;
            }

            var isSensitive = KyrolusAuditHelper.IsSensitiveProperty(prop.Name, _options);
            changes.Add(new KyrolusPropertyChange
            {
                PropertyName = prop.Name,
                OriginalValue = KyrolusAuditHelper.MaskIfSensitive(oldValue, isSensitive, _options),
                NewValue = KyrolusAuditHelper.MaskIfSensitive(newValue, isSensitive, _options)
            });
        }

        if (changes.Count == 0)
        {
            return Task.CompletedTask;
        }

        return WriteAsync(BuildEntry(entityType.Name, entityId, KyrolusAuditAction.Update, changes), cancellationToken);
    }

    /// <inheritdoc />
    public Task LogDeleteAsync<TEntity>(TEntity entity, string entityId, CancellationToken cancellationToken = default)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(entityId);

        var entityType = entity.GetType();
        var props = GetReadableProperties(entityType);
        if (!KyrolusAuditHelper.ShouldAuditEntity(entityType, props, out var classAuditable))
        {
            return Task.CompletedTask;
        }

        var changes = new List<KyrolusPropertyChange>();
        foreach (var prop in props)
        {
            if (!KyrolusAuditHelper.ShouldAuditProperty(prop.Name, prop, classAuditable, _options))
            {
                continue;
            }

            var isSensitive = KyrolusAuditHelper.IsSensitiveProperty(prop.Name, _options);
            changes.Add(new KyrolusPropertyChange
            {
                PropertyName = prop.Name,
                OriginalValue = KyrolusAuditHelper.MaskIfSensitive(prop.GetValue(entity), isSensitive, _options),
                NewValue = null
            });
        }

        return WriteAsync(BuildEntry(entityType.Name, entityId, KyrolusAuditAction.Delete, changes), cancellationToken);
    }

    private KyrolusAuditEntry BuildEntry(
        string entityName,
        string entityId,
        KyrolusAuditAction action,
        IReadOnlyList<KyrolusPropertyChange> changes,
        string? reason = null,
        IReadOnlyDictionary<string, string?>? metadata = null)
    {
        var traceId = Activity.Current?.TraceId.ToString();
        Dictionary<string, string?>? sanitizedMetadata = null;
        if (metadata is { Count: > 0 })
        {
            sanitizedMetadata = new Dictionary<string, string?>(metadata.Count, StringComparer.Ordinal);
            foreach (var kvp in metadata)
            {
                var key = KyrolusAuditHelper.SanitizeMetadata(kvp.Key, _options);
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                var val = KyrolusAuditHelper.IsSensitiveProperty(key, _options) && kvp.Value is not null
                    ? _options.MaskedValue
                    : KyrolusAuditHelper.SanitizeMetadata(kvp.Value, _options);
                sanitizedMetadata[key] = val;
            }
        }

        return new KyrolusAuditEntry
        {
            EntityName = KyrolusAuditHelper.SanitizeMetadata(entityName, _options) ?? entityName,
            EntityId = KyrolusAuditHelper.SanitizeMetadata(entityId, _options) ?? string.Empty,
            Action = action,
            UserId = KyrolusAuditHelper.SanitizeMetadata(_contextProvider?.GetCurrentUserId(), _options),
            UserName = KyrolusAuditHelper.SanitizeMetadata(_contextProvider?.GetCurrentUserName(), _options),
            TenantId = KyrolusAuditHelper.SanitizeMetadata(_contextProvider?.GetCurrentTenantId(), _options),
            IpAddress = KyrolusAuditHelper.SanitizeMetadata(_contextProvider?.GetCurrentIpAddress(), _options),
            UserAgent = KyrolusAuditHelper.SanitizeMetadata(_contextProvider?.GetCurrentUserAgent(), _options),
            CorrelationId = KyrolusAuditHelper.SanitizeMetadata(_contextProvider?.GetCurrentCorrelationId(), _options),
            TraceId = string.IsNullOrWhiteSpace(traceId) ? null : KyrolusAuditHelper.SanitizeMetadata(traceId, _options),
            Reason = KyrolusAuditHelper.SanitizeMetadata(reason, _options),
            Metadata = sanitizedMetadata,
            TimestampUtc = DateTimeOffset.UtcNow,
            Changes = changes
        };
    }

    private static PropertyInfo[] GetReadableProperties(Type type)
    {
        return PropertyCache.GetOrAdd(type, static t =>
            t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
             .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
             .ToArray());
    }
}
