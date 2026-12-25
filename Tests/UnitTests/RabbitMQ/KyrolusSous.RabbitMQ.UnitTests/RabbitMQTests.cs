using System.Diagnostics;
using System.Text;
using KyrolusSous.RabbitMQ.Abstractions.Interfaces;
using KyrolusSous.RabbitMQ.Abstractions.Models;
using KyrolusSous.RabbitMQ.Runtime.Config;
using KyrolusSous.RabbitMQ.Runtime.Diagnostics;
using KyrolusSous.RabbitMQ.Runtime.Health;
using KyrolusSous.RabbitMQ.Runtime.Models;
using KyrolusSous.RabbitMQ.Runtime.Services;
using KyrolusSous.Resilience;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RabbitMQ.Client;
using Shouldly;
using Xunit;
using NSubstitute;

namespace KyrolusSous.RabbitMQ.UnitTests;

public class RabbitMQTests
{
    [Fact(DisplayName = "Options Have Safe Defaults")]
    public void Options_HaveSafeDefaults()
    {
        var options = new KyrolusRabbitMQOptions();

        options.HostName.ShouldBe("localhost");
        options.Port.ShouldBe(5671);
        options.UserName.ShouldBeEmpty();
        options.Password.ShouldBeEmpty();
        options.VirtualHost.ShouldBe("/");
        options.SslEnabled.ShouldBeTrue();
        options.PrefetchCount.ShouldBe((ushort)50);
        options.MaxRetryAttempts.ShouldBe(3);
        options.UseDeadLetterExchange.ShouldBeTrue();
        options.DlxExchangeName.ShouldBe("dlx.exchange");
        options.EnablePublisherConfirms.ShouldBeTrue();
    }

    [Fact(DisplayName = "Queue Setup Implements Both Interfaces")]
    public void QueueSetup_ImplementsBothInterfaces()
    {
        var queue = new KyrolusQueueSetup
        {
            Name = "orders-queue",
            RoutingKey = "orders.created",
            Durable = true,
            Exclusive = false,
            Autodelete = false
        };

        queue.ShouldBeAssignableTo<IKyrolusQueueSetup>();
        queue.ShouldBeAssignableTo<KyrolusSous.IRabbitMQUtilsInterfaces.Interfaces.IQueueSetup>();
        queue.Name.ShouldBe("orders-queue");
        queue.RoutingKey.ShouldBe("orders.created");
    }

    [Fact(DisplayName = "Backward Compatibility Queue Setup Alias Works")]
    public void BackwardCompatibility_QueueSetupAliasWorks()
    {
        var queue = new KyrolusSous.RabbitMQUtils.Models.QueueSetup
        {
            Name = "legacy-queue",
            RoutingKey = "legacy.key"
        };

        queue.ShouldBeAssignableTo<IKyrolusQueueSetup>();
        queue.ShouldBeAssignableTo<KyrolusSous.IRabbitMQUtilsInterfaces.Interfaces.IQueueSetup>();
    }

    [Fact(DisplayName = "Message Envelope Initializes With Correlation And Timestamp")]
    public void MessageEnvelope_InitializesWithCorrelationAndTimestamp()
    {
        var payload = new { OrderId = 123, Total = 450.50 };
        var envelope = new KyrolusMessageEnvelope<object>(payload, correlationId: "corr-999", causationId: "cause-888");

        envelope.MessageId.ShouldNotBeNull();
        envelope.CorrelationId.ShouldBe("corr-999");
        envelope.CausationId.ShouldBe("cause-888");
        envelope.Payload.ShouldBe(payload);
        envelope.Timestamp.ShouldBeLessThanOrEqualTo(DateTimeOffset.UtcNow);
    }

    [Fact(DisplayName = "Di Registration Add Kyrolus Rabbit MQ Registers Expected Services")]
    public void DiRegistration_AddKyrolusRabbitMQ_RegistersExpectedServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKyrolusRabbitMQ(options =>
        {
            options.HostName = "custom-broker";
            options.Port = 5673;
            options.UserName = "admin";
            options.Password = "pass123";
        });

        var provider = services.BuildServiceProvider();

        var options = provider.GetService<KyrolusRabbitMQOptions>();
        options.ShouldNotBeNull();
        options.HostName.ShouldBe("custom-broker");
        options.Port.ShouldBe(5673);
        options.UserName.ShouldBe("admin");

        var factory = provider.GetService<IConnectionFactory>();
        factory.ShouldNotBeNull();

        var kyrolusConn = provider.GetService<IKyrolusRabbitMQConnection>();
        kyrolusConn.ShouldNotBeNull();

        var legacyConn = provider.GetService<KyrolusSous.IRabbitMQUtilsInterfaces.Interfaces.IRabbitMQConnection>();
        legacyConn.ShouldNotBeNull();

        var kyrolusUtils = provider.GetService<IKyrolusRabbitMQUtils>();
        kyrolusUtils.ShouldNotBeNull();

        var legacyUtils = provider.GetService<KyrolusSous.IRabbitMQUtilsInterfaces.Interfaces.IRabbitMQUtils>();
        legacyUtils.ShouldNotBeNull();

        var kyrolusListener = provider.GetService<IKyrolusRabbitMqListener>();
        kyrolusListener.ShouldNotBeNull();

        var legacyListener = provider.GetService<KyrolusSous.IRabbitMQUtilsInterfaces.Interfaces.IRabbitMqListener>();
        legacyListener.ShouldNotBeNull();
    }

    [Fact(DisplayName = "Di Registration Legacy Add Rabbit MQ Registers Expected Services")]
    public void DiRegistration_LegacyAddRabbitMQ_RegistersExpectedServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRabbitMQ("my-host", "my-user", "my-pwd", 5671, 5672);

        var provider = services.BuildServiceProvider();
        var options = provider.GetService<KyrolusRabbitMQOptions>();

        options.ShouldNotBeNull();
        options.HostName.ShouldBe("my-host");
        options.UserName.ShouldBe("my-user");
        options.Password.ShouldBe("my-pwd");
        options.Port.ShouldBe(5671);
        options.SslEnabled.ShouldBeTrue();
    }

    [Fact(DisplayName = "Message Envelope Serializes And Deserializes Correctly")]
    public void MessageEnvelope_SerializesAndDeserializesCorrectly()
    {
        var original = new KyrolusMessageEnvelope<string>("test-payload", "c-123", "causation-456")
        {
            Headers = new Dictionary<string, string>
            {
                ["tenant-id"] = "tenant-001",
                ["environment"] = "staging"
            }
        };

        var json = System.Text.Json.JsonSerializer.Serialize(original);
        var restored = System.Text.Json.JsonSerializer.Deserialize<KyrolusMessageEnvelope<string>>(json);

        restored.ShouldNotBeNull();
        restored.Payload.ShouldBe("test-payload");
        restored.CorrelationId.ShouldBe("c-123");
        restored.CausationId.ShouldBe("causation-456");
        restored.Headers["tenant-id"].ShouldBe("tenant-001");
        restored.Headers["environment"].ShouldBe("staging");
    }

    [Fact(DisplayName = "Options Allows Custom Heartbeat And Retries")]
    public void Options_AllowsCustomHeartbeatAndRetries()
    {
        var options = new KyrolusRabbitMQOptions
        {
            RequestedHeartbeat = TimeSpan.FromSeconds(30),
            MaxRetryAttempts = 5,
            RetryInitialDelay = TimeSpan.FromMilliseconds(500),
            RetryBackoffMultiplier = 3.0,
            UseDeadLetterExchange = true,
            DlxExchangeName = "custom.dlx",
            DlxRoutingKeyPrefix = "dead."
        };

        options.RequestedHeartbeat.ShouldBe(TimeSpan.FromSeconds(30));
        options.MaxRetryAttempts.ShouldBe(5);
        options.RetryInitialDelay.ShouldBe(TimeSpan.FromMilliseconds(500));
        options.RetryBackoffMultiplier.ShouldBe(3.0);
        options.DlxExchangeName.ShouldBe("custom.dlx");
        options.DlxRoutingKeyPrefix.ShouldBe("dead.");
    }

    #region Enterprise Features Tests

    [Fact(DisplayName = "Consumer Options Defaults And Configures Correctly")]
    public void ConsumerOptions_DefaultsAndConfiguresCorrectly()
    {
        var options = new KyrolusRabbitMQConsumerOptions
        {
            QueueName = "orders-processing",
            ExchangeName = "orders.exchange",
            RoutingKey = "orders.#",
            PrefetchCount = 25,
            MaxRetries = 5,
            RetryDelay = TimeSpan.FromSeconds(2),
            UseDeadLetterOnFailure = true
        };

        options.QueueName.ShouldBe("orders-processing");
        options.ExchangeName.ShouldBe("orders.exchange");
        options.RoutingKey.ShouldBe("orders.#");
        options.PrefetchCount.ShouldBe((ushort)25);
        options.MaxRetries.ShouldBe(5);
        options.RetryDelay.ShouldBe(TimeSpan.FromSeconds(2));
        options.UseDeadLetterOnFailure.ShouldBeTrue();
    }

    [Fact(DisplayName = "Instrumentation Inject And Extract Trace Context Roundtrips Successfully")]
    public void Instrumentation_InjectAndExtractTraceContext_RoundtripsSuccessfully()
    {
        using var activity = new Activity("TestActivity").Start();
        var headers = new Dictionary<string, object?>();

        KyrolusRabbitMQInstrumentation.InjectTraceContext(headers, activity);

        headers.ShouldContainKey(KyrolusRabbitMQInstrumentation.TraceParentHeader);
        headers[KyrolusRabbitMQInstrumentation.TraceParentHeader].ShouldBe(activity.Id);

        var extractedContext = KyrolusRabbitMQInstrumentation.ExtractTraceContext(headers);
        extractedContext.TraceId.ShouldBe(activity.TraceId);
        extractedContext.SpanId.ShouldBe(activity.SpanId);
    }

    [Fact(DisplayName = "Di Registration Add Consumer And Rpc Client Registers Expected Services")]
    public void DiRegistration_AddConsumerAndRpcClient_RegistersExpectedServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKyrolusRabbitMQ(options =>
        {
            options.HostName = "localhost";
            options.UserName = "test-user";
            options.Password = "test-password";
        });
        services.AddKyrolusRabbitMQRpcClient();
        services.AddKyrolusRabbitMQHealthCheck();
        services.AddKyrolusRabbitMQConsumer<TestOrderCreatedConsumer, TestOrderCreatedEvent>(opt =>
        {
            opt.QueueName = "orders.test.queue";
            opt.PrefetchCount = 15;
        });

        var provider = services.BuildServiceProvider();

        var rpcClient = provider.GetService<IKyrolusRabbitMQRpcClient>();
        rpcClient.ShouldNotBeNull();

        var healthCheck = provider.GetService<KyrolusRabbitMQHealthCheck>();
        healthCheck.ShouldNotBeNull();

        var hostedServices = provider.GetServices<IHostedService>();
        hostedServices.ShouldContain(s => s is KyrolusRabbitMQConsumerBackgroundService<TestOrderCreatedConsumer, TestOrderCreatedEvent>);
    }

    [Fact(DisplayName = "Consume Context Record Holds All Properties")]
    public void ConsumeContext_Record_HoldsAllProperties()
    {
        var headers = new Dictionary<string, object?> { ["custom-header"] = "custom-value" };
        var context = new KyrolusRabbitMQConsumeContext(
            Exchange: "events.exchange",
            RoutingKey: "event.created",
            DeliveryTag: 12345,
            Redelivered: true,
            MessageId: "msg-001",
            CorrelationId: "corr-001",
            TraceParent: "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
            Headers: headers);

        context.Exchange.ShouldBe("events.exchange");
        context.RoutingKey.ShouldBe("event.created");
        context.DeliveryTag.ShouldBe((ulong)12345);
        context.Redelivered.ShouldBeTrue();
        context.MessageId.ShouldBe("msg-001");
        context.CorrelationId.ShouldBe("corr-001");
        context.TraceParent.ShouldBe("00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01");
        context.Headers["custom-header"].ShouldBe("custom-value");
    }

    [Fact(DisplayName = "Outbox Store Add And Retrieve Pending Messages Successfully")]
    public async Task OutboxStore_AddAndRetrievePendingMessages_Successfully()
    {
        var store = new KyrolusSous.RabbitMQ.Runtime.Outbox.KyrolusKyrolusInMemoryOutboxStore();
        var msg = new KyrolusSous.RabbitMQ.Abstractions.Outbox.KyrolusOutboxMessage
        {
            Exchange = "orders.exchange",
            RoutingKey = "order.created",
            Payload = "{\"OrderId\": 123}",
            MessageType = "OrderCreated"
        };

        await store.AddAsync(msg);
        var pending = await store.GetPendingMessagesAsync(10);

        pending.Count.ShouldBe(1);
        pending[0].Exchange.ShouldBe("orders.exchange");

        await store.MarkAsProcessedAsync(msg.Id);
        var afterProcessed = await store.GetPendingMessagesAsync(10);
        afterProcessed.Count.ShouldBe(0);
    }

    [Fact(DisplayName = "Idempotency Store Acquire Lock And Cache Result Prevents Duplicate")]
    public async Task IdempotencyStore_AcquireLockAndCacheResult_PreventsDuplicate()
    {
        var store = new KyrolusSous.RabbitMQ.Runtime.Idempotency.KyrolusInMemoryIdempotencyStore();
        var key = "idemp-key-100";

        var acquiredFirst = await store.TryAcquireLockAsync(key, TimeSpan.FromMinutes(1));
        acquiredFirst.ShouldBeTrue();

        var acquiredSecond = await store.TryAcquireLockAsync(key, TimeSpan.FromMinutes(1));
        acquiredSecond.ShouldBeFalse(); // Lock already held

        await store.SetResultAsync(key, "{\"status\": \"success\"}", TimeSpan.FromHours(1));

        var cachedResult = await store.GetResultAsync(key);
        cachedResult.ShouldBe("{\"status\": \"success\"}");
    }

    [Fact(DisplayName = "Aes Message Encryptor Encrypt And Decrypt Roundtrips Successfully")]
    public void AesMessageEncryptor_EncryptAndDecrypt_RoundtripsSuccessfully()
    {
        var key = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(key);

        var encryptor = new KyrolusSous.RabbitMQ.Runtime.Security.KyrolusAesMessageEncryptor(key);
        var originalText = "Sensitive Payload: Bank Account #1234-5678";
        var rawBytes = System.Text.Encoding.UTF8.GetBytes(originalText);

        var encryptedBytes = encryptor.Encrypt(rawBytes);
        encryptedBytes.ShouldNotBeNull();
        encryptedBytes.Length.ShouldBeGreaterThan(rawBytes.Length);

        var decryptedBytes = encryptor.Decrypt(encryptedBytes);
        var decryptedText = System.Text.Encoding.UTF8.GetString(decryptedBytes);

        decryptedText.ShouldBe(originalText);
    }

    [Fact(DisplayName = "Gzip Message Compressor Compress And Decompress Roundtrips Successfully")]
    public void GzipMessageCompressor_CompressAndDecompress_RoundtripsSuccessfully()
    {
        var compressor = new KyrolusSous.RabbitMQ.Runtime.Compression.KyrolusGzipMessageCompressor();
        compressor.EncodingName.ShouldBe("gzip");

        var largeString = string.Join(",", Enumerable.Repeat("KyrolusSous Enterprise Messaging System Test Data", 100));
        var rawBytes = System.Text.Encoding.UTF8.GetBytes(largeString);

        var compressed = compressor.Compress(rawBytes);
        compressed.Length.ShouldBeLessThan(rawBytes.Length);

        var decompressed = compressor.Decompress(compressed);
        var restoredString = System.Text.Encoding.UTF8.GetString(decompressed);

        restoredString.ShouldBe(largeString);
    }

    [Fact(DisplayName = "Circuit Breaker Trips After Threshold And Recovers")]
    public void CircuitBreaker_TripsAfterThreshold_AndRecovers()
    {
        var breaker = new KyrolusSous.RabbitMQ.Runtime.Resilience.KyrolusConsumerCircuitBreaker(
            consecutiveFailureThreshold: 3,
            breakDuration: TimeSpan.FromMilliseconds(50));

        breaker.CanExecute().ShouldBeTrue();
        breaker.State.ShouldBe(KyrolusCircuitState.Closed);

        breaker.ReportFailure();
        breaker.ReportFailure();
        breaker.CanExecute().ShouldBeTrue();

        breaker.ReportFailure(); // 3rd failure -> Opens circuit
        breaker.State.ShouldBe(KyrolusCircuitState.Open);
        breaker.CanExecute().ShouldBeFalse();

        breaker.Reset();
        breaker.CanExecute().ShouldBeTrue();
        breaker.State.ShouldBe(KyrolusCircuitState.Closed);
    }

    [Fact(DisplayName = "Topology Builder Fluent Api Configures Exchanges And Queues")]
    public void TopologyBuilder_FluentApi_ConfiguresExchangesAndQueues()
    {
        var builder = new KyrolusSous.RabbitMQ.Runtime.Topology.KyrolusRabbitMQTopologyBuilder();
        builder.AddExchange("orders.topic", global::RabbitMQ.Client.ExchangeType.Topic)
               .AddQueue("orders.processing.queue")
               .BindQueue("orders.processing.queue", "orders.topic", "orders.#");

        builder.Exchanges.Count.ShouldBe(1);
        builder.Exchanges[0].Name.ShouldBe("orders.topic");
        builder.Exchanges[0].Type.ShouldBe(global::RabbitMQ.Client.ExchangeType.Topic);

        builder.Queues.Count.ShouldBe(1);
        builder.Queues[0].Name.ShouldBe("orders.processing.queue");

        builder.Bindings.Count.ShouldBe(1);
        builder.Bindings[0].RoutingKey.ShouldBe("orders.#");
    }

    [Fact(DisplayName = "Di Registration Enterprise Features Registers All Services")]
    public void DiRegistration_EnterpriseFeatures_RegistersAllServices()
    {
        var key = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(key);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKyrolusRabbitMQ(options =>
        {
            options.UserName = "test-user";
            options.Password = "test-password";
        });
        services.AddKyrolusRabbitMQOutbox(TimeSpan.FromSeconds(1));
        services.AddKyrolusRabbitMQIdempotency();
        services.AddKyrolusRabbitMQTopology(b => b.AddExchange("app.exchange"));
        services.AddKyrolusRabbitMQEncryption(key);
        services.AddKyrolusRabbitMQCompression();

        var provider = services.BuildServiceProvider();

        provider.GetService<KyrolusSous.RabbitMQ.Abstractions.Outbox.IKyrolusOutboxStore>().ShouldNotBeNull();
        provider.GetService<KyrolusSous.RabbitMQ.Abstractions.Idempotency.IKyrolusIdempotencyStore>().ShouldNotBeNull();
        provider.GetService<KyrolusSous.RabbitMQ.Abstractions.Topology.IKyrolusRabbitMQTopologyBuilder>().ShouldNotBeNull();
        provider.GetService<KyrolusSous.RabbitMQ.Abstractions.Security.IKyrolusMessageEncryptor>().ShouldNotBeNull();
        provider.GetService<KyrolusSous.RabbitMQ.Abstractions.Compression.IKyrolusMessageCompressor>().ShouldNotBeNull();
    }

    [Fact(DisplayName = "Saga Coordinator Executes Steps And Compensates On Failure Correctly")]
    public async Task SagaCoordinator_ExecutesStepsAndCompensatesOnFailure_Correctly()
    {
        var store = new KyrolusSous.RabbitMQ.Runtime.Sagas.KyrolusInMemorySagaStore<KyrolusSous.RabbitMQ.Abstractions.Sagas.KyrolusSagaState>();
        var coordinator = new KyrolusSous.RabbitMQ.Runtime.Sagas.KyrolusSagaCoordinator<KyrolusSous.RabbitMQ.Abstractions.Sagas.KyrolusSagaState>(store);

        var state = new KyrolusSous.RabbitMQ.Abstractions.Sagas.KyrolusSagaState
        {
            CorrelationId = "saga-1234"
        };

        bool step1Compensated = false;

        await coordinator.ExecuteStepAsync(
            state,
            "Step1_ReserveStock",
            () => Task.CompletedTask,
            () => { step1Compensated = true; return Task.CompletedTask; });

        state.CurrentState.ShouldBe("Step1_ReserveStock");

        // Step 2 fails and should trigger step 1 compensation
        await Should.ThrowAsync<InvalidOperationException>(async () =>
        {
            await coordinator.ExecuteStepAsync(
                state,
                "Step2_ChargePayment",
                () => throw new InvalidOperationException("Card declined"),
                () => Task.CompletedTask);
        });

        step1Compensated.ShouldBeTrue();
        state.CurrentState.ShouldBe("Compensated");
        state.IsFaulted.ShouldBeTrue();
    }

    [Fact(DisplayName = "Cloud Event Envelope Initializes With Standard Attributes Correctly")]
    public void CloudEventEnvelope_InitializesWithStandardAttributes_Correctly()
    {
        var payload = new { TransactionId = "tx-99", Amount = 1500.00 };
        var envelope = new KyrolusSous.RabbitMQ.Abstractions.Models.KyrolusCloudEventEnvelope<object>(
            payload,
            source: "/billing-service",
            subject: "tx/created");

        envelope.SpecVersion.ShouldBe("1.0");
        envelope.Source.ShouldBe("/billing-service");
        envelope.Subject.ShouldBe("tx/created");
        envelope.DataContentType.ShouldBe("application/json");
        envelope.Data.ShouldBe(payload);
        envelope.Time.ShouldBeLessThanOrEqualTo(DateTimeOffset.UtcNow);
    }

    [Fact(DisplayName = "Message Upcaster Transforms V1 To V2 Successfully")]
    public void MessageUpcaster_TransformsV1ToV2_Successfully()
    {
        var registry = new KyrolusSous.RabbitMQ.Runtime.Evolution.KyrolusMessageUpcasterRegistry();
        registry.Register(new OrderPlacedV1ToV2Upcaster());

        var v1 = new OrderPlacedV1(101, "Alice");
        var upcasted = registry.Upcast(v1);

        upcasted.ShouldBeOfType<OrderPlacedV2>();
        var v2 = (OrderPlacedV2)upcasted;
        v2.OrderId.ShouldBe(101);
        v2.CustomerName.ShouldBe("Alice");
        v2.Email.ShouldBe("unspecified@domain.com");
    }

    [Fact(DisplayName = "Rate Limiter Token Bucket Limits And Acquires Tokens")]
    public async Task RateLimiter_TokenBucket_LimitsAndAcquiresTokens()
    {
        var limiter = new KyrolusSous.RabbitMQ.Runtime.RateLimiting.KyrolusTokenBucketRateLimiter(maxTokensPerSecond: 10, burstCapacity: 2);

        var canAcquire1 = limiter.TryAcquire(1);
        canAcquire1.ShouldBeTrue();

        var canAcquire2 = limiter.TryAcquire(1);
        canAcquire2.ShouldBeTrue();

        // Third immediate acquire without refill should fail or wait
        var canAcquire3 = limiter.TryAcquire(1);
        canAcquire3.ShouldBeFalse();

        // Async acquire should succeed after short refill delay
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await limiter.AcquireAsync(1, cts.Token);
    }

    [Fact(DisplayName = "Resilience Consumer Rate Limiter And Partitioned Limiter Work Correctly")]
    public async Task ResilienceConsumerRateLimiter_And_PartitionedLimiter_WorkCorrectly()
    {
        var bclLimiter = new System.Threading.RateLimiting.ConcurrencyLimiter(new System.Threading.RateLimiting.ConcurrencyLimiterOptions
        {
            PermitLimit = 1,
            QueueLimit = 0
        });

        using var adapter = new KyrolusSous.RabbitMQ.Runtime.RateLimiting.KyrolusResilienceConsumerRateLimiter(bclLimiter);
        adapter.TryAcquire(1).ShouldBeTrue();
        adapter.TryAcquire(1).ShouldBeTrue();

        var mockPartitioned = NSubstitute.Substitute.For<KyrolusSous.Resilience.IKyrolusPartitionedRateLimiter>();
        mockPartitioned.TryAcquire("orders.queue").Returns(true);

        var partitionedAdapter = new KyrolusSous.RabbitMQ.Runtime.RateLimiting.KyrolusPartitionedConsumerRateLimiter(mockPartitioned, "orders.queue");
        partitionedAdapter.TryAcquire(1).ShouldBeTrue();
        await partitionedAdapter.AcquireAsync(1);
    }

    [Fact(DisplayName = "Topology Builder Priority Quorum Streams And Headers Configures Correctly")]
    public void TopologyBuilder_PriorityQuorumStreamsAndHeaders_ConfiguresCorrectly()
    {
        var builder = new KyrolusSous.RabbitMQ.Runtime.Topology.KyrolusRabbitMQTopologyBuilder();
        builder.AddPriorityQueue("vip.queue", maxPriority: 5)
               .AddQuorumQueue("audit.quorum.queue", deliveryLimit: 3)
               .AddStream("telemetry.stream", maxAge: TimeSpan.FromHours(24))
               .BindHeadersQueue("tenant.queue", "headers.exchange", "all", new Dictionary<string, object?> { ["tenant"] = "emea" });

        builder.Queues.Count.ShouldBe(3);
        builder.Queues.ShouldContain(q => q.Name == "vip.queue" && q.Arguments != null && q.Arguments.ContainsKey("x-max-priority"));
        builder.Queues.ShouldContain(q => q.Name == "audit.quorum.queue" && q.Arguments != null && (string)q.Arguments["x-queue-type"]! == "quorum");
        builder.Queues.ShouldContain(q => q.Name == "telemetry.stream" && q.Arguments != null && (string)q.Arguments["x-queue-type"]! == "stream");

        builder.Bindings.Count.ShouldBe(1);
        builder.Bindings[0].QueueName.ShouldBe("tenant.queue");
        builder.Bindings[0].Arguments.ShouldNotBeNull();
        builder.Bindings[0].Arguments!["x-match"].ShouldBe("all");
        builder.Bindings[0].Arguments!["tenant"].ShouldBe("emea");
    }

    [Fact(DisplayName = "Di Registration Ultra Advanced Features Registers All Services")]
    public void DiRegistration_UltraAdvancedFeatures_RegistersAllServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKyrolusRabbitMQ(options =>
        {
            options.UserName = "test-user";
            options.Password = "test-password";
        });
        services.AddKyrolusRabbitMQSaga<TestOrderSaga, KyrolusSous.RabbitMQ.Abstractions.Sagas.KyrolusSagaState>();
        services.AddKyrolusRabbitMQDlqManager();
        services.AddKyrolusRabbitMQUpcasters(r => r.Register(new OrderPlacedV1ToV2Upcaster()));

        var provider = services.BuildServiceProvider();

        provider.GetService<KyrolusSous.RabbitMQ.Abstractions.Sagas.IKyrolusSagaStore<KyrolusSous.RabbitMQ.Abstractions.Sagas.KyrolusSagaState>>().ShouldNotBeNull();
        provider.GetService<TestOrderSaga>().ShouldNotBeNull();
        provider.GetService<KyrolusSous.RabbitMQ.Abstractions.Dlq.IKyrolusDlqManager>().ShouldNotBeNull();
        provider.GetService<KyrolusSous.RabbitMQ.Runtime.Evolution.KyrolusMessageUpcasterRegistry>().ShouldNotBeNull();
    }

    [Fact(DisplayName = "Gzip Compressor Decompression Bomb Throws Invalid Operation Exception")]
    public void GzipCompressor_DecompressionBomb_ThrowsInvalidOperationException()
    {
        // Limit max decompressed bytes to 500 bytes
        var compressor = new KyrolusSous.RabbitMQ.Runtime.Compression.KyrolusGzipMessageCompressor(maxDecompressedBytes: 500);

        // Generate 2000 bytes
        var payload = new byte[2000];
        Array.Fill(payload, (byte)0x41);

        var compressed = compressor.Compress(payload);

        Should.Throw<InvalidOperationException>(() =>
        {
            compressor.Decompress(compressed);
        }).Message.ShouldContain("Decompression bomb protection");
    }

    [Fact(DisplayName = "Upcaster Registry Circular Cycle Throws Invalid Operation Exception")]
    public void UpcasterRegistry_CircularCycle_ThrowsInvalidOperationException()
    {
        var registry = new KyrolusSous.RabbitMQ.Runtime.Evolution.KyrolusMessageUpcasterRegistry();
        registry.Register(new CircularAtoBUpcaster());
        registry.Register(new CircularBtoAUpcaster());

        var objA = new CircularA("Data");

        Should.Throw<InvalidOperationException>(() =>
        {
            registry.Upcast(objA);
        }).Message.ShouldContain("Circular schema upcasting loop detected");
    }

    [Fact(DisplayName = "Saga Coordinator Multiple Compensations Executes In Reverse Lifo Order")]
    public async Task SagaCoordinator_MultipleCompensations_ExecutesInReverseLifoOrder()
    {
        var store = new KyrolusSous.RabbitMQ.Runtime.Sagas.KyrolusInMemorySagaStore<KyrolusSous.RabbitMQ.Abstractions.Sagas.KyrolusSagaState>();
        var coordinator = new KyrolusSous.RabbitMQ.Runtime.Sagas.KyrolusSagaCoordinator<KyrolusSous.RabbitMQ.Abstractions.Sagas.KyrolusSagaState>(store);

        var state = new KyrolusSous.RabbitMQ.Abstractions.Sagas.KyrolusSagaState { CorrelationId = "saga-lifo-1" };
        var executedCompensations = new List<string>();

        await coordinator.ExecuteStepAsync(state, "Step1", () => Task.CompletedTask, () => { executedCompensations.Add("Compensate1"); return Task.CompletedTask; });
        await coordinator.ExecuteStepAsync(state, "Step2", () => Task.CompletedTask, () => { executedCompensations.Add("Compensate2"); return Task.CompletedTask; });
        await coordinator.ExecuteStepAsync(state, "Step3", () => Task.CompletedTask, () => { executedCompensations.Add("Compensate3"); return Task.CompletedTask; });

        await coordinator.CompensateAsync(state);

        // Must be in reverse order: Step 3 -> Step 2 -> Step 1
        executedCompensations.ShouldBe(["Compensate3", "Compensate2", "Compensate1"]);
    }

    [Fact(DisplayName = "Circuit Breaker Half Open Probe Allows Only One Execution At A Time")]
    public void CircuitBreaker_HalfOpenProbe_AllowsOnlyOneExecutionAtATime()
    {
        var breaker = new KyrolusSous.RabbitMQ.Runtime.Resilience.KyrolusConsumerCircuitBreaker(
            consecutiveFailureThreshold: 1,
            breakDuration: TimeSpan.FromMilliseconds(50));

        breaker.ReportFailure();
        breaker.CanExecute().ShouldBeFalse();

        // Wait for break duration to transition to HalfOpen
        Thread.Sleep(70);

        breaker.State.ShouldBe(KyrolusCircuitState.HalfOpen);

        // First execution probe should be permitted
        var probe1 = breaker.CanExecute();
        probe1.ShouldBeTrue();

        // Second concurrent execution before probe finishes must be rejected
        var probe2 = breaker.CanExecute();
        probe2.ShouldBeFalse();

        // After success, circuit closes
        breaker.ReportSuccess();
        breaker.State.ShouldBe(KyrolusCircuitState.Closed);
    }

    [Fact(DisplayName = "Topology Builder Deduplicates Exchanges And Queues Properly")]
    public void TopologyBuilder_DeduplicatesExchangesAndQueues_Properly()
    {
        var builder = new KyrolusSous.RabbitMQ.Runtime.Topology.KyrolusRabbitMQTopologyBuilder();
        builder.AddExchange("events.exchange")
               .AddExchange("events.exchange") // duplicate
               .AddQueue("events.queue")
               .AddQueue("events.queue") // duplicate
               .BindQueue("events.queue", "events.exchange", "order.created")
               .BindQueue("events.queue", "events.exchange", "order.created"); // duplicate

        builder.Exchanges.Count.ShouldBe(1);
        builder.Queues.Count.ShouldBe(1);
        builder.Bindings.Count.ShouldBe(1);
    }

    [Fact(DisplayName = "Aes Message Encryptor Weak Key All Zeroes Throws Argument Exception")]
    public void AesMessageEncryptor_WeakKeyAllZeroes_ThrowsArgumentException()
    {
        var weakKey = new byte[32]; // all zeroes

        Should.Throw<ArgumentException>(() =>
        {
            _ = new KyrolusSous.RabbitMQ.Runtime.Security.KyrolusAesMessageEncryptor(weakKey);
        }).Message.ShouldContain("Weak key detected");
    }

    [Fact(DisplayName = "Aes Message Encryptor Disposed Throws Object Disposed Exception")]
    public void AesMessageEncryptor_Disposed_ThrowsObjectDisposedException()
    {
        var key = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(key);

        var encryptor = new KyrolusSous.RabbitMQ.Runtime.Security.KyrolusAesMessageEncryptor(key);
        encryptor.Dispose();

        Should.Throw<ObjectDisposedException>(() =>
        {
            encryptor.Encrypt([1, 2, 3]);
        });
    }

    [Fact(DisplayName = "Options To String Masks Password")]
    public void Options_ToString_MasksPassword()
    {
        var options = new KyrolusSous.RabbitMQ.Abstractions.Models.KyrolusRabbitMQOptions
        {
            HostName = "prod-rabbit.cluster",
            UserName = "admin",
            Password = "SuperSecretPassword123!"
        };

        var str = options.ToString();
        str.ShouldContain("Password=***");
        str.ShouldNotContain("SuperSecretPassword123!");
    }

    [Fact(DisplayName = "Outbox Store Purge Processed Messages Deletes Older Messages")]
    public async Task OutboxStore_PurgeProcessedMessages_DeletesOlderMessages()
    {
        var store = new KyrolusSous.RabbitMQ.Runtime.Outbox.KyrolusKyrolusInMemoryOutboxStore();
        var msg1 = new KyrolusSous.RabbitMQ.Abstractions.Outbox.KyrolusOutboxMessage
        {
            Id = "msg-1",
            Exchange = "ex",
            RoutingKey = "rk",
            Payload = "test",
            CreatedAt = DateTimeOffset.UtcNow.AddDays(-10),
            ProcessedAt = DateTimeOffset.UtcNow.AddDays(-10)
        };

        var msg2 = new KyrolusSous.RabbitMQ.Abstractions.Outbox.KyrolusOutboxMessage
        {
            Id = "msg-2",
            Exchange = "ex",
            RoutingKey = "rk",
            Payload = "test",
            CreatedAt = DateTimeOffset.UtcNow,
            ProcessedAt = null
        };

        await store.AddAsync(msg1);
        await store.AddAsync(msg2);

        await store.PurgeProcessedMessagesAsync(TimeSpan.FromDays(5));

        var pending = await store.GetPendingMessagesAsync(10);
        pending.Count.ShouldBe(1);
        pending[0].Id.ShouldBe("msg-2");
    }

    [Fact(DisplayName = "Idempotency Store Try Extend Lock Renews Active Lock")]
    public async Task IdempotencyStore_TryExtendLock_RenewsActiveLock()
    {
        var store = new KyrolusSous.RabbitMQ.Runtime.Idempotency.KyrolusInMemoryIdempotencyStore();
        var key = "idempotency-extend-1";

        var acquired = await store.TryAcquireLockAsync(key, TimeSpan.FromSeconds(10));
        acquired.ShouldBeTrue();

        var extended = await store.TryExtendLockAsync(key, TimeSpan.FromSeconds(20));
        extended.ShouldBeTrue();

        var nonExistentExtended = await store.TryExtendLockAsync("non-existent-key", TimeSpan.FromSeconds(20));
        nonExistentExtended.ShouldBeFalse();
    }

    [Fact(DisplayName = "Data Protection Message Encryptor Protects And Unprotects Successfully")]
    public void DataProtectionMessageEncryptor_ProtectsAndUnprotects_Successfully()
    {
        var mockProtector = new TestDataProtector();
        var encryptor = new KyrolusSous.RabbitMQ.Runtime.Security.KyrolusDataProtectionMessageEncryptor(mockProtector);

        var data = Encoding.UTF8.GetBytes("Secret Order #456");
        var protectedData = encryptor.Encrypt(data);

        protectedData.ShouldNotBeNull();
        var decrypted = encryptor.Decrypt(protectedData);

        Encoding.UTF8.GetString(decrypted).ShouldBe("Secret Order #456");
    }

    [Fact(DisplayName = "Compression Adapter Works With Toolkit Compressors Successfully")]
    public void CompressionAdapter_WorksWithToolkitCompressors_Successfully()
    {
        var mockCompressor = new TestMockCompressor();
        var adapter = new KyrolusSous.RabbitMQ.Runtime.Compression.KyrolusCompressionMessageCompressor(mockCompressor);

        adapter.EncodingName.ShouldBe("gzip");

        var payload = Encoding.UTF8.GetBytes("High Volume Payload");
        var compressed = adapter.Compress(payload);
        var decompressed = adapter.Decompress(compressed);

        Encoding.UTF8.GetString(decompressed).ShouldBe("High Volume Payload");
    }

    #endregion
}

public sealed record TestOrderCreatedEvent(int OrderId, decimal Amount);

public sealed class TestOrderCreatedConsumer : IKyrolusRabbitMQConsumer<TestOrderCreatedEvent>
{
    public Task HandleAsync(TestOrderCreatedEvent message, KyrolusRabbitMQConsumeContext context, CancellationToken cancellationToken = default)
    {
        return Task.CompletedTask;
    }
}

public sealed record OrderPlacedV1(int OrderId, string CustomerName);
public sealed record OrderPlacedV2(int OrderId, string CustomerName, string Email);

public sealed class OrderPlacedV1ToV2Upcaster : KyrolusSous.RabbitMQ.Abstractions.Evolution.IKyrolusMessageUpcaster<OrderPlacedV1, OrderPlacedV2>
{
    public OrderPlacedV2 Upcast(OrderPlacedV1 oldMessage)
    {
        return new OrderPlacedV2(oldMessage.OrderId, oldMessage.CustomerName, "unspecified@domain.com");
    }
}

public sealed class TestOrderSaga : KyrolusSous.RabbitMQ.Runtime.Sagas.KyrolusSagaCoordinator<KyrolusSous.RabbitMQ.Abstractions.Sagas.KyrolusSagaState>
{
    public TestOrderSaga(KyrolusSous.RabbitMQ.Abstractions.Sagas.IKyrolusSagaStore<KyrolusSous.RabbitMQ.Abstractions.Sagas.KyrolusSagaState> store)
        : base(store)
    {
    }
}

public sealed record CircularA(string Value);
public sealed record CircularB(string Value);

public sealed class CircularAtoBUpcaster : KyrolusSous.RabbitMQ.Abstractions.Evolution.IKyrolusMessageUpcaster<CircularA, CircularB>
{
    public CircularB Upcast(CircularA oldMessage) => new(oldMessage.Value);
}

public sealed class CircularBtoAUpcaster : KyrolusSous.RabbitMQ.Abstractions.Evolution.IKyrolusMessageUpcaster<CircularB, CircularA>
{
    public CircularA Upcast(CircularB oldMessage) => new(oldMessage.Value);
}

public sealed class TestDataProtector : Microsoft.AspNetCore.DataProtection.IDataProtector
{
    public Microsoft.AspNetCore.DataProtection.IDataProtector CreateProtector(string purpose) => this;

    public byte[] Protect(byte[] plaintext)
    {
        var result = new byte[plaintext.Length];
        for (int i = 0; i < plaintext.Length; i++) result[i] = (byte)(plaintext[i] ^ 0x5A);
        return result;
    }

    public byte[] Unprotect(byte[] protectedData)
    {
        var result = new byte[protectedData.Length];
        for (int i = 0; i < protectedData.Length; i++) result[i] = (byte)(protectedData[i] ^ 0x5A);
        return result;
    }
}

public sealed class TestMockCompressor : KyrolusSous.Compression.IKyrolusCompressor
{
    public KyrolusSous.Compression.KyrolusCompressionAlgorithm Algorithm => KyrolusSous.Compression.KyrolusCompressionAlgorithm.Gzip;

    public byte[] Compress(ReadOnlySpan<byte> data) => data.ToArray();
    public byte[] Decompress(ReadOnlySpan<byte> compressedData) => compressedData.ToArray();

    public Task CompressAsync(Stream source, Stream destination, System.IO.Compression.CompressionLevel level = System.IO.Compression.CompressionLevel.Fastest, CancellationToken cancellationToken = default)
        => source.CopyToAsync(destination, cancellationToken);

    public Task DecompressAsync(Stream source, Stream destination, CancellationToken cancellationToken = default)
        => source.CopyToAsync(destination, cancellationToken);

    public Stream CreateCompressionStream(Stream outputStream, System.IO.Compression.CompressionLevel level = System.IO.Compression.CompressionLevel.Fastest, bool leaveOpen = false)
        => outputStream;

    public Stream CreateDecompressionStream(Stream inputStream, bool leaveOpen = false)
        => inputStream;
}
