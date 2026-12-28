namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Supplies contextual actor and request metadata for audit entries.
/// </summary>
public interface IKyrolusAuditContextProvider
{
    /// <summary>
    /// Gets the identifier of the current user, or <see langword="null"/> if unauthenticated or unavailable.
    /// </summary>
    string? GetCurrentUserId();

    /// <summary>
    /// Gets the display name of the current user, or <see langword="null"/> if unavailable.
    /// </summary>
    string? GetCurrentUserName();

    /// <summary>
    /// Gets the current tenant identifier, or <see langword="null"/> if not multi-tenant or unavailable.
    /// </summary>
    string? GetCurrentTenantId();

    /// <summary>
    /// Gets the current client IP address, or <see langword="null"/> if unavailable.
    /// </summary>
    string? GetCurrentIpAddress();

    /// <summary>
    /// Gets the current client user agent header, or <see langword="null"/> if unavailable.
    /// </summary>
    string? GetCurrentUserAgent();

    /// <summary>
    /// Gets the current correlation identifier for request tracing, or <see langword="null"/> if unavailable.
    /// </summary>
    string? GetCurrentCorrelationId() => null;
}
