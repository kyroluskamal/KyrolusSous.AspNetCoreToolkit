namespace KyrolusSous.Auth.MultiTenancy;

/// <summary>
/// Configuration options for multi-tenant resolution strategy and header spoofing defense.
/// </summary>
public sealed class KyrolusMultiTenancyOptions
{
    /// <summary>
    /// Gets or sets whether client HTTP headers (e.g. <c>X-Tenant-Id</c>) are trusted to resolve tenant identity.
    /// Defaults to <c>false</c> to defend against tenant spoofing from untrusted public clients.
    /// Enable only in secure internal microservice topologies or server-to-server calls.
    /// </summary>
    public bool AllowHeaderResolution { get; set; } = false;

    /// <summary>
    /// Gets or sets the custom header name inspected when <see cref="AllowHeaderResolution"/> is enabled.
    /// Defaults to <c>"X-Tenant-Id"</c>.
    /// </summary>
    public string HeaderName { get; set; } = "X-Tenant-Id";

    /// <summary>
    /// Gets or sets whether client HTTP Host subdomains are trusted to resolve tenant identity.
    /// Defaults to <c>false</c> to prevent Host-header tenant spoofing when <c>AllowedHosts</c> is wildcarded.
    /// When enabled, <see cref="AllowedBaseDomains"/> must specify the authoritative base domain(s).
    /// </summary>
    public bool AllowSubdomainResolution { get; set; } = false;

    /// <summary>
    /// Gets or sets the allowed base domain suffixes (e.g. <c>"example.com"</c>) accepted when
    /// <see cref="AllowSubdomainResolution"/> is enabled.
    /// </summary>
    public IReadOnlyList<string> AllowedBaseDomains { get; set; } = [];

    /// <summary>
    /// Gets or sets whether principals holding <see cref="SuperAdminRole"/> may bypass tenant boundary
    /// matching in <see cref="KyrolusTenantEndpointFilter"/>. Defaults to <c>false</c> (fail-closed).
    /// </summary>
    public bool AllowSuperAdminBypass { get; set; } = false;

    /// <summary>
    /// Gets or sets the role name permitted to bypass tenant boundary checks when
    /// <see cref="AllowSuperAdminBypass"/> is <c>true</c>. Defaults to <c>"SuperAdmin"</c>.
    /// </summary>
    public string SuperAdminRole { get; set; } = "SuperAdmin";

    /// <summary>
    /// Gets or sets whether unauthenticated callers may invoke endpoints guarded by
    /// <see cref="KyrolusTenantEndpointFilter"/>. Defaults to <c>false</c> (fail-closed with HTTP 401).
    /// </summary>
    public bool AllowAnonymous { get; set; } = false;

    /// <summary>
    /// Gets or sets the claim type used to resolve tenant identity from authenticated JWT tokens.
    /// Defaults to <c>"tenant_id"</c>.
    /// </summary>
    public string ClaimType { get; set; } = "tenant_id";
}
