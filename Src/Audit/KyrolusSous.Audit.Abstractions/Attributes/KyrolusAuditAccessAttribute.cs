namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Marks an endpoint, controller, or action to emit an audit entry when accessed.
/// </summary>
/// <param name="entityName">The logical name of the accessed resource or entity.</param>
/// <param name="action">The audit action to record. Defaults to <see cref="KyrolusAuditAction.Read"/>.</param>
/// <param name="idRouteKey">The route parameter name used to resolve the entity identifier. Defaults to <c>"id"</c>.</param>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class KyrolusAuditAccessAttribute(
    string entityName,
    KyrolusAuditAction action = KyrolusAuditAction.Read,
    string? idRouteKey = "id") : Attribute
{
    /// <summary>
    /// Gets the logical name of the accessed resource or entity.
    /// </summary>
    public string EntityName { get; } = !string.IsNullOrWhiteSpace(entityName)
        ? entityName
        : throw new ArgumentException("Entity name cannot be empty.", nameof(entityName));

    /// <summary>
    /// Gets the audit action recorded for the endpoint access.
    /// </summary>
    public KyrolusAuditAction Action { get; } = action;

    /// <summary>
    /// Gets the optional route parameter name used to resolve the accessed entity identifier.
    /// </summary>
    public string? IdRouteKey { get; } = idRouteKey;

    /// <summary>
    /// Gets or sets an optional human-readable reason recorded with the audit entry.
    /// </summary>
    public string? Reason { get; init; }
}
