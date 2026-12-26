using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using KyrolusSous.Audit.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Audit.Core;

public sealed class KyrolusInMemoryAuditStore : IKyrolusAuditStore
{
    private readonly Lock _sync = new();
    private readonly Queue<KyrolusAuditEntry> _entries = new();
    private readonly IKyrolusAuditContextProvider? _contextProvider;
    private readonly int _maxEntries;
    private readonly TimeSpan? _retention;
    private readonly int _maxPageSize;

    public KyrolusInMemoryAuditStore(
        IKyrolusAuditContextProvider? contextProvider = null,
        IOptions<KyrolusAuditOptions>? options = null)
        : this(contextProvider, options?.Value)
    {
    }

    public KyrolusInMemoryAuditStore(
        IKyrolusAuditContextProvider? contextProvider,
        KyrolusAuditOptions? options)
    {
        _contextProvider = contextProvider;
        var resolved = options ?? new KyrolusAuditOptions();
        _maxEntries = resolved.MaxInMemoryEntries > 0
            ? resolved.MaxInMemoryEntries
            : KyrolusAuditOptions.DefaultMaxInMemoryEntries;
        _retention = resolved.InMemoryRetention is { } ttl && ttl > TimeSpan.Zero ? ttl : null;
        _maxPageSize = resolved.MaxPageSize > 0
            ? resolved.MaxPageSize
            : KyrolusAuditOptions.DefaultMaxPageSize;
    }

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

    public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(
        string entityName,
        string entityId,
        CancellationToken cancellationToken = default)
        => GetEntityHistoryAsync(entityName, entityId, tenantId: null, cancellationToken);

    public Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(
        string entityName,
        string entityId,
        string? tenantId,
        CancellationToken cancellationToken = default)
    {
        var effectiveTenant = tenantId ?? _contextProvider?.GetCurrentTenantId();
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

    public Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(
        string userId,
        int limit = 50,
        CancellationToken cancellationToken = default)
        => GetUserActivityAsync(userId, tenantId: null, limit, cancellationToken);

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
        var effectiveTenant = tenantId ?? _contextProvider?.GetCurrentTenantId();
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

public sealed class KyrolusAuditDbContextInterceptor : SaveChangesInterceptor
{
    private static readonly string[] DefaultSensitiveKeywords =
    [
        "password",
        "pwd",
        "secret",
        "token",
        "apikey",
        "api_key",
        "clientsecret",
        "client_secret",
        "privatekey",
        "private_key",
        "authorization",
        "bearer",
        "creditcard",
        "credit_card",
        "cardnumber",
        "card_number",
        "cvv",
        "cvc",
        "ssn",
        "connectionstring",
        "connection_string",
        "sharedaccesskey",
        "accountkey"
    ];

    private readonly IKyrolusAuditStore _auditStore;
    private readonly IKyrolusAuditContextProvider? _contextProvider;
    private readonly ILogger<KyrolusAuditDbContextInterceptor>? _logger;
    private readonly KyrolusAuditOptions _options;
    private readonly ConditionalWeakTable<DbContext, List<PendingAuditEntry>> _pendingEntries = new();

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

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        CapturePendingEntries(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        CapturePendingEntries(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        PersistPendingEntriesAsync(eventData.Context, CancellationToken.None).GetAwaiter().GetResult();
        return base.SavedChanges(eventData, result);
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        await PersistPendingEntriesAsync(eventData.Context, cancellationToken).ConfigureAwait(false);
        return await base.SavedChangesAsync(eventData, result, cancellationToken).ConfigureAwait(false);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        ClearPendingEntries(eventData.Context);
        base.SaveChangesFailed(eventData);
    }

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
            var finalKey = FormatPrimaryKey(item.Entry);
            auditEntries.Add(item.EntryTemplate with { EntityId = finalKey });
        }

        if (auditEntries.Count == 0)
        {
            return;
        }

        try
        {
            await _auditStore.SaveAuditEntriesAsync(auditEntries, cancellationToken).ConfigureAwait(false);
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

        var userId = SanitizeMetadata(_contextProvider?.GetCurrentUserId());
        var userName = SanitizeMetadata(_contextProvider?.GetCurrentUserName());
        var tenantId = SanitizeMetadata(_contextProvider?.GetCurrentTenantId());
        var ip = SanitizeMetadata(_contextProvider?.GetCurrentIpAddress());
        var userAgent = SanitizeMetadata(_contextProvider?.GetCurrentUserAgent());

        foreach (var entry in modifiedEntries)
        {
            var entityType = entry.Entity.GetType();
            var classAttr = entityType.GetCustomAttribute<KyrolusAuditableAttribute>(inherit: true);
            if (classAttr is { Enabled: false })
            {
                continue;
            }

            var classAuditable = classAttr is { Enabled: true };
            var hasPropertyOptIn = entry.Properties.Any(p =>
                p.Metadata.PropertyInfo?.GetCustomAttribute<KyrolusAuditableAttribute>(inherit: true) is { Enabled: true });

            if (!classAuditable && !hasPropertyOptIn)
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
            var initialKey = FormatPrimaryKey(entry);

            foreach (var prop in entry.Properties)
            {
                var propertyName = prop.Metadata.Name;
                if (_options.IgnoredPropertyNames.Contains(propertyName))
                {
                    continue;
                }

                var propertyInfo = prop.Metadata.PropertyInfo;
                if (propertyInfo?.GetCustomAttribute<KyrolusAuditIgnoreAttribute>(inherit: true) is not null)
                {
                    continue;
                }

                var propAttr = propertyInfo?.GetCustomAttribute<KyrolusAuditableAttribute>(inherit: true);
                if (propAttr is { Enabled: false })
                {
                    continue;
                }

                if (!classAuditable && propAttr is not { Enabled: true })
                {
                    continue;
                }

                var isSensitive = IsSensitiveProperty(propertyName);
                if (entry.State == EntityState.Added)
                {
                    changes.Add(new KyrolusPropertyChange
                    {
                        PropertyName = propertyName,
                        OriginalValue = null,
                        NewValue = MaskIfSensitive(prop.CurrentValue, isSensitive)
                    });
                }
                else if (entry.State == EntityState.Deleted)
                {
                    changes.Add(new KyrolusPropertyChange
                    {
                        PropertyName = propertyName,
                        OriginalValue = MaskIfSensitive(prop.OriginalValue, isSensitive),
                        NewValue = null
                    });
                }
                else if (entry.State == EntityState.Modified && prop.IsModified)
                {
                    changes.Add(new KyrolusPropertyChange
                    {
                        PropertyName = propertyName,
                        OriginalValue = MaskIfSensitive(prop.OriginalValue, isSensitive),
                        NewValue = MaskIfSensitive(prop.CurrentValue, isSensitive)
                    });
                }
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

    private bool IsSensitiveProperty(string propertyName)
    {
        if (!_options.EnableSensitivePropertyMasking)
        {
            return false;
        }

        if (_options.SensitivePropertyNames.Contains(propertyName))
        {
            return true;
        }

        foreach (var keyword in DefaultSensitiveKeywords)
        {
            if (propertyName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private object? MaskIfSensitive(object? value, bool isSensitive)
    {
        if (!isSensitive || value is null)
        {
            return value;
        }

        return _options.MaskedValue;
    }

    private string? SanitizeMetadata(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var maxLength = _options.MaxMetadataLength > 0
            ? _options.MaxMetadataLength
            : KyrolusAuditOptions.DefaultMaxMetadataLength;

        if (!_options.StripMetadataControlCharacters)
        {
            return value.Length <= maxLength ? value : value[..maxLength];
        }

        var sb = new StringBuilder(Math.Min(value.Length, maxLength));
        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            sb.Append(ch);
            if (sb.Length >= maxLength)
            {
                break;
            }
        }

        return sb.ToString();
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

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKyrolusAudit(
        this IServiceCollection services,
        Action<KyrolusAuditOptions>? configure = null)
    {
        var optionsBuilder = services.AddOptions<KyrolusAuditOptions>();
        if (configure is not null)
        {
            optionsBuilder.Configure(configure);
        }

        services.TryAddSingleton<IKyrolusAuditStore>(sp =>
            new KyrolusInMemoryAuditStore(
                sp.GetService<IKyrolusAuditContextProvider>(),
                sp.GetService<IOptions<KyrolusAuditOptions>>()));
        services.TryAddScoped<KyrolusAuditDbContextInterceptor>();
        return services;
    }
}