using System.Security.Claims;
using KyrolusSous.Auth.TokenRevocation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace KyrolusSous.Auth.TokenRevocation.UnitTests;

public class TokenRevocationTests
{
    private readonly KyrolusInMemoryTokenBlacklist _blacklist = new();

    [Fact(DisplayName = "Revoke Token And Is Token Revoked Work Correctly")]
    public async Task RevokeToken_And_IsTokenRevoked_WorkCorrectly()
    {
        var jti = "jwt-unique-id-123";
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(15);

        (await _blacklist.IsTokenRevokedAsync(jti)).ShouldBeFalse();

        await _blacklist.RevokeTokenAsync(jti, expiresAt);

        (await _blacklist.IsTokenRevokedAsync(jti)).ShouldBeTrue();
    }

    [Fact(DisplayName = "Expired Revoked Token Cleans Up Automatically")]
    public async Task ExpiredRevokedToken_CleansUpAutomatically()
    {
        var zeroSkewBlacklist = new KyrolusInMemoryTokenBlacklist(new KyrolusTokenRevocationOptions { ClockSkew = TimeSpan.Zero });
        var jti = "expired-token-jti";
        var pastExpiry = DateTimeOffset.UtcNow.AddSeconds(-5);

        await zeroSkewBlacklist.RevokeTokenAsync(jti, pastExpiry);

        // Since expiresAt is in the past with zero clock skew, checking it returns false
        (await zeroSkewBlacklist.IsTokenRevokedAsync(jti)).ShouldBeFalse();
    }

    [Fact(DisplayName = "Revoked Token Remains Blacklisted Within Default ClockSkew Window")]
    public async Task RevokedToken_RemainsBlacklisted_WithinDefaultClockSkewWindow()
    {
        var jti = "clock-skew-protected-jti";
        var justExpired = DateTimeOffset.UtcNow.AddSeconds(-30);

        await _blacklist.RevokeTokenAsync(jti, justExpired);

        // Default 5-minute clock skew prevents token resurrection during JWT validation skew window
        (await _blacklist.IsTokenRevokedAsync(jti)).ShouldBeTrue();
    }

    [Fact(DisplayName = "User Revocation Revokes Older Tokens And Allows Newer")]
    public async Task UserRevocation_RevokesOlderTokens_And_AllowsNewer()
    {
        var userId = "user-multi-device";
        var cutoff = DateTimeOffset.UtcNow;

        var oldTokenIssuedAt = cutoff.AddMinutes(-5);
        var newTokenIssuedAt = cutoff.AddMinutes(5);

        await _blacklist.RevokeUserTokensAsync(userId, cutoff);

        // Older token should be revoked:
        (await _blacklist.IsUserTokenRevokedAsync(userId, oldTokenIssuedAt)).ShouldBeTrue();

        // Newer token issued after the cutoff should be valid:
        (await _blacklist.IsUserTokenRevokedAsync(userId, newTokenIssuedAt)).ShouldBeFalse();
    }

    [Fact(DisplayName = "Validator Rejects Principal With Revoked Jti")]
    public async Task Validator_RejectsPrincipal_WithRevokedJti()
    {
        var jti = "revoked-principal-jti";
        await _blacklist.RevokeTokenAsync(jti, DateTimeOffset.UtcNow.AddHours(1));

        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("jti", jti),
            new Claim("sub", "user-123")
        ], "Bearer"));

        var isValid = await KyrolusTokenRevocationValidator.IsValidAsync(principal, _blacklist);
        isValid.ShouldBeFalse();
    }

    [Fact(DisplayName = "Validator Accepts Valid Principal")]
    public async Task Validator_AcceptsValidPrincipal()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("jti", "valid-unrevoked-jti"),
            new Claim("sub", "user-456")
        ], "Bearer"));

        var isValid = await KyrolusTokenRevocationValidator.IsValidAsync(principal, _blacklist);
        isValid.ShouldBeTrue();
    }

    [Fact(DisplayName = "Di Registration Add Kyrolus Token Revocation Registers Service")]
    public void DiRegistration_AddKyrolusTokenRevocation_RegistersService()
    {
        var services = new ServiceCollection();
        services.AddKyrolusTokenRevocation();

        var provider = services.BuildServiceProvider();

        provider.GetService<IKyrolusTokenBlacklist>().ShouldNotBeNull();
    }

    [Fact(DisplayName = "Purge Expired Revocations Cleans Up Unqueried Jtis")]
    public async Task PurgeExpiredRevocations_CleansUpUnqueriedJtis()
    {
        var zeroSkewBlacklist = new KyrolusInMemoryTokenBlacklist(new KyrolusTokenRevocationOptions { ClockSkew = TimeSpan.Zero });
        // Add revocation that expires shortly
        await zeroSkewBlacklist.RevokeTokenAsync("unqueried-expired-jti", DateTimeOffset.UtcNow.AddMilliseconds(50));
        await Task.Delay(100);

        var count = await zeroSkewBlacklist.PurgeExpiredRevocationsAsync();
        count.ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact(DisplayName = "Is Valid Async Correctly Parses Various Iat Formats")]
    public async Task IsValidAsync_CorrectlyParsesVariousIatFormats()
    {
        var userId = "user-formats";
        var cutoff = DateTimeOffset.UtcNow;
        await _blacklist.RevokeUserTokensAsync(userId, cutoff);

        // 1. Integer epoch seconds older than cutoff -> revoked
        var oldEpochSeconds = cutoff.AddMinutes(-5).ToUnixTimeSeconds().ToString();
        var p1 = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", userId), new Claim("iat", oldEpochSeconds)], "Bearer"));
        (await KyrolusTokenRevocationValidator.IsValidAsync(p1, _blacklist)).ShouldBeFalse();

        // 2. Float epoch seconds
        var oldEpochFloat = (cutoff.AddMinutes(-5).ToUnixTimeMilliseconds() / 1000.0).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var p2 = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", userId), new Claim("iat", oldEpochFloat)], "Bearer"));
        (await KyrolusTokenRevocationValidator.IsValidAsync(p2, _blacklist)).ShouldBeFalse();

        // 3. ISO8601 string
        var oldIso = cutoff.AddMinutes(-5).ToString("O");
        var p3 = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", userId), new Claim("iat", oldIso)], "Bearer"));
        (await KyrolusTokenRevocationValidator.IsValidAsync(p3, _blacklist)).ShouldBeFalse();
    }

    [Fact(DisplayName = "Is Valid Async Works For Principals Without Jti")]
    public async Task IsValidAsync_WorksForPrincipalsWithoutJti()
    {
        var principalWithoutJti = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", "user-no-jti")
        ], "Bearer"));

        var isValid = await KyrolusTokenRevocationValidator.IsValidAsync(principalWithoutJti, _blacklist);
        isValid.ShouldBeTrue();
    }

    [Fact(DisplayName = "Revoke User Tokens Maintains Monotonic Latest Cutoff")]
    public async Task RevokeUserTokens_MaintainsMonotonicLatestCutoff()
    {
        var userId = "user-monotonic";
        var now = DateTimeOffset.UtcNow;
        var newer = now.AddMinutes(10);
        var older = now.AddMinutes(5);

        await _blacklist.RevokeUserTokensAsync(userId, newer);
        // Submitting an older revocation should NOT roll back the cutoff!
        await _blacklist.RevokeUserTokensAsync(userId, older);

        // Token issued at now.AddMinutes(7) should be revoked because newer is now.AddMinutes(10)
        var isRevoked = await _blacklist.IsUserTokenRevokedAsync(userId, now.AddMinutes(7));
        isRevoked.ShouldBeTrue();
    }

    [Fact(DisplayName = "Revoke Token Throws On Whitespace Jti")]
    public async Task RevokeToken_Throws_OnWhitespaceJti()
    {
        await Should.ThrowAsync<ArgumentException>(async () =>
            await _blacklist.RevokeTokenAsync("   ", DateTimeOffset.UtcNow.AddMinutes(1)));
    }

    [Fact(DisplayName = "Is User Token Revoked Handles Sub Second Precision Correctly")]
    public async Task IsUserTokenRevoked_HandlesSubSecondPrecisionCorrectly()
    {
        var userId = "user-subsecond";
        var now = DateTimeOffset.UtcNow;
        var tokenIat = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds());
        var cutoff = tokenIat.AddMilliseconds(500);

        await _blacklist.RevokeUserTokensAsync(userId, cutoff);

        var isRevoked = await _blacklist.IsUserTokenRevokedAsync(userId, tokenIat);
        isRevoked.ShouldBeTrue();
    }

    [Fact(DisplayName = "Is Valid Async Returns True For Unauthenticated Principal")]
    public async Task IsValidAsync_ReturnsTrue_ForUnauthenticatedPrincipal()
    {
        var unauth = new ClaimsPrincipal(new ClaimsIdentity());
        var isValid = await KyrolusTokenRevocationValidator.IsValidAsync(unauth, _blacklist);
        isValid.ShouldBeTrue();
    }

    [Fact(DisplayName = "Revoke Token Async Ignores Tokens Already Expired")]
    public async Task RevokeTokenAsync_IgnoresTokens_AlreadyExpired()
    {
        var expiredJti = "already-expired-jti";
        var pastExpiry = DateTimeOffset.UtcNow.AddMinutes(-10);

        await _blacklist.RevokeTokenAsync(expiredJti, pastExpiry);

        var isRevoked = await _blacklist.IsTokenRevokedAsync(expiredJti);
        isRevoked.ShouldBeFalse();
    }

    [Fact(DisplayName = "Cache Token Blacklist Revokes And Validates Correctly")]
    public async Task CacheTokenBlacklist_RevokesAndValidates_Correctly()
    {
        var cache = NSubstitute.Substitute.For<KyrolusSous.Caching.Abstractions.IKyrolusCacheProvider>();
        var blacklist = new KyrolusCacheTokenBlacklist(cache);

        var jti = "distributed-jti-123";
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(30);
        var expectedEffectiveExpiry = expiresAt.Add(TimeSpan.FromMinutes(5));

        cache.GetAsync<long?>($"auth:revoked:jti:{jti}", Arg.Any<CancellationToken>())
            .Returns(expectedEffectiveExpiry.ToUnixTimeSeconds());

        var isRevoked = await blacklist.IsTokenRevokedAsync(jti);
        isRevoked.ShouldBeTrue();

        await blacklist.RevokeTokenAsync(jti, expiresAt);
        await cache.Received(1).SetAsync($"auth:revoked:jti:{jti}", expectedEffectiveExpiry.ToUnixTimeSeconds(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Cache Token Blacklist Revokes User Tokens Correctly")]
    public async Task CacheTokenBlacklist_RevokesUserTokens_Correctly()
    {
        var cache = NSubstitute.Substitute.For<KyrolusSous.Caching.Abstractions.IKyrolusCacheProvider>();
        var blacklist = new KyrolusCacheTokenBlacklist(cache);

        var userId = "user-dist-999";
        var cutoff = DateTimeOffset.UtcNow;

        cache.GetAsync<long?>($"auth:revoked:user:{userId}", Arg.Any<CancellationToken>())
            .Returns(cutoff.ToUnixTimeSeconds());

        var isRevoked = await blacklist.IsUserTokenRevokedAsync(userId, cutoff.AddMinutes(-1));
        isRevoked.ShouldBeTrue();

        var isAllowed = await blacklist.IsUserTokenRevokedAsync(userId, cutoff.AddMinutes(1));
        isAllowed.ShouldBeFalse();
    }

    [Fact(DisplayName = "Middleware Allows Unauthenticated Request")]
    public async Task Middleware_AllowsUnauthenticatedRequest()
    {
        var nextCalled = false;
        var middleware = new KyrolusTokenRevocationMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        var context = new DefaultHttpContext();

        await middleware.InvokeAsync(context);

        nextCalled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
    }

    [Fact(DisplayName = "Middleware Allows Valid Authenticated Request")]
    public async Task Middleware_AllowsValidAuthenticatedRequest()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IKyrolusTokenBlacklist>(_blacklist);
        var sp = services.BuildServiceProvider();

        var nextCalled = false;
        var middleware = new KyrolusTokenRevocationMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        var context = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("jti", "valid-active-jti"),
                new Claim("sub", "user-active")
            ], "Bearer"))
        };

        await middleware.InvokeAsync(context);

        nextCalled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
    }

    [Fact(DisplayName = "Middleware Rejects Revoked Token With 401 Unauthorized")]
    public async Task Middleware_RejectsRevokedToken_With401Unauthorized()
    {
        var jti = "revoked-edge-jti";
        await _blacklist.RevokeTokenAsync(jti, DateTimeOffset.UtcNow.AddMinutes(10));

        var services = new ServiceCollection();
        services.AddSingleton<IKyrolusTokenBlacklist>(_blacklist);
        var sp = services.BuildServiceProvider();

        var nextCalled = false;
        var middleware = new KyrolusTokenRevocationMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        var context = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("jti", jti),
                new Claim("sub", "user-revoked")
            ], "Bearer"))
        };
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        nextCalled.ShouldBeFalse();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
        context.Response.ContentType.ShouldBe("application/problem+json");
        context.Response.Headers.ContainsKey("WWW-Authenticate").ShouldBeTrue();
        context.Response.Headers["WWW-Authenticate"].ToString().ShouldContain("invalid_token");
    }

    [Fact(DisplayName = "ApplicationBuilder UseKyrolusTokenRevocation Wires Middleware Correctly")]
    public async Task ApplicationBuilder_UseKyrolusTokenRevocation_WiresMiddlewareCorrectly()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IKyrolusTokenBlacklist>(_blacklist);
        var sp = services.BuildServiceProvider();

        var builder = new ApplicationBuilder(sp);
        builder.UseKyrolusTokenRevocation();
        builder.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });

        var pipeline = builder.Build();

        var revokedJti = "piped-revoked-token";
        await _blacklist.RevokeTokenAsync(revokedJti, DateTimeOffset.UtcNow.AddMinutes(5));

        var context = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("jti", revokedJti)
            ], "Bearer"))
        };
        context.Response.Body = new MemoryStream();

        await pipeline(context);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status401Unauthorized);
    }

    [Fact(DisplayName = "Validator Rejects Revoked Impersonator Actor Id")]
    public async Task Validator_RejectsRevokedImpersonatorActorId()
    {
        var adminId = "revoked-admin-1";
        var cutoff = DateTimeOffset.UtcNow;
        await _blacklist.RevokeUserTokensAsync(adminId, cutoff);

        var impersonated = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", "victim-user-1"),
            new Claim("is_impersonating", "true"),
            new Claim("actor_id", adminId),
            new Claim("iat", cutoff.AddMinutes(-2).ToUnixTimeSeconds().ToString())
        ], "Bearer"));

        (await KyrolusTokenRevocationValidator.IsValidAsync(impersonated, _blacklist)).ShouldBeFalse();
    }

    [Fact(DisplayName = "Validator Fails Closed When Revoked User Token Lacks Iat")]
    public async Task Validator_FailsClosed_WhenRevokedUserTokenLacksIat()
    {
        var userId = "user-missing-iat";
        await _blacklist.RevokeUserTokensAsync(userId, DateTimeOffset.UtcNow);

        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", userId)
        ], "Bearer"));

        (await KyrolusTokenRevocationValidator.IsValidAsync(principal, _blacklist)).ShouldBeFalse();
    }

    [Fact(DisplayName = "Middleware Fails Closed When Blacklist Not Registered")]
    public async Task Middleware_FailsClosed_WhenBlacklistNotRegistered()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var middleware = new KyrolusTokenRevocationMiddleware(_ => Task.CompletedTask);
        var context = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user-1")], "Bearer"))
        };

        await Should.ThrowAsync<InvalidOperationException>(() => middleware.InvokeAsync(context));
    }
}

