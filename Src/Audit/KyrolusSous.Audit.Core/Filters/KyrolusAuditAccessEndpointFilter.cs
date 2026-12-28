using KyrolusSous.Audit.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace KyrolusSous.Audit.Core;

/// <summary>
/// Minimal API <see cref="IEndpointFilter"/> that records an access audit entry when the endpoint is invoked.
/// </summary>
/// <param name="entityName">The logical name of the accessed resource or entity.</param>
/// <param name="action">The audit action to record.</param>
/// <param name="idRouteKey">Optional route parameter name used to resolve the entity identifier.</param>
/// <param name="reason">Optional reason stored with the audit entry.</param>
public sealed class KyrolusAuditAccessEndpointFilter(
    string entityName,
    KyrolusAuditAction action = KyrolusAuditAction.Read,
    string? idRouteKey = "id",
    string? reason = null) : IEndpointFilter
{
    private readonly string _entityName = !string.IsNullOrWhiteSpace(entityName)
        ? entityName
        : throw new ArgumentException("Entity name cannot be empty.", nameof(entityName));

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var result = await next(context).ConfigureAwait(false);
        var httpContext = context.HttpContext;
        var writer = httpContext.RequestServices.GetRequiredService<IKyrolusAuditWriter>();

        var statusCode = result switch
        {
            IStatusCodeHttpResult statusResult when statusResult.StatusCode.HasValue => statusResult.StatusCode.Value,
            Microsoft.AspNetCore.Http.HttpResults.UnauthorizedHttpResult => StatusCodes.Status401Unauthorized,
            Microsoft.AspNetCore.Http.HttpResults.ForbidHttpResult => StatusCodes.Status403Forbidden,
            _ => httpContext.Response.StatusCode
        };
        var effectiveAction = statusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden
            ? KyrolusAuditAction.AccessDenied
            : action;

        var entityId = KyrolusAuditAccessMiddleware.ResolveEntityId(httpContext, idRouteKey);
        var metadata = KyrolusAuditAccessMiddleware.BuildMetadata(httpContext, statusCode);

        await writer.LogActionAsync(
            _entityName,
            entityId,
            effectiveAction,
            changes: null,
            reason: reason,
            metadata: metadata,
            cancellationToken: CancellationToken.None).ConfigureAwait(false);

        return result;
    }
}
