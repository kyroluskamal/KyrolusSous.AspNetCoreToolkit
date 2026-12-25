namespace KyrolusSous.EndpointKit.Marten.Config;

public sealed class KyrolusEndpointKitOptions
{
    public string? TenantHeaderName { get; set; }
    public string? TenantClaimType { get; set; } = "tenant_id";
    public string? ScopeHeaderName { get; set; }
    public string? ScopeClaimType { get; set; } = "scope";
}
