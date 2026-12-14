using Microsoft.AspNetCore.Http;

namespace KyrolusSous.Auth.MultiTenancy;

/// <summary>
/// Resolves tenant ID from the authenticated user's claims (default: <c>tenant_id</c>).
/// </summary>
public sealed class KyrolusClaimTenantResolver(string claimType = "tenant_id") : IKyrolusTenantResolver
{
    /// <inheritdoc />
    public ValueTask<string?> ResolveTenantIdAsync(HttpContext httpContext)
    {
        var rawClaim = httpContext.User.FindFirst(claimType)?.Value;
        if (!string.IsNullOrWhiteSpace(rawClaim))
        {
            var trimmed = rawClaim.Trim();
            if (KyrolusTenantIdValidator.IsValid(trimmed))
            {
                return ValueTask.FromResult<string?>(trimmed);
            }
        }

        return ValueTask.FromResult<string?>(null);
    }
}
