using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KyrolusSous.Auth.Passkeys;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace KyrolusSous.Auth.Passkeys.UnitTests;

public sealed class KyrolusPasskeyServiceTests
{
    private const string RpId = "app.kyrolus.dev";
    private const string Origin = "https://app.kyrolus.dev";

    private static (KyrolusPasskeyService Service, KyrolusInMemoryPasskeyStore Store) CreateService()
    {
        var store = new KyrolusInMemoryPasskeyStore();
        var options = new KyrolusPasskeyOptions
        {
            RelyingPartyId = RpId,
            RelyingPartyName = "Kyrolus App",
            AllowedOrigins = [with(StringComparer.OrdinalIgnoreCase), Origin],
            RequireUserVerification = true,
            EnforceSignCount = true
        };
        return (new KyrolusPasskeyService(store, options), store);
    }

    private static byte[] BuildClientData(string type, string challengeBase64Url, string origin = Origin) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type, challenge = challengeBase64Url, origin }));

    private static byte[] BuildAuthenticatorData(string rpId, byte flags, uint signCount)
    {
        var data = new byte[37];
        SHA256.HashData(Encoding.UTF8.GetBytes(rpId), data.AsSpan(0, 32));
        data[32] = flags;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(33, 4), signCount);
        return data;
    }

    private static byte[] SignAssertion(ECDsa key, byte[] authData, byte[] clientDataJson)
    {
        var hash = SHA256.HashData(clientDataJson);
        var payload = new byte[authData.Length + hash.Length];
        authData.CopyTo(payload, 0);
        hash.CopyTo(payload, authData.Length);
        return key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    [Fact(DisplayName = "PasskeyService: Full registration and authentication roundtrip succeeds and advances signCount")]
    public async Task RegisterAndAuthenticate_Roundtrip_Succeeds()
    {
        var (service, _) = CreateService();
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentialId = RandomNumberGenerator.GetBytes(16);

        // 1. Registration
        var regOpts = await service.CreateRegistrationOptionsAsync("user-42", "kyrolus@example.com", "Kyrolus");
        var regClientData = BuildClientData("webauthn.create", regOpts.ChallengeBase64Url);
        var regAuthData = BuildAuthenticatorData(RpId, flags: 0x01 | 0x04 | 0x08 | 0x10, signCount: 1);

        var regResult = await service.VerifyRegistrationAsync(new KyrolusPasskeyRegistrationResponse(
            regOpts.ChallengeId,
            credentialId,
            regClientData,
            regAuthData,
            ecdsa.ExportSubjectPublicKeyInfo(),
            "Windows Hello"));

        regResult.Succeeded.ShouldBeTrue();
        regResult.Credential.ShouldNotBeNull();
        regResult.Credential.UserId.ShouldBe("user-42");
        regResult.Credential.IsBackupEligible.ShouldBeTrue();
        regResult.Credential.IsBackedUp.ShouldBeTrue();

        // 2. Authentication
        var authOpts = await service.CreateAuthenticationOptionsAsync("user-42");
        authOpts.AllowedCredentialIds.Count.ShouldBe(1);

        var authClientData = BuildClientData("webauthn.get", authOpts.ChallengeBase64Url);
        var authData = BuildAuthenticatorData(RpId, flags: 0x01 | 0x04, signCount: 2);
        var signature = SignAssertion(ecdsa, authData, authClientData);

        var authResult = await service.VerifyAuthenticationAsync(new KyrolusPasskeyAuthenticationResponse(
            authOpts.ChallengeId,
            credentialId,
            authClientData,
            authData,
            signature));

        authResult.Succeeded.ShouldBeTrue();
        authResult.Credential.ShouldNotBeNull();
        authResult.Credential.SignCount.ShouldBe(2u);
        authResult.Credential.LastUsedAtUtc.ShouldNotBeNull();
    }

    [Fact(DisplayName = "PasskeyService: Rejects cloned authenticator replay when signCount does not advance")]
    public async Task Authenticate_WithStaleSignCount_Fails()
    {
        var (service, _) = CreateService();
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentialId = RandomNumberGenerator.GetBytes(16);

        var regOpts = await service.CreateRegistrationOptionsAsync("user-1", "u1");
        var regResult = await service.VerifyRegistrationAsync(new KyrolusPasskeyRegistrationResponse(
            regOpts.ChallengeId,
            credentialId,
            BuildClientData("webauthn.create", regOpts.ChallengeBase64Url),
            BuildAuthenticatorData(RpId, 0x05, signCount: 5),
            ecdsa.ExportSubjectPublicKeyInfo()));
        regResult.Succeeded.ShouldBeTrue();

        var authOpts = await service.CreateAuthenticationOptionsAsync("user-1");
        var clientData = BuildClientData("webauthn.get", authOpts.ChallengeBase64Url);
        var authData = BuildAuthenticatorData(RpId, 0x05, signCount: 5); // Same signCount => replay
        var sig = SignAssertion(ecdsa, authData, clientData);

        var result = await service.VerifyAuthenticationAsync(new KyrolusPasskeyAuthenticationResponse(
            authOpts.ChallengeId, credentialId, clientData, authData, sig));

        result.Succeeded.ShouldBeFalse();
        result.Error.ShouldNotBeNull();
        result.Error.ShouldContain("Sign count");
    }

    [Fact(DisplayName = "PasskeyService: Rejects wrong origin, tampered signature, and challenge reuse")]
    public async Task Verify_RejectsInvalidOrigin_InvalidSignature_AndReusedChallenge()
    {
        var (service, _) = CreateService();
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentialId = RandomNumberGenerator.GetBytes(16);

        // Wrong origin
        var badOriginOpts = await service.CreateRegistrationOptionsAsync("user-1", "u1");
        var badOriginResult = await service.VerifyRegistrationAsync(new KyrolusPasskeyRegistrationResponse(
            badOriginOpts.ChallengeId,
            credentialId,
            BuildClientData("webauthn.create", badOriginOpts.ChallengeBase64Url, origin: "https://evil.example"),
            BuildAuthenticatorData(RpId, 0x05, 1),
            ecdsa.ExportSubjectPublicKeyInfo()));
        badOriginResult.Succeeded.ShouldBeFalse();
        badOriginResult.Error.ShouldNotBeNull();
        badOriginResult.Error.ShouldContain("Origin");

        // Reusing already consumed challenge fails
        var reuseResult = await service.VerifyRegistrationAsync(new KyrolusPasskeyRegistrationResponse(
            badOriginOpts.ChallengeId,
            credentialId,
            BuildClientData("webauthn.create", badOriginOpts.ChallengeBase64Url),
            BuildAuthenticatorData(RpId, 0x05, 1),
            ecdsa.ExportSubjectPublicKeyInfo()));
        reuseResult.Succeeded.ShouldBeFalse();

        // Register validly then tamper signature
        var regOpts = await service.CreateRegistrationOptionsAsync("user-1", "u1");
        (await service.VerifyRegistrationAsync(new KyrolusPasskeyRegistrationResponse(
            regOpts.ChallengeId,
            credentialId,
            BuildClientData("webauthn.create", regOpts.ChallengeBase64Url),
            BuildAuthenticatorData(RpId, 0x05, 1),
            ecdsa.ExportSubjectPublicKeyInfo()))).Succeeded.ShouldBeTrue();

        var authOpts = await service.CreateAuthenticationOptionsAsync("user-1");
        var clientData = BuildClientData("webauthn.get", authOpts.ChallengeBase64Url);
        var authData = BuildAuthenticatorData(RpId, 0x05, 2);
        var sig = SignAssertion(ecdsa, authData, clientData);
        sig[0] ^= 0xFF; // tamper

        var badSig = await service.VerifyAuthenticationAsync(new KyrolusPasskeyAuthenticationResponse(
            authOpts.ChallengeId, credentialId, clientData, authData, sig));
        badSig.Succeeded.ShouldBeFalse();
        badSig.Error.ShouldNotBeNull();
        badSig.Error.ShouldContain("signature");
    }

    [Fact(DisplayName = "PasskeyCredential: Converts cleanly to and from .NET 11 Identity UserPasskeyInfo")]
    public void IdentityPasskeyInfo_Interop_Roundtrips()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var orig = new KyrolusPasskeyCredential(
            CredentialId: [1, 2, 3, 4],
            UserId: "user-99",
            PublicKeySpki: ecdsa.ExportSubjectPublicKeyInfo(),
            SignCount: 7,
            CreatedAtUtc: new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero),
            FriendlyName: "YubiKey 5",
            IsBackupEligible: true,
            IsBackedUp: false);

        var identityInfo = orig.ToIdentityPasskeyInfo();
        var roundtripped = KyrolusPasskeyCredential.FromIdentityPasskeyInfo("user-99", identityInfo);

        roundtripped.CredentialId.ShouldBe(orig.CredentialId);
        roundtripped.PublicKeySpki.ShouldBe(orig.PublicKeySpki);
        roundtripped.SignCount.ShouldBe(orig.SignCount);
        roundtripped.FriendlyName.ShouldBe("YubiKey 5");
        roundtripped.IsBackupEligible.ShouldBeTrue();
    }

    [Fact(DisplayName = "AddKyrolusPasskeys: Registers IKyrolusPasskeyService and IKyrolusPasskeyStore in DI")]
    public void AddKyrolusPasskeys_RegistersServices()
    {
        var services = new ServiceCollection();
        services.AddKyrolusPasskeys(opt =>
        {
            opt.RelyingPartyId = RpId;
            opt.AllowedOrigins.Add(Origin);
        });

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IKyrolusPasskeyService>().ShouldNotBeNull();
        provider.GetRequiredService<IKyrolusPasskeyStore>().ShouldNotBeNull();
    }

    [Fact(DisplayName = "PasskeyService: Rejects CrossOrigin ClientData And Enforces ExpectedUserId")]
    public async Task PasskeyService_RejectsCrossOrigin_AndEnforcesExpectedUserId()
    {
        var (service, _) = CreateService();
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentialId = RandomNumberGenerator.GetBytes(16);

        // 1. crossOrigin: true rejected by default
        var crossOriginOpts = await service.CreateRegistrationOptionsAsync("user-1", "u1");
        var crossOriginClientData = System.Text.Encoding.UTF8.GetBytes(
            $$"""{"type":"webauthn.create","challenge":"{{crossOriginOpts.ChallengeBase64Url}}","origin":"{{Origin}}","crossOrigin":true}""");
        var crossOriginResult = await service.VerifyRegistrationAsync(new KyrolusPasskeyRegistrationResponse(
            crossOriginOpts.ChallengeId,
            credentialId,
            crossOriginClientData,
            BuildAuthenticatorData(RpId, 0x05, 1),
            ecdsa.ExportSubjectPublicKeyInfo()));
        crossOriginResult.Succeeded.ShouldBeFalse();
        crossOriginResult.Error.ShouldNotBeNull();
        crossOriginResult.Error.ShouldContain("Cross-origin");

        // 2. Expected user ID mismatch rejected
        var mismatchOpts = await service.CreateRegistrationOptionsAsync("user-a", "ua");
        var mismatchResult = await service.VerifyRegistrationAsync(
            new KyrolusPasskeyRegistrationResponse(
                mismatchOpts.ChallengeId,
                credentialId,
                BuildClientData("webauthn.create", mismatchOpts.ChallengeBase64Url),
                BuildAuthenticatorData(RpId, 0x05, 1),
                ecdsa.ExportSubjectPublicKeyInfo()),
            expectedUserId: "user-b");
        mismatchResult.Succeeded.ShouldBeFalse();
        mismatchResult.Error.ShouldNotBeNull();
        mismatchResult.Error.ShouldContain("authenticated user");

        // 3. IsUserVerified flag preserved when RequireUserVerification = false (0x01 = UP only, UV = false)
        var uvOptionalService = new KyrolusPasskeyService(new KyrolusInMemoryPasskeyStore(), new KyrolusPasskeyOptions
        {
            RelyingPartyId = RpId,
            RelyingPartyName = "Kyrolus App",
            AllowedOrigins = [with(StringComparer.OrdinalIgnoreCase), Origin],
            RequireUserVerification = false
        });
        var uvFalseOpts = await uvOptionalService.CreateRegistrationOptionsAsync("user-uv", "uv");
        var uvFalseResult = await uvOptionalService.VerifyRegistrationAsync(
            new KyrolusPasskeyRegistrationResponse(
                uvFalseOpts.ChallengeId,
                credentialId,
                BuildClientData("webauthn.create", uvFalseOpts.ChallengeBase64Url),
                BuildAuthenticatorData(RpId, 0x01, 1),
                ecdsa.ExportSubjectPublicKeyInfo()),
            expectedUserId: "user-uv");
        uvFalseResult.Succeeded.ShouldBeTrue();
        uvFalseResult.Credential!.IsUserVerified.ShouldBeFalse();
        uvFalseResult.Credential.ToIdentityPasskeyInfo().IsUserVerified.ShouldBeFalse();
    }
}
