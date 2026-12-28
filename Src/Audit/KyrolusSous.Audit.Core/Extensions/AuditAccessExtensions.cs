using KyrolusSous.Audit.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace KyrolusSous.Audit.Core;

/// <summary>
/// Application and endpoint builder extensions for opt-in access auditing.
/// </summary>
public static class AuditAccessExtensions
{
    /// <summary>
    /// Adds <see cref="KyrolusAuditAccessMiddleware"/> to the ASP.NET Core request pipeline.
    /// </summary>
    /// <param name="app">The application builder.</param>
    /// <returns>The modified <paramref name="app"/> instance.</returns>
    public static IApplicationBuilder UseKyrolusAuditAccess(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<KyrolusAuditAccessMiddleware>();
    }

    /// <summary>
    /// Attaches <see cref="KyrolusAuditAccessEndpointFilter"/> to a Minimal API endpoint so accesses are audited.
    /// </summary>
    /// <param name="builder">The route handler builder.</param>
    /// <param name="entityName">The logical name of the accessed resource or entity.</param>
    /// <param name="action">The audit action to record. Defaults to <see cref="KyrolusAuditAction.Read"/>.</param>
    /// <param name="idRouteKey">Optional route parameter name used to resolve the entity identifier.</param>
    /// <param name="reason">Optional reason stored with the audit entry.</param>
    /// <returns>The modified <paramref name="builder"/> instance.</returns>
    public static RouteHandlerBuilder AuditAccess(
        this RouteHandlerBuilder builder,
        string entityName,
        KyrolusAuditAction action = KyrolusAuditAction.Read,
        string? idRouteKey = "id",
        string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(new KyrolusAuditAccessEndpointFilter(entityName, action, idRouteKey, reason));
    }
}
