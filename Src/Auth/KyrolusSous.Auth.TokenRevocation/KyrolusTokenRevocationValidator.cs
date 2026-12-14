using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;

namespace KyrolusSous.Auth.TokenRevocation;

public static class KyrolusTokenRevocationValidator
{
    /// <summary>
    /// Validates an authenticated claims principal against the token blacklist.
    /// </summary>
    public static async Task<bool> IsValidAsync(
        ClaimsPrincipal? principal,
        IKyrolusTokenBlacklist blacklist,
        CancellationToken cancellationToken = default)
    {
        if (principal?.Identity is not { IsAuthenticated: true })
        {
            return true;
        }

        // 1. Check jti claim
        var jti = principal.FindFirst("jti")?.Value
               ?? principal.FindFirst(ClaimTypes.SerialNumber)?.Value;

        if (!string.IsNullOrWhiteSpace(jti) && await blacklist.IsTokenRevokedAsync(jti.Trim(), cancellationToken))
        {
            return false;
        }

        // 2. Parse issuance timestamp (fail closed on malformed iat; fall back to nbf / impersonated_at;
        //    if completely absent, check user-wide revocation against UnixEpoch so revoked users fail closed)
        var iatStr = principal.FindFirst("iat")?.Value;
        DateTimeOffset? issuedAt = null;
        if (!string.IsNullOrEmpty(iatStr))
        {
            if (!TryParseTimestamp(iatStr, out var parsedIat))
            {
                return false;
            }
            issuedAt = parsedIat;
        }
        else
        {
            var nbfStr = principal.FindFirst("nbf")?.Value;
            if (!string.IsNullOrEmpty(nbfStr))
            {
                if (!TryParseTimestamp(nbfStr, out var parsedNbf))
                {
                    return false;
                }
                issuedAt = parsedNbf;
            }
            else
            {
                var impAtStr = principal.FindFirst("impersonated_at")?.Value;
                if (!string.IsNullOrEmpty(impAtStr))
                {
                    if (!TryParseTimestamp(impAtStr, out var parsedImp))
                    {
                        return false;
                    }
                    issuedAt = parsedImp;
                }
            }
        }

        var effectiveIssuedAt = issuedAt ?? DateTimeOffset.UnixEpoch;

        // 3. Check user-wide revocation against sub and NameIdentifier
        var sub = principal.FindFirst("sub")?.Value;
        var nameId = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        if (!string.IsNullOrWhiteSpace(sub)
            && await blacklist.IsUserTokenRevokedAsync(sub.Trim(), effectiveIssuedAt, cancellationToken))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(nameId)
            && !string.Equals(nameId.Trim(), sub?.Trim(), StringComparison.Ordinal)
            && await blacklist.IsUserTokenRevokedAsync(nameId.Trim(), effectiveIssuedAt, cancellationToken))
        {
            return false;
        }

        // 4. Check actor_id revocation for impersonated principals
        var actorId = principal.FindFirst("actor_id")?.Value;
        if (!string.IsNullOrWhiteSpace(actorId))
        {
            var actorIssuedAt = effectiveIssuedAt;
            var impAtStr = principal.FindFirst("impersonated_at")?.Value;
            if (!string.IsNullOrEmpty(impAtStr))
            {
                if (!TryParseTimestamp(impAtStr, out var parsedImpAt))
                {
                    return false;
                }
                if (issuedAt is null || parsedImpAt < actorIssuedAt)
                {
                    actorIssuedAt = parsedImpAt;
                }
            }

            if (await blacklist.IsUserTokenRevokedAsync(actorId.Trim(), actorIssuedAt, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseTimestamp(string raw, out DateTimeOffset timestamp)
    {
        if (long.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            try
            {
                timestamp = DateTimeOffset.FromUnixTimeSeconds(seconds);
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                timestamp = default;
                return false;
            }
        }

        if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var doubleSeconds)
            && double.IsFinite(doubleSeconds))
        {
            try
            {
                timestamp = DateTimeOffset.FromUnixTimeSeconds((long)doubleSeconds);
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                timestamp = default;
                return false;
            }
        }

        return DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out timestamp);
    }

    /// <summary>
    /// Configures <see cref="JwtBearerOptions"/> to reject revoked tokens automatically.
    /// </summary>
    public static JwtBearerOptions EnforceRevocation(this JwtBearerOptions options)
    {
        var existingHandler = options.Events?.OnTokenValidated;

        options.Events ??= new JwtBearerEvents();
        options.Events.OnTokenValidated = async context =>
        {
            if (existingHandler is not null)
            {
                await existingHandler(context);
                if (context.Result?.Failure is not null)
                {
                    return;
                }
            }

            var blacklist = context.HttpContext.RequestServices.GetRequiredService<IKyrolusTokenBlacklist>();
            var isValid = await IsValidAsync(context.Principal, blacklist, context.HttpContext.RequestAborted);

            if (!isValid)
            {
                context.Fail("Token has been revoked.");
            }
        };

        return options;
    }
}

