using System.Security.Cryptography;
using System.Text;

namespace KyrolusSous.Validation.Caching;

/// <summary>
/// Backs <see cref="IKyrolusValidationCacheStore"/> with an <see cref="IKyrolusCacheProvider"/>, so validation
/// result caching is shared across every instance of the app instead of living in one process's memory.
/// </summary>
public sealed class KyrolusValidationDistributedCacheStore(IKyrolusCacheProvider cacheProvider) : IKyrolusValidationCacheStore
{
    private const string KeyPrefix = "kyrolus:validation:v1:";
    private readonly IKyrolusCacheProvider cacheProvider = cacheProvider ?? throw new ArgumentNullException(nameof(cacheProvider));

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<KyrolusValidationFailure>?> TryGetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;

        return await cacheProvider.GetAsync<IReadOnlyList<KyrolusValidationFailure>>(BuildScopedKey(key), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask SetAsync(string key, IReadOnlyList<KyrolusValidationFailure> failures, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key) || ttl <= TimeSpan.Zero) return;

        await cacheProvider.SetAsync(BuildScopedKey(key), failures, ttl, cancellationToken).ConfigureAwait(false);
    }

    private static string BuildScopedKey(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return KeyPrefix + Convert.ToHexStringLower(hash);
    }
}
