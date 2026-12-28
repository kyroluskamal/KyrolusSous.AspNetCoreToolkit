namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Configures behavior, retention limits, masking, and integrity options for KyrolusSous auditing.
/// </summary>
public sealed class KyrolusAuditOptions
{
    /// <summary>
    /// The default maximum number of entries kept in memory by the in-memory audit store.
    /// </summary>
    public const int DefaultMaxInMemoryEntries = 10_000;

    /// <summary>
    /// The default maximum number of entries returned by a single query or activity request.
    /// </summary>
    public const int DefaultMaxPageSize = 1_000;

    /// <summary>
    /// The default maximum allowed length for sanitized audit metadata strings.
    /// </summary>
    public const int DefaultMaxMetadataLength = 512;

    /// <summary>
    /// The default bounded capacity for the background audit queue.
    /// </summary>
    public const int DefaultBackgroundQueueCapacity = 10_000;

    /// <summary>
    /// The default replacement value written for masked sensitive properties.
    /// </summary>
    public const string DefaultMaskedValue = "***MASKED***";

    /// <summary>
    /// Gets or sets a value indicating whether persistence errors propagate to the caller (fail-closed).
    /// </summary>
    public bool FailClosedOnStoreError { get; set; } = true;

    /// <summary>
    /// Gets or sets the maximum number of entries retained by the in-memory audit store.
    /// </summary>
    public int MaxInMemoryEntries { get; set; } = DefaultMaxInMemoryEntries;

    /// <summary>
    /// Gets or sets an optional time-to-live for entries in the in-memory audit store.
    /// </summary>
    public TimeSpan? InMemoryRetention { get; set; }

    /// <summary>
    /// Gets or sets the maximum page size enforced by audit stores during queries.
    /// </summary>
    public int MaxPageSize { get; set; } = DefaultMaxPageSize;

    /// <summary>
    /// Gets or sets the maximum length allowed for sanitized metadata fields.
    /// </summary>
    public int MaxMetadataLength { get; set; } = DefaultMaxMetadataLength;

    /// <summary>
    /// Gets or sets a value indicating whether sensitive property values are automatically masked.
    /// </summary>
    public bool EnableSensitivePropertyMasking { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether control characters are stripped from metadata fields.
    /// </summary>
    public bool StripMetadataControlCharacters { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether SHA-256 hash chaining is computed for entries written through the audit writer.
    /// </summary>
    public bool EnableHashChain { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether audit writes are intended to use a background queue.
    /// </summary>
    public bool EnableBackgroundQueue { get; set; }

    /// <summary>
    /// Gets or sets the bounded capacity of the background audit queue.
    /// </summary>
    public int BackgroundQueueCapacity { get; set; } = DefaultBackgroundQueueCapacity;

    /// <summary>
    /// Gets or sets the placeholder value used when masking sensitive properties.
    /// </summary>
    public string MaskedValue { get; set; } = DefaultMaskedValue;

    /// <summary>
    /// Gets or sets additional property names that should always be masked.
    /// </summary>
    public HashSet<string> SensitivePropertyNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets or sets property names that should always be excluded from audit capture.
    /// </summary>
    public HashSet<string> IgnoredPropertyNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
