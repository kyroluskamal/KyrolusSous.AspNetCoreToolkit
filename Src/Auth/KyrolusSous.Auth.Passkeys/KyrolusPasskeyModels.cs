using Microsoft.AspNetCore.Identity;

namespace KyrolusSous.Auth.Passkeys;

public enum KyrolusPasskeyChallengePurpose
{
    Registration,
    Authentication
}

public sealed record KyrolusPasskeyCredential(
    byte[] CredentialId,
    string UserId,
    byte[] PublicKeySpki,
    uint SignCount,
    DateTimeOffset CreatedAtUtc,
    string? FriendlyName = null,
    DateTimeOffset? LastUsedAtUtc = null,
    bool IsBackupEligible = false,
    bool IsBackedUp = false,
    bool IsUserVerified = false)
{
    /// <summary>
    /// Converts this credential into .NET 11 ASP.NET Core Identity's <see cref="UserPasskeyInfo"/> representation.
    /// </summary>
    public UserPasskeyInfo ToIdentityPasskeyInfo(byte[]? attestationObject = null, byte[]? clientDataJson = null) =>
        new(
            CredentialId,
            PublicKeySpki,
            CreatedAtUtc,
            SignCount,
            transports: null,
            isUserVerified: IsUserVerified,
            isBackupEligible: IsBackupEligible,
            isBackedUp: IsBackedUp,
            attestationObject: attestationObject ?? [],
            clientDataJson: clientDataJson ?? [])
        {
            Name = FriendlyName
        };

    /// <summary>
    /// Creates a <see cref="KyrolusPasskeyCredential"/> from .NET 11 ASP.NET Core Identity's <see cref="UserPasskeyInfo"/>.
    /// </summary>
    public static KyrolusPasskeyCredential FromIdentityPasskeyInfo(string userId, UserPasskeyInfo info)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(info);

        return new KyrolusPasskeyCredential(
            info.CredentialId,
            userId,
            info.PublicKey,
            info.SignCount,
            info.CreatedAt,
            info.Name,
            LastUsedAtUtc: null,
            IsBackupEligible: info.IsBackupEligible,
            IsBackedUp: info.IsBackedUp,
            IsUserVerified: info.IsUserVerified);
    }
}

public sealed record KyrolusPasskeyChallenge(
    string ChallengeId,
    string? UserId,
    byte[] ChallengeBytes,
    KyrolusPasskeyChallengePurpose Purpose,
    DateTimeOffset ExpiresAtUtc);

public sealed record KyrolusPasskeyRegistrationOptions(
    string ChallengeId,
    string ChallengeBase64Url,
    string RpId,
    string RpName,
    string UserId,
    string UserName,
    string DisplayName,
    IReadOnlyList<string> ExcludedCredentialIds,
    int TimeoutMilliseconds,
    string UserVerification);

public sealed record KyrolusPasskeyAuthenticationOptions(
    string ChallengeId,
    string ChallengeBase64Url,
    string RpId,
    IReadOnlyList<string> AllowedCredentialIds,
    int TimeoutMilliseconds,
    string UserVerification);

public sealed record KyrolusPasskeyRegistrationResponse(
    string ChallengeId,
    byte[] CredentialId,
    byte[] ClientDataJson,
    byte[] AuthenticatorData,
    byte[] PublicKeySpki,
    string? FriendlyName = null);

public sealed record KyrolusPasskeyAuthenticationResponse(
    string ChallengeId,
    byte[] CredentialId,
    byte[] ClientDataJson,
    byte[] AuthenticatorData,
    byte[] Signature);

public sealed record KyrolusPasskeyVerificationResult(
    bool Succeeded,
    string? Error = null,
    KyrolusPasskeyCredential? Credential = null)
{
    public static KyrolusPasskeyVerificationResult Success(KyrolusPasskeyCredential credential) => new(true, null, credential);
    public static KyrolusPasskeyVerificationResult Fail(string error) => new(false, error, null);
}
