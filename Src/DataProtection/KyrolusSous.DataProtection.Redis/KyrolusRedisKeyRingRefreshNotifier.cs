using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using KyrolusSous.DataProtection.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace KyrolusSous.DataProtection.Redis;

public sealed class KyrolusRedisKeyRingRefreshNotifier(
    IConnectionMultiplexer connection,
    IOptions<KyrolusRedisKeyRingRefreshOptions> redisOptions,
    IOptions<KyrolusDataProtectionOptions> dataProtectionOptions,
    ILogger<KyrolusRedisKeyRingRefreshNotifier> logger)
    : IKyrolusKeyRingRefreshNotifier
{
    private readonly IConnectionMultiplexer connection =
        connection ?? throw new ArgumentNullException(nameof(connection));
    private readonly KyrolusRedisKeyRingRefreshOptions redisOptions =
        redisOptions?.Value ?? throw new ArgumentNullException(nameof(redisOptions));
    private readonly KyrolusDataProtectionOptions dataProtectionOptions =
        dataProtectionOptions?.Value ?? throw new ArgumentNullException(nameof(dataProtectionOptions));
    private readonly ILogger<KyrolusRedisKeyRingRefreshNotifier> logger =
        logger ?? throw new ArgumentNullException(nameof(logger));

    public async Task PublishAsync(
        KyrolusKeyRingRefreshSignal signal,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var channel = GetChannel();
        var payload = Serialize(signal, channel.ToString());
        await connection.GetSubscriber().PublishAsync(channel, payload).ConfigureAwait(false);
    }

    public async Task ListenAsync(
        Func<KyrolusKeyRingRefreshSignal, CancellationToken, Task> handler,
        CancellationToken cancellationToken = default)
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        _ = GetSigningKeyBytes();

        var channel = GetChannel();
        var channelNameText = channel.ToString();
        var subscriber = connection.GetSubscriber();

        await subscriber.SubscribeAsync(channel, (channelName, value) =>
        {
            _ = HandleMessageAsync(channelNameText, value, handler, cancellationToken);
        }).ConfigureAwait(false);

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await subscriber.UnsubscribeAsync(channel).ConfigureAwait(false);
        }
    }

    private async Task HandleMessageAsync(
        string channelName,
        RedisValue value,
        Func<KyrolusKeyRingRefreshSignal, CancellationToken, Task> handler,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!TryDeserialize(value, channelName, out var signal))
            {
                return;
            }

            await handler(signal, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to handle key ring refresh signal.");
        }
    }

    private RedisChannel GetChannel()
    {
        var channel = redisOptions.Channel;
        if (redisOptions.IncludeApplicationNameInChannel &&
            !string.IsNullOrWhiteSpace(dataProtectionOptions.ApplicationName))
        {
            channel = $"{channel}:{dataProtectionOptions.ApplicationName}";
        }

        return new RedisChannel(channel, RedisChannel.PatternMode.Literal);
    }

    private string Serialize(KyrolusKeyRingRefreshSignal signal, string channelName)
    {
        var body = string.Join(
            '|',
            Escape(signal.ApplicationName),
            Escape(signal.InstanceId),
            signal.OccurredAt.UtcTicks.ToString(CultureInfo.InvariantCulture),
            ((int)signal.Reason).ToString(CultureInfo.InvariantCulture));

        var keyBytes = GetSigningKeyBytes();
        if (keyBytes is null)
        {
            return body;
        }

        var mac = ComputeSignature(keyBytes, channelName, body);
        return $"{SignedPrefix}|{body}|{mac}";
    }

    private const string SignedPrefix = "v2";
    private const int MaxMessageLength = 4096;
    private const int MaxIdentifierLength = 256;

    private bool TryDeserialize(
        RedisValue value,
        string channelName,
        out KyrolusKeyRingRefreshSignal signal)
    {
        signal = default!;

        if (!value.HasValue)
        {
            return false;
        }

        var raw = value.ToString();
        if (raw.Length == 0 || raw.Length > MaxMessageLength)
        {
            return false;
        }

        var keyBytes = GetSigningKeyBytes();
        string body;
        if (keyBytes is not null)
        {
            var signedParts = raw.Split('|');
            if (signedParts.Length != 6 || !string.Equals(signedParts[0], SignedPrefix, StringComparison.Ordinal))
            {
                return false;
            }

            body = string.Join('|', signedParts[1], signedParts[2], signedParts[3], signedParts[4]);
            var providedMac = signedParts[5];
            var expectedMac = ComputeSignature(keyBytes, channelName, body);
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(expectedMac),
                    Encoding.ASCII.GetBytes(providedMac)))
            {
                return false;
            }
        }
        else
        {
            body = raw;
        }

        var parts = body.Split('|', 4);
        if (parts.Length < 4)
        {
            return false;
        }

        if (!long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks))
        {
            return false;
        }

        if (!int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var reasonValue))
        {
            return false;
        }

        var appName = SanitizeIdentifier(Unescape(parts[0]));
        var instance = SanitizeIdentifier(Unescape(parts[1]));
        if (string.IsNullOrEmpty(appName) || string.IsNullOrEmpty(instance))
        {
            return false;
        }

        var reason = Enum.IsDefined(typeof(KyrolusKeyRingRefreshReason), reasonValue)
            ? (KyrolusKeyRingRefreshReason)reasonValue
            : KyrolusKeyRingRefreshReason.Unknown;

        signal = new KyrolusKeyRingRefreshSignal(
            appName,
            instance,
            new DateTimeOffset(ticks, TimeSpan.Zero),
            reason);
        return true;
    }

    private byte[]? GetSigningKeyBytes()
    {
        if (!string.IsNullOrWhiteSpace(redisOptions.SigningKey))
        {
            return Encoding.UTF8.GetBytes(redisOptions.SigningKey);
        }

        if (redisOptions.RequireSignedSignals)
        {
            throw new InvalidOperationException(
                "KyrolusRedisKeyRingRefreshOptions.SigningKey must be configured when RequireSignedSignals is true.");
        }

        return null;
    }

    private static string ComputeSignature(byte[] keyBytes, string channelName, string body)
    {
        var input = Encoding.UTF8.GetBytes($"{SignedPrefix}|{channelName}|{body}");
        var hash = HMACSHA256.HashData(keyBytes, input);
        return Convert.ToBase64String(hash);
    }

    private static string SanitizeIdentifier(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value.Length > MaxIdentifierLength)
        {
            return string.Empty;
        }

        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                return string.Empty;
            }
        }

        return value;
    }

    private static string Escape(string value)
        => Uri.EscapeDataString(value ?? string.Empty);

    private static string Unescape(string value)
        => Uri.UnescapeDataString(value ?? string.Empty);
}
