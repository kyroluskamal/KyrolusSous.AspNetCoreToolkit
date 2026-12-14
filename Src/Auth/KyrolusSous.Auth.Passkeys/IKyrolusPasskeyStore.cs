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
/// Optional extension to <see cref="IKyrolusPasskeyStore"/> providing atomic compare-and-advance sign-count updates
/// to prevent concurrent clone-detection bypasses and counter regression.
/// </summary>
public interface IKyrolusAtomicPasskeyStore : IKyrolusPasskeyStore
{
    /// <summary>
    /// Atomically updates the credential's <c>SignCount</c> if and only if the currently stored sign count
    /// matches <paramref name="expectedPreviousSignCount"/> and (when <paramref name="enforceMonotonic"/> is true)
    /// <paramref name="newSignCount"/> is strictly greater whenever either counter is non-zero.
    /// </summary>
    Task<bool> TryAdvanceSignCountAsync(
        byte[] credentialId,
        uint expectedPreviousSignCount,
        uint newSignCount,
        DateTimeOffset lastUsedAtUtc,
        bool enforceMonotonic = true,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Thread-safe in-memory <see cref="IKyrolusPasskeyStore"/> suitable for testing, prototyping, and single-instance hosts.
/// </summary>
public sealed class KyrolusInMemoryPasskeyStore(int maxPendingChallenges = 50_000) : IKyrolusAtomicPasskeyStore
{
    private readonly ConcurrentDictionary<string, KyrolusPasskeyCredential> _credentials = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, KyrolusPasskeyChallenge> _challenges = new(StringComparer.Ordinal);
    private readonly int _maxPendingChallenges = Math.Max(1, maxPendingChallenges);
    private long _lastChallengePurgeTicks;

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
        while (_credentials.TryGetValue(key, out var existing))
        {
            var nextSignCount = signCount >= existing.SignCount ? signCount : existing.SignCount;
            var updated = existing with { SignCount = nextSignCount, LastUsedAtUtc = lastUsedAtUtc };
            if (_credentials.TryUpdate(key, updated, existing))
            {
                break;
            }
        }

        return Task.CompletedTask;
    }

    public Task<bool> TryAdvanceSignCountAsync(
        byte[] credentialId,
        uint expectedPreviousSignCount,
        uint newSignCount,
        DateTimeOffset lastUsedAtUtc,
        bool enforceMonotonic = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentialId);
        var key = EncodeKey(credentialId);
        while (_credentials.TryGetValue(key, out var existing))
        {
            if (existing.SignCount != expectedPreviousSignCount)
            {
                return Task.FromResult(false);
            }

            if (enforceMonotonic && (newSignCount > 0 || existing.SignCount > 0) && newSignCount <= existing.SignCount)
            {
                return Task.FromResult(false);
            }

            var updated = existing with { SignCount = newSignCount, LastUsedAtUtc = lastUsedAtUtc };
            if (_credentials.TryUpdate(key, updated, existing))
            {
                return Task.FromResult(true);
            }
        }

        return Task.FromResult(false);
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
        var now = DateTimeOffset.UtcNow;

        if (_challenges.Count >= _maxPendingChallenges)
        {
            var nowTicks = now.UtcTicks;
            var lastTicks = Volatile.Read(ref _lastChallengePurgeTicks);
            if (nowTicks - lastTicks >= TimeSpan.FromSeconds(15).Ticks &&
                Interlocked.CompareExchange(ref _lastChallengePurgeTicks, nowTicks, lastTicks) == lastTicks)
            {
                PurgeExpiredChallenges(now);
            }

            if (_challenges.Count >= _maxPendingChallenges)
            {
                foreach (var entry in _challenges.OrderBy(static kv => kv.Value.ExpiresAtUtc).Take(Math.Max(1, _maxPendingChallenges / 20)))
                {
                    _challenges.TryRemove(entry);
                }
            }
        }

        _challenges[challenge.ChallengeId] = challenge;
        return Task.CompletedTask;
    }

    private void PurgeExpiredChallenges(DateTimeOffset now)
    {
        foreach (var entry in _challenges)
        {
            if (now > entry.Value.ExpiresAtUtc)
            {
                _challenges.TryRemove(entry);
            }
        }
    }

    public Task<KyrolusPasskeyChallenge?> ConsumeChallengeAsync(string challengeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(challengeId);
        _challenges.TryRemove(challengeId, out var challenge);
        return Task.FromResult(challenge);
    }

    private static string EncodeKey(byte[] credentialId) => Base64Url.EncodeToString(credentialId);
}
