using KyrolusSous.Audit.Abstractions;
using Microsoft.AspNetCore.Http;

namespace KyrolusSous.Audit.Core;

/// <summary>
/// ASP.NET Core middleware that emits access audit entries for endpoints decorated with <see cref="KyrolusAuditAccessAttribute"/>.
/// </summary>
/// <param name="next">The next middleware delegate in the HTTP pipeline.</param>
public sealed class KyrolusAuditAccessMiddleware(RequestDelegate next)
{
    private readonly RequestDelegate _next = next ?? throw new ArgumentNullException(nameof(next));

    /// <summary>
    /// Executes the next middleware and records audit entries for any <see cref="KyrolusAuditAccessAttribute"/> metadata on the matched endpoint.
    /// </summary>
    /// <param name="context">The active HTTP context.</param>
    /// <param name="auditWriter">The audit writer used to persist access entries.</param>
    public async Task InvokeAsync(HttpContext context, IKyrolusAuditWriter auditWriter)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(auditWriter);

        var attributes = context.GetEndpoint()?.Metadata.GetOrderedMetadata<KyrolusAuditAccessAttribute>();
        await _next(context).ConfigureAwait(false);

        if (attributes is not { Count: > 0 })
        {
            return;
        }

        var statusCode = context.Response.StatusCode;
        var metadata = BuildMetadata(context, statusCode);

        foreach (var attr in attributes)
        {
            var effectiveAction = statusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden
                ? KyrolusAuditAction.AccessDenied
                : attr.Action;

            var entityId = ResolveEntityId(context, attr.IdRouteKey);
            await auditWriter.LogActionAsync(
                attr.EntityName,
                entityId,
                effectiveAction,
                changes: null,
                reason: attr.Reason,
                metadata: metadata,
                cancellationToken: context.RequestAborted).ConfigureAwait(false);
        }
    }

    internal static string ResolveEntityId(HttpContext context, string? idRouteKey)
    {
        if (!string.IsNullOrWhiteSpace(idRouteKey) &&
            context.Request.RouteValues.TryGetValue(idRouteKey, out var value) &&
            value is not null)
        {
            var resolved = value.ToString();
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                return resolved;
            }
        }

        return "*";
    }

    internal static IReadOnlyDictionary<string, string?> BuildMetadata(HttpContext context, int statusCode)
        => new Dictionary<string, string?>
        {
            ["Method"] = context.Request.Method,
            ["Path"] = context.Request.Path.Value,
            ["StatusCode"] = statusCode.ToString()
        };
}
