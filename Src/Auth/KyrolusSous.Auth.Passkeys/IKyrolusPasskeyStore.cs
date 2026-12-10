using System.Buffers.Text;
using System.Collections.Concurrent;

namespace KyrolusSous.Auth.Passkeys;

/// <summary>
/// Storage contract for WebAuthn passkey credentials and single-use cryptographic challenges.
/// </summary>
public interface IKyrolusPasskeyStore
{
    Task AddCredentialAsync(KyrolusPasskeyCredential credential, CancellationToken cancellationToken = default);
    Task<KyrolusPasskeyCredential?> GetCredentialAsync(byte[] credentialId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<KyrolusPasskeyCredential>> GetUserCredentialsAsync(string userId, CancellationToken cancellationToken = default);
    Task UpdateSignCountAsync(byte[] credentialId, uint signCount, DateTimeOffset lastUsedAtUtc, CancellationToken cancellationToken = default);
    Task RemoveCredentialAsync(byte[] credentialId, CancellationToken cancellationToken = default);

    Task StoreChallengeAsync(KyrolusPasskeyChallenge challenge, CancellationToken cancellationToken = default);
    Task<KyrolusPasskeyChallenge?> ConsumeChallengeAsync(string challengeId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Thread-safe in-memory <see cref="IKyrolusPasskeyStore"/> suitable for testing, prototyping, and single-instance hosts.
/// </summary>
public sealed class KyrolusInMemoryPasskeyStore : IKyrolusPasskeyStore
{
    private readonly ConcurrentDictionary<string, KyrolusPasskeyCredential> _credentials = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, KyrolusPasskeyChallenge> _challenges = new(StringComparer.Ordinal);

    public Task AddCredentialAsync(KyrolusPasskeyCredential credential, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        _credentials[EncodeKey(credential.CredentialId)] = credential;
        return Task.CompletedTask;
    }

    public Task<KyrolusPasskeyCredential?> GetCredentialAsync(byte[] credentialId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentialId);
        _credentials.TryGetValue(EncodeKey(credentialId), out var credential);
        return Task.FromResult(credential);
    }

    public Task<IReadOnlyList<KyrolusPasskeyCredential>> GetUserCredentialsAsync(string userId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        IReadOnlyList<KyrolusPasskeyCredential> list = _credentials.Values
            .Where(c => string.Equals(c.UserId, userId, StringComparison.Ordinal))
            .ToArray();
        return Task.FromResult(list);
    }

    public Task UpdateSignCountAsync(byte[] credentialId, uint signCount, DateTimeOffset lastUsedAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentialId);
        var key = EncodeKey(credentialId);
        if (_credentials.TryGetValue(key, out var existing))
        {
            _credentials[key] = existing with { SignCount = signCount, LastUsedAtUtc = lastUsedAtUtc };
        }

        return Task.CompletedTask;
    }

    public Task RemoveCredentialAsync(byte[] credentialId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentialId);
        _credentials.TryRemove(EncodeKey(credentialId), out _);
        return Task.CompletedTask;
    }

    public Task StoreChallengeAsync(KyrolusPasskeyChallenge challenge, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        _challenges[challenge.ChallengeId] = challenge;
        return Task.CompletedTask;
    }

    public Task<KyrolusPasskeyChallenge?> ConsumeChallengeAsync(string challengeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(challengeId);
        _challenges.TryRemove(challengeId, out var challenge);
        return Task.FromResult(challenge);
    }

    private static string EncodeKey(byte[] credentialId) => Base64Url.EncodeToString(credentialId);
}
