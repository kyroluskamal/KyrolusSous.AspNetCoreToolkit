namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Marks a class or property as eligible for automatic audit tracking.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class KyrolusAuditableAttribute : Attribute
{
    /// <summary>
    /// Gets or sets a value indicating whether auditing is enabled for the decorated class or property.
    /// </summary>
    public bool Enabled { get; init; } = true;
}
