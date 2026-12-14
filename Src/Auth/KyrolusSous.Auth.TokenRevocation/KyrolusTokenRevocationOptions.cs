namespace KyrolusSous.Auth.TokenRevocation;

/// <summary>
/// Configuration options for token revocation retention and validation.
/// </summary>
public sealed class KyrolusTokenRevocationOptions
{
    /// <summary>
    /// Additional clock-skew grace period added to revoked token expiration timestamps so
    /// revoked JWTs cannot become valid again during the JWT validator's clock-skew window.
    /// Defaults to 5 minutes to match <c>TokenValidationParameters.DefaultClockSkew</c> and <c>KyrolusJwtOptions.ClockSkew</c>.
    /// </summary>
    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan GetEffectiveClockSkew() => ClockSkew < TimeSpan.Zero ? TimeSpan.Zero : ClockSkew;
}
