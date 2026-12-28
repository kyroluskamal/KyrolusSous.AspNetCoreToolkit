using Microsoft.Extensions.Logging;

namespace KyrolusSous.Audit.Logger;

/// <summary>
/// Configuration options for <see cref="KyrolusLoggerAuditStore"/>.
/// </summary>
public sealed class KyrolusLoggerAuditStoreOptions
{
    /// <summary>
    /// Gets or sets the log level used when writing audit entries.
    /// </summary>
    public LogLevel LogLevel { get; set; } = LogLevel.Information;

    /// <summary>
    /// Gets or sets a value indicating whether serialized property changes are included in each log message.
    /// </summary>
    public bool IncludeChangesPayload { get; set; } = true;
}
