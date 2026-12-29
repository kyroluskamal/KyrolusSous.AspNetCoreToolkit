using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KyrolusSous.Caching.Redis;

/// <summary>
/// Redis Pub/Sub implementation of <see cref="IKyrolusCacheInvalidationBus"/> that broadcasts cache eviction 
/// events across all server instances in a distributed cluster.
/// </summary>
/// <remarks>
/// <b>Real-World Multi-Server Invalidation:</b>
/// When Server 1 updates a record, it publishes a compact message to the Redis invalidation channel. 
/// Servers 2, 3, and 4 receive the event and evict the record from their local L1 memory in real-time.
/// </remarks>
public sealed class KyrolusRedisInvalidationBus : IKyrolusCacheInvalidationBus
{
    private const char MessageSeparator = ':';
    private static readonly char[] KeySeparator = ['\n'];

    private readonly ISubscriber subscriber;
    private readonly KyrolusRedisInvalidationOptions options;
    private readonly RedisChannel channel;

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusRedisInvalidationBus"/>.
    /// </summary>
    /// <param name="multiplexer">The active Redis connection multiplexer.</param>
    /// <param name="options">Optional invalidation options.</param>
    public KyrolusRedisInvalidationBus(IConnectionMultiplexer multiplexer, KyrolusRedisInvalidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(multiplexer);
        this.options = options ?? new KyrolusRedisInvalidationOptions();
        subscriber = multiplexer.GetSubscriber();
        channel = RedisChannel.Literal(this.options.Channel);
    }

    /// <inheritdoc />
    public Task PublishAsync(KyrolusCacheInvalidationMessage message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!options.Publish)
        {
            return Task.CompletedTask;
        }

        var payload = EncodeMessage(message);
        return subscriber.PublishAsync(channel, payload);
    }

    /// <inheritdoc />
    public IDisposable Subscribe(Func<KyrolusCacheInvalidationMessage, Task> handler)
    {
        if (!options.Subscribe)
        {
            return NoopSubscription.Instance;
        }

        var queue = subscriber.Subscribe(channel);
        queue.OnMessage(async message =>
        {
            try
            {
                if (!TryDecodeMessage(message.Message, out var parsed))
                {
                    return;
                }

                await handler(parsed).ConfigureAwait(false);
            }
            catch
            {
                // Invalidation subscriber should not bring down the channel queue on handler failure
            }
        });

        return new RedisSubscription(queue);
    }

    private const string SignedPrefix = "v2";
    private const int MaxPayloadLength = 64 * 1024;
    private const int MaxValuesCount = 1024;

    private byte[]? GetSigningKeyBytes()
    {
        if (!string.IsNullOrWhiteSpace(options.SigningKey))
        {
            return Encoding.UTF8.GetBytes(options.SigningKey);
        }

        if (options.RequireSignedMessages)
        {
            throw new InvalidOperationException(
                "KyrolusRedisInvalidationOptions.SigningKey must be configured when RequireSignedMessages is true.");
        }

        return null;
    }

    private static string ComputeSignature(byte[] keyBytes, string channelName, string json)
    {
        var input = Encoding.UTF8.GetBytes($"{SignedPrefix}|{channelName}|{json}");
        return Convert.ToBase64String(HMACSHA256.HashData(keyBytes, input));
    }

    private string EncodeMessage(KyrolusCacheInvalidationMessage message)
    {
        var json = JsonSerializer.Serialize(new InvalidationPayload((int)message.Kind, message.Values.ToArray()));
        var keyBytes = GetSigningKeyBytes();
        if (keyBytes is null)
        {
            return json;
        }

        var mac = ComputeSignature(keyBytes, channel.ToString(), json);
        return $"{SignedPrefix}|{mac}|{json}";
    }

    private bool TryDecodeMessage(RedisValue message, out KyrolusCacheInvalidationMessage parsed)
    {
        parsed = null!;
        if (message.IsNullOrEmpty)
        {
            return false;
        }

        try
        {
            var text = message.ToString();
            if (text.Length > MaxPayloadLength)
            {
                return false;
            }

            var keyBytes = GetSigningKeyBytes();
            string json;
            if (keyBytes is not null)
            {
                var firstSep = text.IndexOf('|');
                var secondSep = firstSep >= 0 ? text.IndexOf('|', firstSep + 1) : -1;
                if (firstSep < 0 || secondSep < 0)
                {
                    return false;
                }

                var prefix = text[..firstSep];
                if (!string.Equals(prefix, SignedPrefix, StringComparison.Ordinal))
                {
                    return false;
                }

                var providedMac = text[(firstSep + 1)..secondSep];
                json = text[(secondSep + 1)..];
                var expectedMac = ComputeSignature(keyBytes, channel.ToString(), json);
                if (!CryptographicOperations.FixedTimeEquals(
                        Encoding.ASCII.GetBytes(expectedMac),
                        Encoding.ASCII.GetBytes(providedMac)))
                {
                    return false;
                }
            }
            else
            {
                json = text;
            }

            var payload = JsonSerializer.Deserialize<InvalidationPayload>(json);
            if (payload is null ||
                !Enum.IsDefined(typeof(KyrolusCacheInvalidationKind), payload.Kind) ||
                payload.Values is null ||
                payload.Values.Length == 0 ||
                payload.Values.Length > MaxValuesCount)
            {
                return false;
            }

            parsed = new KyrolusCacheInvalidationMessage((KyrolusCacheInvalidationKind)payload.Kind, payload.Values);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed record InvalidationPayload(int Kind, string[] Values);

    private sealed class RedisSubscription(ChannelMessageQueue queue) : IDisposable
    {
        public void Dispose() => queue.Unsubscribe();
    }

    private sealed class NoopSubscription : IDisposable
    {
        public static NoopSubscription Instance { get; } = new NoopSubscription();
        public void Dispose() { }
    }
}
