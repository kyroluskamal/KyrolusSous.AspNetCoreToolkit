using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace KyrolusSous.EndpointKit.Core.Filters;

/// <summary>
/// Minimal API Endpoint Filter that resolves and validates the tenant ID from authenticated
/// JWT claims (<c>tenant_id</c> / <c>tenant</c>) and rejects mismatched client-supplied headers or query values.
/// </summary>
public sealed class KyrolusTenantEndpointFilter(
    string headerName = "X-Tenant-ID",
    string claimType = "tenant_id",
    string queryParamName = "tenantId",
    bool requireTenant = true,
    bool allowUnauthenticatedHeaderOrQuery = false) : IEndpointFilter
{
    public const string TenantItemKey = "KyrolusTenantId";

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var allowAnonymous = httpContext.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null;
        var isAuthenticated = httpContext.User.Identity?.IsAuthenticated == true;

        if (!isAuthenticated && !allowAnonymous && requireTenant)
        {
            return Results.Problem(
                title: "Unauthorized",
                detail: "Authentication is required to resolve tenant context.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        string? claimTenant = null;
        if (isAuthenticated)
        {
            claimTenant = (httpContext.User.FindFirst(claimType)?.Value
                          ?? httpContext.User.FindFirst("tenant")?.Value
                          ?? httpContext.User.FindFirst(ClaimTypes.GroupSid)?.Value)?.Trim();
        }

        string? headerTenant = null;
        if (httpContext.Request.Headers.TryGetValue(headerName, out var headerValues) && headerValues.Count > 0)
        {
            if (headerValues.Count > 1)
            {
                return Results.Problem(
                    title: "Invalid Tenant Header",
                    detail: $"Duplicate '{headerName}' headers are not allowed.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var candidate = headerValues[0]?.Trim();
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                if (!IsValidTenantId(candidate))
                {
                    return Results.Problem(
                        title: "Invalid Tenant Identifier",
                        detail: "The supplied tenant identifier is invalid.",
                        statusCode: StatusCodes.Status400BadRequest);
                }
                headerTenant = candidate;
            }
        }

        string? queryTenant = null;
        if (httpContext.Request.Query.TryGetValue(queryParamName, out var queryValues) && queryValues.Count > 0)
        {
            if (queryValues.Count > 1)
            {
                return Results.Problem(
                    title: "Invalid Tenant Query",
                    detail: $"Duplicate '{queryParamName}' query parameters are not allowed.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var candidate = queryValues[0]?.Trim();
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                if (!IsValidTenantId(candidate))
                {
                    return Results.Problem(
                        title: "Invalid Tenant Identifier",
                        detail: "The supplied tenant identifier is invalid.",
                        statusCode: StatusCodes.Status400BadRequest);
                }
                queryTenant = candidate;
            }
        }

        if (isAuthenticated && !string.IsNullOrWhiteSpace(claimTenant))
        {
            if ((headerTenant is not null && !string.Equals(headerTenant, claimTenant, StringComparison.Ordinal)) ||
                (queryTenant is not null && !string.Equals(queryTenant, claimTenant, StringComparison.Ordinal)))
            {
                return Results.Problem(
                    title: "Forbidden",
                    detail: "Requested tenant does not match authenticated tenant claim.",
                    statusCode: StatusCodes.Status403Forbidden);
            }
        }

        var tenantId = !string.IsNullOrWhiteSpace(claimTenant)
            ? claimTenant
            : (allowUnauthenticatedHeaderOrQuery && !isAuthenticated ? (headerTenant ?? queryTenant) : null);

        if (tenantId is not null && !IsValidTenantId(tenantId))
        {
            return Results.Problem(
                title: "Invalid Tenant Identifier",
                detail: "The resolved tenant identifier is invalid.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        if (requireTenant && string.IsNullOrWhiteSpace(tenantId))
        {
            return Results.Problem(
                title: "Tenant Required",
                detail: "A valid authenticated tenant identifier is required.",
                statusCode: isAuthenticated ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized);
        }

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            httpContext.Items[TenantItemKey] = tenantId;
        }

        return await next(context);
    }

    private static bool IsValidTenantId(string value)
    {
        if (value.Length is 0 or > 64)
        {
            return false;
        }

        if (value is "." or ".." || value.StartsWith('.') || value.EndsWith('.') || value.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_' && c != '.')
            {
                return false;
            }
        }

        return true;
    }
}
