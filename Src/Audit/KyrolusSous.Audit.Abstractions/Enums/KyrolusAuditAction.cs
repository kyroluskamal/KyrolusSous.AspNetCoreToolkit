namespace KyrolusSous.Audit.Abstractions;

/// <summary>
/// Represents the type of audited operation performed on an entity.
/// </summary>
public enum KyrolusAuditAction
{
    /// <summary>
    /// A new entity was created.
    /// </summary>
    Create,

    /// <summary>
    /// An existing entity was modified.
    /// </summary>
    Update,

    /// <summary>
    /// An existing entity was deleted.
    /// </summary>
    Delete,

    /// <summary>
    /// A sensitive entity or record was viewed or read.
    /// </summary>
    Read,

    /// <summary>
    /// Data was exported from the system.
    /// </summary>
    Export,

    /// <summary>
    /// A file or document was downloaded.
    /// </summary>
    Download,

    /// <summary>
    /// A user signed in to the system.
    /// </summary>
    Login,

    /// <summary>
    /// A user signed out of the system.
    /// </summary>
    Logout,

    /// <summary>
    /// An access attempt was denied due to missing authentication or authorization.
    /// </summary>
    AccessDenied,

    /// <summary>
    /// A custom domain-specific audited action was performed.
    /// </summary>
    Custom
}
