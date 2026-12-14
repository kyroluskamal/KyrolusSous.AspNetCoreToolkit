namespace KyrolusSous.Auth.Passkeys;

/// <summary>
/// Configuration options for WebAuthn / FIDO2 Passkeys registration and authentication.
/// </summary>
public sealed class KyrolusPasskeyOptions
{
    /// <summary>
    /// Relying Party ID (typically your effective domain, e.g. <c>"example.com"</c> or <c>"localhost"</c>).
    /// </summary>
    public string RelyingPartyId { get; set; } = "localhost";

    /// <summary>
    /// Human-readable Relying Party display name shown by authenticators.
    /// </summary>
    public string RelyingPartyName { get; set; } = "KyrolusSous App";

    /// <summary>
    /// Allowed WebAuthn origins (e.g. <c>"https://example.com"</c>). Case-insensitive via C# 15 collection expression arguments.
    /// </summary>
    public HashSet<string> AllowedOrigins { get; set; } = [with(StringComparer.OrdinalIgnoreCase), "https://localhost"];

    /// <summary>
    /// Lifetime of generated single-use registration/authentication challenges. Default is 5 minutes.
    /// </summary>
    public TimeSpan ChallengeTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Cryptographic challenge byte length (WebAuthn requires at least 16 bytes; default is 32).
    /// </summary>
    public int ChallengeSizeBytes { get; set; } = 32;

    /// <summary>
    /// Whether authenticators must verify the user (biometric/PIN) during registration and sign-in.
    /// </summary>
    public bool RequireUserVerification { get; set; } = true;

    /// <summary>
    /// Whether strictly increasing sign counts are enforced to detect cloned authenticators.
    /// </summary>
    public bool EnforceSignCount { get; set; } = true;

    /// <summary>
    /// Whether WebAuthn ceremonies initiated from cross-origin iframes (<c>crossOrigin: true</c> in <c>clientDataJSON</c>)
    /// are permitted. Defaults to <c>false</c> to defend against UI redressing/clickjacking.
    /// </summary>
    public bool AllowCrossOrigin { get; set; } = false;
}
