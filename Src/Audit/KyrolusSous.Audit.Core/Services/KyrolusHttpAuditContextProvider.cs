using System.Security.Claims;
using KyrolusSous.Audit.Abstractions;
using Microsoft.AspNetCore.Http;

namespace KyrolusSous.Audit.Core;

/// <summary>
/// Resolves audit actor and request metadata from the current <see cref="HttpContext"/>.
/// </summary>
/// <param name="httpContextAccessor">Accessor providing the active HTTP context.</param>
public sealed class KyrolusHttpAuditContextProvider(IHttpContextAccessor httpContextAccessor) : IKyrolusAuditContextProvider
{
    private readonly IHttpContextAccessor _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));

    /// <inheritdoc />
    public string? GetCurrentUserId()
    {
        var user = _httpContextAccessor.HttpContext?.User;
        return user?.FindFirst(ClaimTypes.NameIdentifier)?.Value
               ?? user?.FindFirst("sub")?.Value;
    }

    /// <inheritdoc />
    public string? GetCurrentUserName()
    {
        var user = _httpContextAccessor.HttpContext?.User;
        return user?.Identity?.Name
               ?? user?.FindFirst(ClaimTypes.Name)?.Value
               ?? user?.FindFirst("name")?.Value;
    }

    /// <inheritdoc />
    public string? GetCurrentTenantId()
    {
        var user = _httpContextAccessor.HttpContext?.User;
        return user?.FindFirst("tenant_id")?.Value
               ?? user?.FindFirst("tenant")?.Value;
    }

    /// <inheritdoc />
    public string? GetCurrentIpAddress()
        => _httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    /// <inheritdoc />
    public string? GetCurrentUserAgent()
    {
        var ua = _httpContextAccessor.HttpContext?.Request.Headers.UserAgent.ToString();
        return string.IsNullOrWhiteSpace(ua) ? null : ua;
    }

    /// <inheritdoc />
    public string? GetCurrentCorrelationId()
    {
        var ctx = _httpContextAccessor.HttpContext;
        if (ctx is null)
        {
            return null;
        }

        if (ctx.Request.Headers.TryGetValue("X-Correlation-ID", out var header) &&
            !string.IsNullOrWhiteSpace(header))
        {
            return header.ToString();
        }

        return string.IsNullOrWhiteSpace(ctx.TraceIdentifier) ? null : ctx.TraceIdentifier;
    }
}
