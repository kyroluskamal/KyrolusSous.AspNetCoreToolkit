using System.Security.Cryptography;
using System.Text;

namespace KyrolusSous.Caching.Redis;

/// <summary>
/// Type-safe Redis Pub/Sub messaging implementation of <see cref="IKyrolusRedisPubSub"/>.
/// </summary>
/// <remarks>
/// <b>Real-World Use Cases:</b>
/// <list type="bullet">
///   <item><description><b>Real-time User Notifications &amp; WebSockets:</b> When a user's order status changes, broadcasting an <c>OrderStatusUpdatedEvent</c> to all web nodes to push instant notifications through SignalR.</description></item>
///   <item><description><b>Microservice Cache Sync:</b> Notifying worker services when reference tables (e.g. Tax rates, shipping zones) change.</description></item>
/// </list>
/// </remarks>
public sealed class KyrolusRedisPubSub : IKyrolusRedisPubSub
{
    private readonly IConnectionMultiplexer multiplexer;
    private readonly ISubscriber subscriber;
    private readonly IKyrolusCacheSerializer serializer;
    private readonly IKyrolusCacheKeyFactory keyFactory;
    private readonly KyrolusRedisCacheOptions options;

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusRedisPubSub"/>.
    /// </summary>
    /// <param name="multiplexer">The active Redis connection multiplexer.</param>
    /// <param name="serializer">The serialization engine.</param>
    /// <param name="keyFactory">Optional key factory.</param>
    /// <param name="options">Optional Redis options.</param>
    public KyrolusRedisPubSub(
        IConnectionMultiplexer multiplexer,
        IKyrolusCacheSerializer serializer,
        IKyrolusCacheKeyFactory? keyFactory = null,
        KyrolusRedisCacheOptions? options = null)
    {
        this.multiplexer = multiplexer ?? throw new ArgumentNullException(nameof(multiplexer));
        this.subscriber = multiplexer.GetSubscriber();
        this.serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
        this.options = options ?? new KyrolusRedisCacheOptions();
        this.keyFactory = keyFactory ?? new KyrolusCacheKeyFactory(this.options.KeyPrefix);
    }

    private (string? Region, string? TenantId) ResolveNamespace()
    {
        var region = options.DefaultRegion;
        var tenantId = options.DefaultTenantId;
        if (options.RequireRegion && string.IsNullOrWhiteSpace(region))
        {
            throw new InvalidOperationException("Region is required for Redis Pub/Sub operations.");
        }

        if (options.RequireTenantId && string.IsNullOrWhiteSpace(tenantId))
        {
            throw new InvalidOperationException("TenantId is required for Redis Pub/Sub operations.");
        }

        return (region, tenantId);
    }

    private const string SignedPrefix = "v2";

    private byte[]? GetSigningKeyBytes()
        => string.IsNullOrWhiteSpace(options.PubSubSigningKey)
            ? null
            : Encoding.UTF8.GetBytes(options.PubSubSigningKey);

    private static string ComputeSignature(byte[] keyBytes, string resolvedChannel, byte[] body)
    {
        var channelBytes = Encoding.UTF8.GetBytes($"{SignedPrefix}|{resolvedChannel}|");
        var input = new byte[channelBytes.Length + body.Length];
        Buffer.BlockCopy(channelBytes, 0, input, 0, channelBytes.Length);
        Buffer.BlockCopy(body, 0, input, channelBytes.Length, body.Length);
        return Convert.ToBase64String(HMACSHA256.HashData(keyBytes, input));
    }

    private byte[] WrapPayload(string resolvedChannel, byte[] body)
    {
        var keyBytes = GetSigningKeyBytes();
        if (keyBytes is null)
        {
            return body;
        }

        var mac = ComputeSignature(keyBytes, resolvedChannel, body);
        var header = Encoding.UTF8.GetBytes($"{SignedPrefix}|{mac}|");
        var envelope = new byte[header.Length + body.Length];
        Buffer.BlockCopy(header, 0, envelope, 0, header.Length);
        Buffer.BlockCopy(body, 0, envelope, header.Length, body.Length);
        return envelope;
    }

    private byte[]? UnwrapPayload(string resolvedChannel, byte[] raw)
    {
        var keyBytes = GetSigningKeyBytes();
        if (keyBytes is null)
        {
            return raw;
        }

        var firstSep = Array.IndexOf(raw, (byte)'|');
        var secondSep = firstSep >= 0 ? Array.IndexOf(raw, (byte)'|', firstSep + 1) : -1;
        if (firstSep < 0 || secondSep < 0)
        {
            return null;
        }

        var prefix = Encoding.ASCII.GetString(raw, 0, firstSep);
        if (!string.Equals(prefix, SignedPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var providedMac = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(raw, firstSep + 1, secondSep - firstSep - 1));
        var bodyLength = raw.Length - secondSep - 1;
        var body = new byte[bodyLength];
        Buffer.BlockCopy(raw, secondSep + 1, body, 0, bodyLength);
        var expectedMac = Encoding.ASCII.GetBytes(ComputeSignature(keyBytes, resolvedChannel, body));
        return CryptographicOperations.FixedTimeEquals(expectedMac, providedMac) ? body : null;
    }

    /// <inheritdoc />
    public async Task PublishAsync<T>(string channel, T message, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        cancellationToken.ThrowIfCancellationRequested();

        var (region, tenantId) = ResolveNamespace();
        var resolvedChannel = keyFactory.BuildKey(channel, region, tenantId).ToString();
        var payload = WrapPayload(resolvedChannel, serializer.Serialize(message));

        await subscriber.PublishAsync(
            RedisChannel.Literal(resolvedChannel),
            payload,
            options.WriteCommandFlags).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IAsyncDisposable> SubscribeAsync<T>(string channel, Func<T, Task> handler, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(handler);
        cancellationToken.ThrowIfCancellationRequested();

        var (region, tenantId) = ResolveNamespace();
        var resolvedChannel = keyFactory.BuildKey(channel, region, tenantId).ToString();
        var redisChannel = RedisChannel.Literal(resolvedChannel);

        await subscriber.SubscribeAsync(redisChannel, async (_, value) =>
        {
            if (value.IsNullOrEmpty) return;
            try
            {
                var unwrapped = UnwrapPayload(resolvedChannel, (byte[])value!);
                if (unwrapped is null) return;
                var deserialized = serializer.Deserialize<T>(unwrapped);
                if (deserialized is not null)
                {
                    await handler(deserialized).ConfigureAwait(false);
                }
            }
            catch
            {
                // Best-effort message handling
            }
        }, options.ReadCommandFlags).ConfigureAwait(false);

        return new SubscriptionHandle(subscriber, redisChannel, options.WriteCommandFlags);
    }

    private sealed class SubscriptionHandle : IAsyncDisposable
    {
        private readonly ISubscriber subscriber;
        private readonly RedisChannel channel;
        private readonly CommandFlags flags;
        private int unsubscribed;

        public SubscriptionHandle(ISubscriber subscriber, RedisChannel channel, CommandFlags flags)
        {
            this.subscriber = subscriber;
            this.channel = channel;
            this.flags = flags;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref unsubscribed, 1) == 0)
            {
                await subscriber.UnsubscribeAsync(channel, flags: flags).ConfigureAwait(false);
            }
        }
    }
}
