namespace KyrolusSous.Auth.Impersonation;

/// <summary>
/// Authorization and tenant-isolation policy options for <see cref="KyrolusImpersonationService"/>.
/// </summary>
public sealed class KyrolusImpersonationOptions
{
    /// <summary>
    /// Roles authorized to initiate impersonation. Defaults to <c>["Admin", "SuperAdmin"]</c>.
    /// </summary>
    public IReadOnlyCollection<string> AllowedImpersonatorRoles { get; set; } = ["Admin", "SuperAdmin"];

    /// <summary>
    /// Global administrator role permitted to impersonate across tenants when
    /// <see cref="AllowCrossTenantForSuperAdmin"/> is enabled. Defaults to <c>"SuperAdmin"</c>.
    /// </summary>
    public string SuperAdminRole { get; set; } = "SuperAdmin";

    /// <summary>
    /// Target user roles that cannot be impersonated to prevent vertical privilege escalation.
    /// Defaults to <c>["SuperAdmin"]</c>.
    /// </summary>
    public IReadOnlyCollection<string> ProtectedTargetRoles { get; set; } = ["SuperAdmin"];

    /// <summary>
    /// Whether callers holding <see cref="SuperAdminRole"/> may impersonate users in other tenants.
    /// Defaults to <c>true</c>.
    /// </summary>
    public bool AllowCrossTenantForSuperAdmin { get; set; } = true;

    /// <summary>
    /// Whether inactive target accounts may be impersonated. Defaults to <c>false</c>.
    /// </summary>
    public bool AllowInactiveTargets { get; set; } = false;

    /// <summary>
    /// Whether <see cref="AllowedImpersonatorRoles"/> is enforced on <c>adminUser</c>. Defaults to <c>true</c>.
    /// </summary>
    public bool EnforceRoleChecks { get; set; } = true;
}
