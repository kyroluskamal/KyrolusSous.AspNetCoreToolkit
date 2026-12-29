using System.Diagnostics;
using System.Security.Cryptography;
using KyrolusSous.RabbitMQ.Abstractions.Interfaces;
using KyrolusSous.RabbitMQ.Abstractions.Models;
using KyrolusSous.RabbitMQ.Abstractions.Security;
using KyrolusSous.RabbitMQ.Runtime.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;

namespace KyrolusSous.RabbitMQ.Runtime.Services
{
    public class KyrolusRabbitMQUtils : IKyrolusRabbitMQUtils, global::KyrolusSous.IRabbitMQUtilsInterfaces.Interfaces.IRabbitMQUtils
    {
        internal const string EncryptedHeader = "x-kyrolus-encrypted";
        private static readonly TimeSpan MaxDelayDuration = TimeSpan.FromDays(7);

        private readonly IKyrolusRabbitMQConnection _rabbitMqConnection;
        private readonly ILogger<KyrolusRabbitMQUtils> _logger;
        private readonly KyrolusRabbitMQOptions _options;
        private readonly IKyrolusMessageEncryptor? _encryptor;
        private IChannel? _channel;
        private readonly SemaphoreSlim _channelLock = new(1, 1);

        public KyrolusRabbitMQUtils(
            IKyrolusRabbitMQConnection rabbitMqConnection,
            ILogger<KyrolusRabbitMQUtils>? logger = null,
            KyrolusRabbitMQOptions? options = null,
            IKyrolusMessageEncryptor? encryptor = null)
        {
            _rabbitMqConnection = rabbitMqConnection ?? throw new ArgumentNullException(nameof(rabbitMqConnection));
            _logger = logger ?? NullLogger<KyrolusRabbitMQUtils>.Instance;
            _options = options ?? new KyrolusRabbitMQOptions();
            _encryptor = encryptor;
        }

        private async ValueTask<byte[]> SerializePayloadAsync<TEvent>(TEvent body, IDictionary<string, object?> headers, CancellationToken cancellationToken)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(body);
            if (_encryptor is not null)
            {
                bytes = await _encryptor.EncryptAsync(bytes, cancellationToken).ConfigureAwait(false);
                headers[EncryptedHeader] = "true";
            }

            return bytes;
        }

        private async ValueTask<IChannel> GetChannelAsync(CancellationToken cancellationToken = default)
        {
            if (_channel is not null && _channel.IsOpen)
            {
                return _channel;
            }

            await _channelLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_channel is not null && _channel.IsOpen)
                {
                    return _channel;
                }

                _channel = await _rabbitMqConnection.CreateChannelAsync(cancellationToken).ConfigureAwait(false);
                return _channel;
            }
            finally
            {
                _channelLock.Release();
            }
        }

        public async Task PublishAsync<TEvent>(
            string exchange,
            string routingKey,
            TEvent body,
            bool mandatory = true,
            BasicProperties? basicProperties = null)
        {
            var channel = await GetChannelAsync().ConfigureAwait(false);

            using var activity = KyrolusRabbitMQInstrumentation.ActivitySource.StartActivity(
                $"RabbitMQ.Publish {exchange}/{routingKey}",
                ActivityKind.Producer);

            var headers = basicProperties?.Headers is not null
                ? new Dictionary<string, object?>(basicProperties.Headers)
                : new Dictionary<string, object?>();

            KyrolusRabbitMQInstrumentation.InjectTraceContext(headers, activity);

            var props = basicProperties ?? new BasicProperties();
            props.Headers = headers;
            props.DeliveryMode = DeliveryModes.Persistent;

            var bytes = await SerializePayloadAsync(body, headers, CancellationToken.None).ConfigureAwait(false);

            await channel.BasicPublishAsync(
                exchange: exchange,
                routingKey: routingKey,
                mandatory: mandatory,
                basicProperties: props,
                body: bytes).ConfigureAwait(false);

            _logger.LogDebug("Published message of type {Type} to exchange {Exchange} with routingKey {RoutingKey}",
                typeof(TEvent).Name,
                KyrolusRabbitMQInstrumentation.SanitizeErrorText(exchange, 256),
                KyrolusRabbitMQInstrumentation.SanitizeErrorText(routingKey, 256));
        }

        public async Task PublishAsync<TEvent>(
            string exchange,
            string routingKey,
            TEvent body,
            string? correlationId,
            IDictionary<string, object?>? headers = null,
            CancellationToken cancellationToken = default)
        {
            var channel = await GetChannelAsync(cancellationToken).ConfigureAwait(false);

            using var activity = KyrolusRabbitMQInstrumentation.ActivitySource.StartActivity(
                $"RabbitMQ.Publish {exchange}/{routingKey}",
                ActivityKind.Producer);

            var mergedHeaders = headers is not null
                ? new Dictionary<string, object?>(headers)
                : new Dictionary<string, object?>();

            KyrolusRabbitMQInstrumentation.InjectTraceContext(mergedHeaders, activity);

            var props = new BasicProperties
            {
                CorrelationId = correlationId,
                Headers = mergedHeaders,
                DeliveryMode = DeliveryModes.Persistent
            };

            var bytes = await SerializePayloadAsync(body, mergedHeaders, cancellationToken).ConfigureAwait(false);

            await channel.BasicPublishAsync(
                exchange: exchange,
                routingKey: routingKey,
                mandatory: true,
                basicProperties: props,
                body: bytes,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            _logger.LogDebug("Published message of type {Type} to exchange {Exchange} with correlationId {CorrelationId}",
                typeof(TEvent).Name,
                KyrolusRabbitMQInstrumentation.SanitizeErrorText(exchange, 256),
                KyrolusRabbitMQInstrumentation.SanitizeErrorText(correlationId, 256));
        }

        public async Task PublishBatchAsync<TEvent>(
            string exchange,
            string routingKey,
            IEnumerable<TEvent> events,
            bool waitForConfirms = true,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(events);
            var channel = await GetChannelAsync(cancellationToken).ConfigureAwait(false);

            using var activity = KyrolusRabbitMQInstrumentation.ActivitySource.StartActivity(
                $"RabbitMQ.PublishBatch {exchange}/{routingKey}",
                ActivityKind.Producer);

            foreach (var @event in events)
            {
                var headers = new Dictionary<string, object?>();
                KyrolusRabbitMQInstrumentation.InjectTraceContext(headers, activity);

                var props = new BasicProperties
                {
                    Headers = headers,
                    DeliveryMode = DeliveryModes.Persistent
                };

                var bytes = await SerializePayloadAsync(@event, headers, cancellationToken).ConfigureAwait(false);

                await channel.BasicPublishAsync(
                    exchange: exchange,
                    routingKey: routingKey,
                    mandatory: true,
                    basicProperties: props,
                    body: bytes,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task PublishDelayedAsync<TEvent>(
            string exchange,
            string routingKey,
            TEvent body,
            TimeSpan delay,
            string? correlationId = null,
            IDictionary<string, object?>? headers = null,
            CancellationToken cancellationToken = default)
        {
            var channel = await GetChannelAsync(cancellationToken).ConfigureAwait(false);

            if (delay <= TimeSpan.Zero || delay > MaxDelayDuration)
            {
                throw new ArgumentOutOfRangeException(nameof(delay), $"Delay duration must be between 1ms and {MaxDelayDuration.TotalDays} days.");
            }

            using var activity = KyrolusRabbitMQInstrumentation.ActivitySource.StartActivity(
                $"RabbitMQ.PublishDelayed {exchange}/{routingKey}",
                ActivityKind.Producer);

            var mergedHeaders = headers is not null
                ? new Dictionary<string, object?>(headers)
                : new Dictionary<string, object?>();

            KyrolusRabbitMQInstrumentation.InjectTraceContext(mergedHeaders, activity);

            var delayMsLong = (long)Math.Max(1, Math.Ceiling(delay.TotalMilliseconds));
            var delayMs = (int)delayMsLong;
            var keyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{exchange}\0{routingKey}")))[..16].ToLowerInvariant();
            var prefix = exchange.Length > 120 ? exchange[..120] : exchange;
            var delayQueueName = string.IsNullOrWhiteSpace(prefix)
                ? $"delay.{keyHash}.{delayMs}ms"
                : $"{prefix}.delay.{keyHash}.{delayMs}ms";

            var queueExpiresMs = (int)Math.Min(int.MaxValue, delayMsLong + TimeSpan.FromMinutes(10).TotalMilliseconds);
            var delayArgs = new Dictionary<string, object?>
            {
                ["x-message-ttl"] = delayMs,
                ["x-expires"] = queueExpiresMs,
                ["x-dead-letter-exchange"] = exchange,
                ["x-dead-letter-routing-key"] = routingKey
            };

            await channel.QueueDeclareAsync(
                queue: delayQueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: delayArgs,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var props = new BasicProperties
            {
                CorrelationId = correlationId,
                Headers = mergedHeaders,
                DeliveryMode = DeliveryModes.Persistent
            };

            var bytes = await SerializePayloadAsync(body, mergedHeaders, cancellationToken).ConfigureAwait(false);

            await channel.BasicPublishAsync(
                exchange: string.Empty,
                routingKey: delayQueueName,
                mandatory: true,
                basicProperties: props,
                body: bytes,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            _logger.LogDebug("Published delayed message of type {Type} with delay {Delay}ms to queue {Queue}",
                typeof(TEvent).Name, delayMs, KyrolusRabbitMQInstrumentation.SanitizeErrorText(delayQueueName, 256));
        }

        public async Task SetupQueueAsync(
            string exchange,
            IKyrolusQueueSetup[] queues,
            string type = ExchangeType.Direct,
            bool isDurable = true,
            bool autoDelete = false,
            IDictionary<string, object?>? arguments = null)
        {
            var channel = await GetChannelAsync().ConfigureAwait(false);

            // 1. Declare Main Exchange
            await channel.ExchangeDeclareAsync(
                exchange: exchange,
                type: type,
                durable: isDurable,
                autoDelete: autoDelete,
                arguments: arguments).ConfigureAwait(false);

            // 2. Declare Dead-Letter Exchange if enabled
            if (_options.UseDeadLetterExchange)
            {
                await channel.ExchangeDeclareAsync(
                    exchange: _options.DlxExchangeName,
                    type: ExchangeType.Direct,
                    durable: true,
                    autoDelete: false).ConfigureAwait(false);
            }

            // 3. Declare and bind queues
            foreach (var queue in queues)
            {
                var queueArgs = queue.Arguments is not null
                    ? new Dictionary<string, object?>(queue.Arguments)
                    : new Dictionary<string, object?>();

                if (_options.UseDeadLetterExchange)
                {
                    var dlxKeyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{exchange}\0{queue.Name}")))[..24].ToLowerInvariant();
                    var dlxRoutingKey = $"{_options.DlxRoutingKeyPrefix}{dlxKeyHash}";
                    queueArgs["x-dead-letter-exchange"] = _options.DlxExchangeName;
                    queueArgs["x-dead-letter-routing-key"] = dlxRoutingKey;

                    // Also declare and bind the corresponding Dead-Letter Queue
                    var dlqName = $"{queue.Name}.dlq";
                    await channel.QueueDeclareAsync(
                        queue: dlqName,
                        durable: true,
                        exclusive: false,
                        autoDelete: false).ConfigureAwait(false);

                    await channel.QueueBindAsync(
                        queue: dlqName,
                        exchange: _options.DlxExchangeName,
                        routingKey: dlxRoutingKey).ConfigureAwait(false);
                }

                await channel.QueueDeclareAsync(
                    queue: queue.Name,
                    durable: queue.Durable,
                    exclusive: queue.Exclusive,
                    autoDelete: queue.Autodelete,
                    arguments: queueArgs).ConfigureAwait(false);

                await channel.QueueBindAsync(
                    queue: queue.Name,
                    exchange: exchange,
                    routingKey: queue.RoutingKey).ConfigureAwait(false);
            }
        }
    }
}

namespace KyrolusSous.RabbitMQUtils.Services
{
    /// <summary>
    /// Backward-compatibility alias for <see cref="global::KyrolusSous.RabbitMQ.Runtime.Services.KyrolusRabbitMQUtils"/>.
    /// </summary>
    public class RabbitMQUtils : global::KyrolusSous.RabbitMQ.Runtime.Services.KyrolusRabbitMQUtils
    {
        public RabbitMQUtils(
            global::KyrolusSous.RabbitMQ.Abstractions.Interfaces.IKyrolusRabbitMQConnection rabbitMqConnection,
            Microsoft.Extensions.Logging.ILogger<global::KyrolusSous.RabbitMQ.Runtime.Services.KyrolusRabbitMQUtils>? logger = null,
            global::KyrolusSous.RabbitMQ.Abstractions.Models.KyrolusRabbitMQOptions? options = null)
            : base(rabbitMqConnection, logger, options)
        {
        }
    }
}
