namespace KyrolusSous.Caching.Redis;

/// <summary>
/// Configures Redis Pub/Sub broadcast channel and subscription settings for cluster-wide cache invalidations.
/// </summary>
public sealed class KyrolusRedisInvalidationOptions
{
    /// <summary>
    /// Gets or sets the Redis Pub/Sub channel name used to broadcast and receive eviction messages. 
    /// Defaults to <c>"kyrolus.cache.invalidation"</c>.
    /// </summary>
    public string Channel { get; set; } = "kyrolus.cache.invalidation";

    /// <summary>
    /// Gets or sets whether this node should publish invalidation messages to the Redis channel when it mutates data. Defaults to <c>true</c>.
    /// </summary>
    public bool Publish { get; set; } = true;

    /// <summary>
    /// Gets or sets whether this node should subscribe to the Redis channel to receive eviction events from other nodes. Defaults to <c>true</c>.
    /// </summary>
    public bool Subscribe { get; set; } = true;

    /// <summary>
    /// Shared secret used to authenticate Redis Pub/Sub invalidation messages via HMAC-SHA256.
    /// Required when <see cref="RequireSignedMessages"/> is <see langword="true"/>.
    /// </summary>
    public string? SigningKey { get; set; }

    /// <summary>
    /// When <see langword="true"/> (default), invalidation messages must carry a valid HMAC-SHA256 signature
    /// bound to the channel name using <see cref="SigningKey"/>.
    /// </summary>
    public bool RequireSignedMessages { get; set; } = true;

    internal static KyrolusRedisInvalidationOptions FromNearCacheOptions(KyrolusRedisNearCacheOptions options) =>
        new()
        {
            Channel = options.InvalidationChannel,
            Publish = options.PublishInvalidations,
            Subscribe = options.SubscribeInvalidations,
            SigningKey = options.InvalidationSigningKey,
            RequireSignedMessages = options.RequireSignedInvalidationMessages
        };
}
