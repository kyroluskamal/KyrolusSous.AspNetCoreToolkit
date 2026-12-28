namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Represents a single property-level value change captured in an audit entry.
/// </summary>
public sealed record KyrolusPropertyChange
{
    /// <summary>
    /// Gets the name of the changed property.
    /// </summary>
    public required string PropertyName { get; init; }

    /// <summary>
    /// Gets the property value before the change, or <see langword="null"/> for newly created entities.
    /// </summary>
    public object? OriginalValue { get; init; }

    /// <summary>
    /// Gets the property value after the change, or <see langword="null"/> for deleted entities.
    /// </summary>
    public object? NewValue { get; init; }
}
