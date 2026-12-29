namespace KyrolusSous.CQRS.Abstractions.Audit;

/// <summary>
/// Default audit sink that writes structured audit log entries via Microsoft.Extensions.Logging.
/// </summary>
public sealed class LoggerAuditSink(ILogger<LoggerAuditSink> logger) : IKyrolusAuditSink
{
    private const int MaxFieldLength = 256;
    private readonly ILogger _logger = logger;

    public Task EmitAsync(KyrolusAuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var action = SanitizeForLog(entry.Action);
        var commandName = SanitizeForLog(entry.CommandName);
        var userId = SanitizeForLog(entry.UserId) ?? "Anonymous";
        var tenantId = SanitizeForLog(entry.TenantId) ?? "None";

        if (entry.IsSuccess)
        {
            _logger.LogInformation(
                "[Kyrolus CQRS Audit] Action '{Action}' ({CommandName}) executed by User '{UserId}' (Tenant: '{TenantId}') in {DurationMs}ms - Success",
                action,
                commandName,
                userId,
                tenantId,
                entry.DurationMs);
        }
        else
        {
            var errorMessage = SanitizeForLog(entry.ErrorMessage);
            _logger.LogWarning(
                "[Kyrolus CQRS Audit] Action '{Action}' ({CommandName}) executed by User '{UserId}' (Tenant: '{TenantId}') in {DurationMs}ms - Failed: {ErrorMessage}",
                action,
                commandName,
                userId,
                tenantId,
                entry.DurationMs,
                errorMessage);
        }

        return Task.CompletedTask;
    }

    private static string? SanitizeForLog(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var sb = new System.Text.StringBuilder(Math.Min(value.Length, MaxFieldLength));
        for (var i = 0; i < value.Length && sb.Length < MaxFieldLength; i++)
        {
            var ch = value[i];
            sb.Append(char.IsControl(ch) ? ' ' : ch);
        }
        return sb.ToString();
    }
}
