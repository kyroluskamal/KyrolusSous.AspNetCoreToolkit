namespace KyrolusSous.Audit.Abstractions;

public enum KyrolusAuditAction
{
    Create,
    Update,
    Delete
}

public sealed record KyrolusPropertyChange
{
    public required string PropertyName { get; init; }
    public object? OriginalValue { get; init; }
    public object? NewValue { get; init; }
}

public sealed record KyrolusAuditEntry
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string EntityName { get; init; }
    public required string EntityId { get; init; }
    public required KyrolusAuditAction Action { get; init; }
    public string? UserId { get; init; }
    public string? UserName { get; init; }
    public string? TenantId { get; init; }
    public string? IpAddress { get; init; }
    public string? UserAgent { get; init; }
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<KyrolusPropertyChange> Changes { get; init; } = [];
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class KyrolusAuditableAttribute : Attribute
{
    public bool Enabled { get; init; } = true;
}

[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class KyrolusAuditIgnoreAttribute : Attribute;

public interface IKyrolusAuditContextProvider
{
    string? GetCurrentUserId();
    string? GetCurrentUserName();
    string? GetCurrentTenantId();
    string? GetCurrentIpAddress();
    string? GetCurrentUserAgent();
}

public sealed class KyrolusAuditOptions
{
    public const int DefaultMaxInMemoryEntries = 10_000;
    public const int DefaultMaxPageSize = 1_000;
    public const int DefaultMaxMetadataLength = 512;
    public const string DefaultMaskedValue = "***MASKED***";

    public bool FailClosedOnStoreError { get; set; } = true;
    public int MaxInMemoryEntries { get; set; } = DefaultMaxInMemoryEntries;
    public TimeSpan? InMemoryRetention { get; set; }
    public int MaxPageSize { get; set; } = DefaultMaxPageSize;
    public int MaxMetadataLength { get; set; } = DefaultMaxMetadataLength;
    public bool EnableSensitivePropertyMasking { get; set; } = true;
    public bool StripMetadataControlCharacters { get; set; } = true;
    public string MaskedValue { get; set; } = DefaultMaskedValue;
    public HashSet<string> SensitivePropertyNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> IgnoredPropertyNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public interface IKyrolusAuditStore
{
    Task SaveAuditEntriesAsync(IEnumerable<KyrolusAuditEntry> entries, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(string entityName, string entityId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(string userId, int limit = 50, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<KyrolusAuditEntry>> GetEntityHistoryAsync(string entityName, string entityId, string? tenantId, CancellationToken cancellationToken = default)
        => GetEntityHistoryAsync(entityName, entityId, cancellationToken);

    Task<IReadOnlyList<KyrolusAuditEntry>> GetUserActivityAsync(string userId, string? tenantId, int limit = 50, CancellationToken cancellationToken = default)
        => GetUserActivityAsync(userId, limit, cancellationToken);
}
