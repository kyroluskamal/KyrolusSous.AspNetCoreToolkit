using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KyrolusSous.Auth.Passkeys;

/// <summary>
/// WebAuthn / FIDO2 passkey registration and passwordless sign-in verification service.
/// </summary>
public interface IKyrolusPasskeyService
{
    Task<KyrolusPasskeyRegistrationOptions> CreateRegistrationOptionsAsync(
        string userId,
        string userName,
        string? displayName = null,
        CancellationToken cancellationToken = default);

    Task<KyrolusPasskeyVerificationResult> VerifyRegistrationAsync(
        KyrolusPasskeyRegistrationResponse response,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Verifies a WebAuthn passkey registration response and enforces that the consumed registration challenge
    /// belongs to <paramref name="expectedUserId"/> before persisting the credential.
    /// </summary>
    Task<KyrolusPasskeyVerificationResult> VerifyRegistrationAsync(
        KyrolusPasskeyRegistrationResponse response,
        string expectedUserId,
        CancellationToken cancellationToken = default);

    Task<KyrolusPasskeyAuthenticationOptions> CreateAuthenticationOptionsAsync(
        string? userId = null,
        CancellationToken cancellationToken = default);

    Task<KyrolusPasskeyVerificationResult> VerifyAuthenticationAsync(
        KyrolusPasskeyAuthenticationResponse response,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Default AOT-friendly WebAuthn passkey service verifying origin, Relying Party ID hash,
/// single-use challenges, authenticator flags, sign-count replay protection, and ECDSA signatures.
/// </summary>
public sealed class KyrolusPasskeyService(
    IKyrolusPasskeyStore store,
    KyrolusPasskeyOptions? options = null,
    TimeProvider? timeProvider = null) : IKyrolusPasskeyService
{
    private const byte FlagUserPresent = 0x01;
    private const byte FlagUserVerified = 0x04;
    private const byte FlagBackupEligible = 0x08;
    private const byte FlagBackupState = 0x10;
    private const int MinAuthenticatorDataLength = 37; // 32 (rpIdHash) + 1 (flags) + 4 (signCount)

    private readonly IKyrolusPasskeyStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly KyrolusPasskeyOptions _options = options ?? new KyrolusPasskeyOptions();
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<KyrolusPasskeyRegistrationOptions> CreateRegistrationOptionsAsync(
        string userId,
        string userName,
        string? displayName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);

        var challengeBytes = RandomNumberGenerator.GetBytes(Math.Max(16, _options.ChallengeSizeBytes));
        var challengeId = Guid.NewGuid().ToString("N");
        var expiresAt = _timeProvider.GetUtcNow().Add(_options.ChallengeTimeout);

        await _store.StoreChallengeAsync(
            new KyrolusPasskeyChallenge(challengeId, userId, challengeBytes, KyrolusPasskeyChallengePurpose.Registration, expiresAt),
            cancellationToken).ConfigureAwait(false);

        var existing = await _store.GetUserCredentialsAsync(userId, cancellationToken).ConfigureAwait(false);
        var excludedIds = existing.Select(c => Base64Url.EncodeToString(c.CredentialId)).ToArray();

        return new KyrolusPasskeyRegistrationOptions(
            challengeId,
            Base64Url.EncodeToString(challengeBytes),
            _options.RelyingPartyId,
            _options.RelyingPartyName,
            userId,
            userName,
            string.IsNullOrWhiteSpace(displayName) ? userName : displayName,
            excludedIds,
            (int)_options.ChallengeTimeout.TotalMilliseconds,
            _options.RequireUserVerification ? "required" : "preferred");
    }

    public Task<KyrolusPasskeyVerificationResult> VerifyRegistrationAsync(
        KyrolusPasskeyRegistrationResponse response,
        CancellationToken cancellationToken = default)
        => VerifyRegistrationCoreAsync(response, expectedUserId: null, cancellationToken);

    public Task<KyrolusPasskeyVerificationResult> VerifyRegistrationAsync(
        KyrolusPasskeyRegistrationResponse response,
        string expectedUserId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedUserId);
        return VerifyRegistrationCoreAsync(response, expectedUserId, cancellationToken);
    }

    private async Task<KyrolusPasskeyVerificationResult> VerifyRegistrationCoreAsync(
        KyrolusPasskeyRegistrationResponse response,
        string? expectedUserId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);

        var challenge = await _store.ConsumeChallengeAsync(response.ChallengeId, cancellationToken).ConfigureAwait(false);
        if (challenge is null || challenge.Purpose != KyrolusPasskeyChallengePurpose.Registration || string.IsNullOrWhiteSpace(challenge.UserId))
            return KyrolusPasskeyVerificationResult.Fail("Invalid or already-consumed registration challenge.");

        if (expectedUserId is not null && !string.Equals(challenge.UserId, expectedUserId, StringComparison.Ordinal))
            return KyrolusPasskeyVerificationResult.Fail("Registration challenge does not belong to the authenticated user.");

        if (_timeProvider.GetUtcNow() > challenge.ExpiresAtUtc)
            return KyrolusPasskeyVerificationResult.Fail("Registration challenge has expired.");

        var clientDataError = ValidateClientData(response.ClientDataJson, "webauthn.create", challenge.ChallengeBytes);
        if (clientDataError is not null)
            return KyrolusPasskeyVerificationResult.Fail(clientDataError);

        var authDataError = ValidateAuthenticatorData(response.AuthenticatorData, out var flags, out var signCount);
        if (authDataError is not null)
            return KyrolusPasskeyVerificationResult.Fail(authDataError);

        if (response.CredentialId is not { Length: > 0 })
            return KyrolusPasskeyVerificationResult.Fail("Credential ID cannot be empty.");

        if (await _store.GetCredentialAsync(response.CredentialId, cancellationToken).ConfigureAwait(false) is not null)
            return KyrolusPasskeyVerificationResult.Fail("Credential ID is already registered.");

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(response.PublicKeySpki, out _);
        }
        catch (CryptographicException)
        {
            return KyrolusPasskeyVerificationResult.Fail("Public key is not a valid SubjectPublicKeyInfo ECDSA key.");
        }

        var credential = new KyrolusPasskeyCredential(
            response.CredentialId,
            challenge.UserId,
            response.PublicKeySpki,
            signCount,
            _timeProvider.GetUtcNow(),
            response.FriendlyName,
            LastUsedAtUtc: null,
            IsBackupEligible: (flags & FlagBackupEligible) != 0,
            IsBackedUp: (flags & FlagBackupState) != 0,
            IsUserVerified: (flags & FlagUserVerified) != 0);

        await _store.AddCredentialAsync(credential, cancellationToken).ConfigureAwait(false);
        return KyrolusPasskeyVerificationResult.Success(credential);
    }

    public async Task<KyrolusPasskeyAuthenticationOptions> CreateAuthenticationOptionsAsync(
        string? userId = null,
        CancellationToken cancellationToken = default)
    {
        var challengeBytes = RandomNumberGenerator.GetBytes(Math.Max(16, _options.ChallengeSizeBytes));
        var challengeId = Guid.NewGuid().ToString("N");
        var expiresAt = _timeProvider.GetUtcNow().Add(_options.ChallengeTimeout);

        await _store.StoreChallengeAsync(
            new KyrolusPasskeyChallenge(challengeId, userId, challengeBytes, KyrolusPasskeyChallengePurpose.Authentication, expiresAt),
            cancellationToken).ConfigureAwait(false);

        IReadOnlyList<string> allowedIds = [];
        if (!string.IsNullOrWhiteSpace(userId))
        {
            var creds = await _store.GetUserCredentialsAsync(userId, cancellationToken).ConfigureAwait(false);
            allowedIds = creds.Select(c => Base64Url.EncodeToString(c.CredentialId)).ToArray();
        }

        return new KyrolusPasskeyAuthenticationOptions(
            challengeId,
            Base64Url.EncodeToString(challengeBytes),
            _options.RelyingPartyId,
            allowedIds,
            (int)_options.ChallengeTimeout.TotalMilliseconds,
            _options.RequireUserVerification ? "required" : "preferred");
    }

    public async Task<KyrolusPasskeyVerificationResult> VerifyAuthenticationAsync(
        KyrolusPasskeyAuthenticationResponse response,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(response);

        var challenge = await _store.ConsumeChallengeAsync(response.ChallengeId, cancellationToken).ConfigureAwait(false);
        if (challenge is null || challenge.Purpose != KyrolusPasskeyChallengePurpose.Authentication)
            return KyrolusPasskeyVerificationResult.Fail("Invalid or already-consumed authentication challenge.");

        if (_timeProvider.GetUtcNow() > challenge.ExpiresAtUtc)
            return KyrolusPasskeyVerificationResult.Fail("Authentication challenge has expired.");

        var credential = await _store.GetCredentialAsync(response.CredentialId, cancellationToken).ConfigureAwait(false);
        if (credential is null)
            return KyrolusPasskeyVerificationResult.Fail("Unknown passkey credential.");

        if (!string.IsNullOrWhiteSpace(challenge.UserId) &&
            !string.Equals(credential.UserId, challenge.UserId, StringComparison.Ordinal))
        {
            return KyrolusPasskeyVerificationResult.Fail("Credential does not belong to the requested user.");
        }

        var clientDataError = ValidateClientData(response.ClientDataJson, "webauthn.get", challenge.ChallengeBytes);
        if (clientDataError is not null)
            return KyrolusPasskeyVerificationResult.Fail(clientDataError);

        var authDataError = ValidateAuthenticatorData(response.AuthenticatorData, out var flags, out var signCount);
        if (authDataError is not null)
            return KyrolusPasskeyVerificationResult.Fail(authDataError);

        if (_options.EnforceSignCount && (signCount > 0 || credential.SignCount > 0) && signCount <= credential.SignCount)
            return KyrolusPasskeyVerificationResult.Fail("Sign count did not advance; possible cloned authenticator.");

        var clientDataHash = SHA256.HashData(response.ClientDataJson);
        var signedPayload = new byte[response.AuthenticatorData.Length + clientDataHash.Length];
        response.AuthenticatorData.CopyTo(signedPayload, 0);
        clientDataHash.CopyTo(signedPayload, response.AuthenticatorData.Length);

        bool signatureValid;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(credential.PublicKeySpki, out _);
            signatureValid =
                ecdsa.VerifyData(signedPayload, response.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence) ||
                ecdsa.VerifyData(signedPayload, response.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            signatureValid = false;
        }

        if (!signatureValid)
            return KyrolusPasskeyVerificationResult.Fail("Invalid passkey cryptographic signature.");

        var now = _timeProvider.GetUtcNow();
        if (_store is IKyrolusAtomicPasskeyStore atomicStore)
        {
            var advanced = await atomicStore
                .TryAdvanceSignCountAsync(credential.CredentialId, credential.SignCount, signCount, now, _options.EnforceSignCount, cancellationToken)
                .ConfigureAwait(false);
            if (!advanced)
                return KyrolusPasskeyVerificationResult.Fail("Sign count did not advance; possible cloned authenticator.");
        }
        else
        {
            await _store.UpdateSignCountAsync(credential.CredentialId, signCount, now, cancellationToken).ConfigureAwait(false);
        }

        var updated = credential with
        {
            SignCount = signCount,
            LastUsedAtUtc = now,
            IsUserVerified = (flags & FlagUserVerified) != 0
        };
        return KyrolusPasskeyVerificationResult.Success(updated);
    }

    private string? ValidateClientData(byte[] clientDataJson, string expectedType, byte[] expectedChallenge)
    {
        if (clientDataJson is not { Length: > 0 })
            return "clientDataJSON cannot be empty.";

        try
        {
            using var doc = JsonDocument.Parse(clientDataJson);
            var root = doc.RootElement;

            if (!root.TryGetProperty("type", out var typeProp) || !string.Equals(typeProp.GetString(), expectedType, StringComparison.Ordinal))
                return $"clientDataJSON type must be '{expectedType}'.";

            if (!root.TryGetProperty("challenge", out var challengeProp))
                return "clientDataJSON is missing challenge.";

            var expectedEncoded = Base64Url.EncodeToString(expectedChallenge);
            var actualEncoded = challengeProp.GetString();
            if (actualEncoded is null ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expectedEncoded), Encoding.UTF8.GetBytes(actualEncoded)))
            {
                return "clientDataJSON challenge mismatch.";
            }

            if (!root.TryGetProperty("origin", out var originProp))
                return "clientDataJSON is missing origin.";

            var origin = originProp.GetString();
            if (string.IsNullOrWhiteSpace(origin) || !_options.AllowedOrigins.Contains(origin))
                return $"Origin '{origin}' is not in AllowedOrigins.";

            if (!_options.AllowCrossOrigin &&
                root.TryGetProperty("crossOrigin", out var crossOriginProp) &&
                crossOriginProp.ValueKind == JsonValueKind.True)
            {
                return "Cross-origin WebAuthn ceremonies are not allowed.";
            }

            return null;
        }
        catch (JsonException)
        {
            return "clientDataJSON is not valid JSON.";
        }
    }

    private string? ValidateAuthenticatorData(byte[] authenticatorData, out byte flags, out uint signCount)
    {
        flags = 0;
        signCount = 0;

        if (authenticatorData is null || authenticatorData.Length < MinAuthenticatorDataLength)
            return "authenticatorData is too short.";

        var expectedRpIdHash = SHA256.HashData(Encoding.UTF8.GetBytes(_options.RelyingPartyId));
        if (!CryptographicOperations.FixedTimeEquals(expectedRpIdHash, authenticatorData.AsSpan(0, 32)))
            return "authenticatorData RP ID hash mismatch.";

        flags = authenticatorData[32];
        if ((flags & FlagUserPresent) == 0)
            return "User presence (UP) flag is not set.";

        if (_options.RequireUserVerification && (flags & FlagUserVerified) == 0)
            return "User verification (UV) flag is required but not set.";

        signCount = BinaryPrimitives.ReadUInt32BigEndian(authenticatorData.AsSpan(33, 4));
        return null;
    }
}
