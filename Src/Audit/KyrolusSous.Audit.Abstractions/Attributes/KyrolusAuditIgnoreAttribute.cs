namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Excludes a property from automatic audit tracking even when its declaring class is auditable.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class KyrolusAuditIgnoreAttribute : Attribute;
