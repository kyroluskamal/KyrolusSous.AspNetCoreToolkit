using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace KyrolusSous.Auth.MultiTenancy;

/// <summary>
/// ASP.NET Core endpoint filter that enforces tenant presence and tenancy boundary authorization.
/// </summary>
public sealed class KyrolusTenantEndpointFilter : IEndpointFilter
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var tenantContext = httpContext.RequestServices.GetRequiredService<IKyrolusTenantContext>();
        var options = httpContext.RequestServices.GetService<KyrolusMultiTenancyOptions>() ?? new KyrolusMultiTenancyOptions();

        if (!tenantContext.HasTenant || !KyrolusTenantIdValidator.IsValid(tenantContext.TenantId))
        {
            return Results.BadRequest("Tenant identifier is missing or invalid.");
        }

        var user = httpContext.User;
        if (user.Identity is not { IsAuthenticated: true })
        {
            var endpointAllowsAnonymous = httpContext.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            if (!options.AllowAnonymous && !endpointAllowsAnonymous)
            {
                return Results.Unauthorized();
            }

            return await next(context);
        }

        var configuredClaimType = string.IsNullOrWhiteSpace(options.ClaimType) ? "tenant_id" : options.ClaimType.Trim();
        var userTenantId = user.FindFirst(configuredClaimType)?.Value;
        if (string.IsNullOrWhiteSpace(userTenantId) &&
            string.Equals(configuredClaimType, "tenant_id", StringComparison.OrdinalIgnoreCase))
        {
            userTenantId = user.FindFirst("tenant")?.Value;
        }

        // Allow SuperAdmin bypass only when explicitly opted in and the principal is not bound to a conflicting tenant
        if (options.AllowSuperAdminBypass &&
            !string.IsNullOrWhiteSpace(options.SuperAdminRole) &&
            user.IsInRole(options.SuperAdminRole) &&
            (string.IsNullOrWhiteSpace(userTenantId) ||
             string.Equals(userTenantId, tenantContext.TenantId, StringComparison.OrdinalIgnoreCase)))
        {
            return await next(context);
        }

        if (string.IsNullOrWhiteSpace(userTenantId) ||
            !string.Equals(userTenantId, tenantContext.TenantId, StringComparison.OrdinalIgnoreCase))
        {
            return Results.Forbid();
        }

        return await next(context);
    }
}
