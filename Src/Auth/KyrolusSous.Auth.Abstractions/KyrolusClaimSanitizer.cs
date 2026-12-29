using System.Collections.Frozen;
using System.Security.Claims;

namespace KyrolusSous.Auth.Abstractions;

/// <summary>
/// Shared denylist helpers preventing sensitive credential fields or reserved identity, tenant,
/// and authorization claims from leaking or being injected through custom user claim bags.
/// </summary>
public static class KyrolusClaimSanitizer
{
    public static readonly FrozenSet<string> SensitiveClaimTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "AspNet.Identity.SecurityStamp",
        "security_stamp",
        "SecurityStamp",
        "password_hash",
        "PasswordHash",
        "concurrency_stamp",
        "ConcurrencyStamp",
        "client_secret",
        "clientsecret",
        "refresh_token",
        "access_token",
        "id_token",
        "password",
        "passwd",
        "passphrase",
        "pwd",
        "secret",
        "api_key",
        "api-key",
        "apikey",
        "access_key",
        "accesskey",
        "private_key",
        "private-key",
        "privatekey",
        "connection_string",
        "connection-string",
        "connectionstring",
        "credential"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static readonly FrozenSet<string> ReservedCoreClaimTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sub",
        "name",
        "preferred_username",
        "jti",
        "iat",
        "exp",
        "nbf",
        "iss",
        "aud",
        "email",
        "email_verified",
        "phone_number",
        "phone_number_verified",
        "tenant_id",
        "tenant",
        "role",
        "roles",
        "scope",
        "scp",
        "permission",
        "permissions",
        "auth_method",
        "is_impersonating",
        "actor_id",
        "actor_name",
        "impersonated_at",
        "impersonation_reason",
        "act",
        "original_sub",
        KyrolusAuthConstants.Claims.Provider,
        KyrolusAuthConstants.Claims.ProviderKey,
        ClaimTypes.NameIdentifier,
        ClaimTypes.Name,
        ClaimTypes.Email,
        ClaimTypes.Role,
        ClaimTypes.SerialNumber
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Core single-valued claims that cannot be overwritten via <c>additionalClaims</c> during JWT issuance.
    /// Impersonation metadata claims (<c>is_impersonating</c>, <c>actor_id</c>, etc.) remain allowed via explicit caller claims.
    /// </summary>
    public static readonly FrozenSet<string> ProtectedJwtCoreClaimTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "sub",
        "name",
        "jti",
        "iat",
        "exp",
        "nbf",
        "iss",
        "aud",
        "email",
        "email_verified",
        "tenant_id",
        "tenant",
        "role",
        "roles",
        "scope",
        "scp",
        "permission",
        "permissions",
        "auth_method",
        ClaimTypes.NameIdentifier,
        ClaimTypes.Name,
        ClaimTypes.Email,
        ClaimTypes.Role,
        ClaimTypes.SerialNumber
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsSensitiveClaimType(string? claimType)
        => !string.IsNullOrWhiteSpace(claimType) && SensitiveClaimTypes.Contains(claimType.Trim());

    public static bool IsReservedCoreClaimType(string? claimType)
        => !string.IsNullOrWhiteSpace(claimType) && ReservedCoreClaimTypes.Contains(claimType.Trim());

    public static bool IsDisallowedCustomClaimType(string? claimType)
        => string.IsNullOrWhiteSpace(claimType)
           || SensitiveClaimTypes.Contains(claimType.Trim())
           || ReservedCoreClaimTypes.Contains(claimType.Trim());
}
