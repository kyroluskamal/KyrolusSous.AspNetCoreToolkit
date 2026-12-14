using System.Security.Claims;
using System.Text.Json;
using KyrolusSous.Auth.Abstractions;
using Microsoft.AspNetCore.Http;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace KyrolusSous.Auth.OpenIddict;

/// <summary>
/// Writes an OpenID Connect userinfo response, disclosing only what the granted scopes allow.
/// </summary>
/// <remarks>
/// Written with <see cref="Utf8JsonWriter"/> rather than a serializer: the payload is a
/// heterogeneous bag of strings, booleans and arrays, which a reflection-free serializer models
/// badly, and hand-writing it keeps the whole package trim- and AOT-safe.
/// </remarks>
internal sealed class KyrolusUserInfoResult(KyrolusAuthUser user, ClaimsPrincipal principal) : IResult
{
    private static readonly HashSet<string> ProfileClaimKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        Claims.Name,
        Claims.GivenName,
        Claims.FamilyName,
        Claims.MiddleName,
        Claims.Nickname,
        Claims.PreferredUsername,
        Claims.Profile,
        Claims.Picture,
        Claims.Website,
        Claims.Gender,
        Claims.Birthdate,
        Claims.Zoneinfo,
        Claims.Locale,
        Claims.UpdatedAt
    };

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = "application/json; charset=utf-8";

        await using var writer = new Utf8JsonWriter(httpContext.Response.BodyWriter);
        var writtenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        writer.WriteStartObject();

        // sub is the one claim userinfo must always return, whatever the scopes.
        writer.WriteString(Claims.Subject, user.Id);
        writtenKeys.Add(Claims.Subject);

        if (principal.HasScope(Scopes.Profile))
        {
            WriteIfPresent(writer, writtenKeys, Claims.Name, user.DisplayName ?? user.UserName);
            WriteIfPresent(writer, writtenKeys, Claims.PreferredUsername, user.UserName);
            WriteIfPresent(writer, writtenKeys, Claims.Picture, GetUserClaim(KyrolusAuthConstants.Claims.Picture));
        }

        if (principal.HasScope(Scopes.Email) && !string.IsNullOrWhiteSpace(user.Email))
        {
            writer.WriteString(Claims.Email, user.Email);
            writtenKeys.Add(Claims.Email);
            writer.WriteBoolean(Claims.EmailVerified, user.EmailConfirmed);
            writtenKeys.Add(Claims.EmailVerified);
        }

        if (principal.HasScope(Scopes.Phone) && !string.IsNullOrWhiteSpace(user.PhoneNumber))
        {
            writer.WriteString(Claims.PhoneNumber, user.PhoneNumber);
            writtenKeys.Add(Claims.PhoneNumber);
            writer.WriteBoolean(Claims.PhoneNumberVerified, user.PhoneNumberConfirmed);
            writtenKeys.Add(Claims.PhoneNumberVerified);
        }

        if (principal.HasScope(Scopes.Roles) && user.Roles.Count > 0)
        {
            writer.WriteStartArray(Claims.Role);
            foreach (var role in user.Roles)
            {
                if (!string.IsNullOrWhiteSpace(role))
                {
                    writer.WriteStringValue(role);
                }
            }

            writer.WriteEndArray();
            writtenKeys.Add(Claims.Role);
        }

        WriteIfPresent(writer, writtenKeys, KyrolusAuthConstants.Claims.TenantId, user.TenantId);

        foreach (var claim in user.Claims)
        {
            if (KyrolusClaimSanitizer.IsDisallowedCustomClaimType(claim.Key))
            {
                continue;
            }

            var claimKey = claim.Key.Trim();
            if (writtenKeys.Contains(claimKey))
            {
                continue;
            }

            if (ProfileClaimKeys.Contains(claimKey) && !principal.HasScope(Scopes.Profile))
            {
                continue;
            }

            WriteIfPresent(writer, writtenKeys, claimKey, claim.Value);
        }

        writer.WriteEndObject();
        await writer.FlushAsync(httpContext.RequestAborted).ConfigureAwait(false);
    }

    private string? GetUserClaim(string claimType)
        => user.Claims.TryGetValue(claimType, out var value) ? value : null;

    private static void WriteIfPresent(Utf8JsonWriter writer, HashSet<string> writtenKeys, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) && writtenKeys.Add(name))
        {
            writer.WriteString(name, value);
        }
    }
}
