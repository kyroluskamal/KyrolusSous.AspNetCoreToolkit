using KyrolusSous.EndpointKit.Marten.BaseKyrolusModule.Interfaces;
using KyrolusSous.EndpointKit.Marten.Config;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace KyrolusSous.EndpointKit.Marten.BaseKyrolusModule;

public sealed class KyrolusHttpEndpointContext(
    IHttpContextAccessor accessor,
    IOptions<KyrolusEndpointKitOptions> options) : IKyrolusEndpointContext
{
    private readonly IHttpContextAccessor accessor = accessor;
    private readonly KyrolusEndpointKitOptions options = options.Value;

    public string? TenantId => ResolveValue(options.TenantHeaderName, options.TenantClaimType);
    public string? ScopeKey => ResolveValue(options.ScopeHeaderName, options.ScopeClaimType);

    private string? ResolveValue(string? headerName, string? claimType)
    {
        var context = accessor.HttpContext;
        if (context is null) return null;

        // Always prefer authenticated user claims over client-supplied request headers.
        if (!string.IsNullOrWhiteSpace(claimType) && context.User.Identity?.IsAuthenticated == true)
        {
            var claimValue = context.User.FindFirstValue(claimType);
            if (!string.IsNullOrWhiteSpace(claimValue))
            {
                return claimValue;
            }
        }

        if (!string.IsNullOrWhiteSpace(headerName)
            && context.User.Identity?.IsAuthenticated != true
            && context.Request.Headers.TryGetValue(headerName, out var header)
            && header.Count == 1)
        {
            var value = header[0]?.Trim();
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }

        return null;
    }
}
