using System.Runtime.CompilerServices;
using System.Text.Json;
using KyrolusSous.Audit.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Audit.Core;

/// <summary>
/// Entity Framework Core <see cref="SaveChangesInterceptor"/> that automatically captures entity changes and persists them to an <see cref="IKyrolusAuditStore"/>.
/// </summary>
public sealed class KyrolusAuditDbContextInterceptor : SaveChangesInterceptor
{
    private readonly IKyrolusAuditStore _auditStore;
    private readonly IKyrolusAuditContextProvider? _contextProvider;
    private readonly ILogger<KyrolusAuditDbContextInterceptor>? _logger;
    private readonly KyrolusAuditOptions _options;
    private readonly ConditionalWeakTable<DbContext, List<PendingAuditEntry>> _pendingEntries = new();

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusAuditDbContextInterceptor"/>.
    /// </summary>
    /// <param name="auditStore">The backing audit store used to persist captured entries.</param>
    /// <param name="contextProvider">Optional provider supplying actor and request context.</param>
    /// <param name="logger">Optional logger for reporting persistence errors.</param>
    /// <param name="options">Optional audit configuration options.</param>
    public KyrolusAuditDbContextInterceptor(
        IKyrolusAuditStore auditStore,
        IKyrolusAuditContextProvider? contextProvider = null,
        ILogger<KyrolusAuditDbContextInterceptor>? logger = null,
        IOptions<KyrolusAuditOptions>? options = null)
    {
        _auditStore = auditStore ?? throw new ArgumentNullException(nameof(auditStore));
        _contextProvider = contextProvider;
        _logger = logger;
        _options = options?.Value ?? new KyrolusAuditOptions();
    }

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        CapturePendingEntries(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        CapturePendingEntries(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    /// <inheritdoc />
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        PersistPendingEntriesAsync(eventData.Context, CancellationToken.None).GetAwaiter().GetResult();
        return base.SavedChanges(eventData, result);
    }

    /// <inheritdoc />
    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        await PersistPendingEntriesAsync(eventData.Context, CancellationToken.None).ConfigureAwait(false);
        return await base.SavedChangesAsync(eventData, result, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        ClearPendingEntries(eventData.Context);
        base.SaveChangesFailed(eventData);
    }

    /// <inheritdoc />
    public override Task SaveChangesFailedAsync(
        DbContextErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ClearPendingEntries(eventData.Context);
        return base.SaveChangesFailedAsync(eventData, cancellationToken);
    }

    private void CapturePendingEntries(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        _pendingEntries.Remove(context);
        var pending = CreatePendingEntries(context);
        if (pending.Count > 0)
        {
            _pendingEntries.Add(context, pending);
        }
    }

    private void ClearPendingEntries(DbContext? context)
    {
        if (context is not null)
        {
            _pendingEntries.Remove(context);
        }
    }

    private async Task PersistPendingEntriesAsync(DbContext? context, CancellationToken cancellationToken)
    {
        if (context is null || !_pendingEntries.TryGetValue(context, out var pending))
        {
            return;
        }

        _pendingEntries.Remove(context);
        var auditEntries = new List<KyrolusAuditEntry>(pending.Count);
        foreach (var item in pending)
        {
            var finalKey = KyrolusAuditHelper.SanitizeMetadata(FormatPrimaryKey(item.Entry), _options) ?? string.Empty;
            auditEntries.Add(item.EntryTemplate with { EntityId = finalKey });
        }

        if (auditEntries.Count == 0)
        {
            return;
        }

        try
        {
            await KyrolusAuditWriter.PersistWithOptionalHashChainAsync(_auditStore, auditEntries, _options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to persist {Count} audit entries.", auditEntries.Count);
            if (_options.FailClosedOnStoreError)
            {
                throw;
            }
        }
    }

    private List<PendingAuditEntry> CreatePendingEntries(DbContext context)
    {
        var entries = new List<PendingAuditEntry>();
        var modifiedEntries = context.ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        var userId = KyrolusAuditHelper.SanitizeMetadata(_contextProvider?.GetCurrentUserId(), _options);
        var userName = KyrolusAuditHelper.SanitizeMetadata(_contextProvider?.GetCurrentUserName(), _options);
        var tenantId = KyrolusAuditHelper.SanitizeMetadata(_contextProvider?.GetCurrentTenantId(), _options);
        var ip = KyrolusAuditHelper.SanitizeMetadata(_contextProvider?.GetCurrentIpAddress(), _options);
        var userAgent = KyrolusAuditHelper.SanitizeMetadata(_contextProvider?.GetCurrentUserAgent(), _options);

        foreach (var entry in modifiedEntries)
        {
            var entityType = entry.Entity.GetType();
            if (!KyrolusAuditHelper.ShouldAuditEntity(
                    entityType,
                    entry.Properties.Select(p => p.Metadata.PropertyInfo),
                    out var classAuditable))
            {
                continue;
            }

            var action = entry.State switch
            {
                EntityState.Added => KyrolusAuditAction.Create,
                EntityState.Modified => KyrolusAuditAction.Update,
                EntityState.Deleted => KyrolusAuditAction.Delete,
                _ => KyrolusAuditAction.Update
            };

            var changes = new List<KyrolusPropertyChange>();
            var initialKey = KyrolusAuditHelper.SanitizeMetadata(FormatPrimaryKey(entry), _options) ?? string.Empty;

            foreach (var prop in entry.Properties)
            {
                var propertyName = prop.Metadata.Name;
                if (!KyrolusAuditHelper.ShouldAuditProperty(
                        propertyName,
                        prop.Metadata.PropertyInfo,
                        classAuditable,
                        _options))
                {
                    continue;
                }

                var isSensitive = KyrolusAuditHelper.IsSensitiveProperty(propertyName, _options);
                if (entry.State == EntityState.Added)
                {
                    changes.Add(new KyrolusPropertyChange
                    {
                        PropertyName = propertyName,
                        OriginalValue = null,
                        NewValue = KyrolusAuditHelper.MaskIfSensitive(prop.CurrentValue, isSensitive, _options)
                    });
                }
                else if (entry.State == EntityState.Deleted)
                {
                    changes.Add(new KyrolusPropertyChange
                    {
                        PropertyName = propertyName,
                        OriginalValue = KyrolusAuditHelper.MaskIfSensitive(prop.OriginalValue, isSensitive, _options),
                        NewValue = null
                    });
                }
                else if (entry.State == EntityState.Modified && prop.IsModified && !Equals(prop.OriginalValue, prop.CurrentValue))
                {
                    changes.Add(new KyrolusPropertyChange
                    {
                        PropertyName = propertyName,
                        OriginalValue = KyrolusAuditHelper.MaskIfSensitive(prop.OriginalValue, isSensitive, _options),
                        NewValue = KyrolusAuditHelper.MaskIfSensitive(prop.CurrentValue, isSensitive, _options)
                    });
                }
            }

            if (entry.State == EntityState.Modified && changes.Count == 0)
            {
                continue;
            }

            var template = new KyrolusAuditEntry
            {
                EntityName = entityType.Name,
                EntityId = initialKey,
                Action = action,
                UserId = userId,
                UserName = userName,
                TenantId = tenantId,
                IpAddress = ip,
                UserAgent = userAgent,
                TimestampUtc = DateTimeOffset.UtcNow,
                Changes = changes.AsReadOnly()
            };

            entries.Add(new PendingAuditEntry(entry, template));
        }

        return entries;
    }

    private static string FormatPrimaryKey(EntityEntry entry)
    {
        var keyValues = entry.Properties
            .Where(p => p.Metadata.IsPrimaryKey())
            .Select(p => p.CurrentValue)
            .ToArray();

        if (keyValues.Length == 0)
        {
            return string.Empty;
        }

        if (keyValues.Length == 1)
        {
            return keyValues[0]?.ToString() ?? string.Empty;
        }

        return JsonSerializer.Serialize(keyValues.Select(v => v?.ToString()).ToArray());
    }

    private sealed record PendingAuditEntry(EntityEntry Entry, KyrolusAuditEntry EntryTemplate);
}
