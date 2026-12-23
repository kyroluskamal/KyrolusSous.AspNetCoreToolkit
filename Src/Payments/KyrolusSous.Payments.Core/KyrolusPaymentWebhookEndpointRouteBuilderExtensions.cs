using KyrolusSous.Mediator.Abstractions.Interfaces;
using KyrolusSous.Payments.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KyrolusSous.Payments.Core;

public static class KyrolusPaymentWebhookEndpointRouteBuilderExtensions
{
    private const int DefaultMaxWebhookBodyBytes = 1024 * 1024; // 1 MiB
    private static readonly HashSet<string> AllowedQueryParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "hmac" // Paymob sends HMAC signature as query parameter
    };

    public static IEndpointRouteBuilder MapKyrolusPaymentWebhooks(
        this IEndpointRouteBuilder endpoints,
        string pattern = "/api/payments/webhooks/{provider}")
    {
        endpoints.MapPost(pattern, async (
            string provider,
            HttpRequest request,
            IKyrolusPaymentFactory paymentFactory,
            IServiceProvider serviceProvider,
            ILoggerFactory loggerFactory) =>
        {
            var logger = loggerFactory.CreateLogger("KyrolusSous.Payments.Webhooks");
            var handler = paymentFactory.GetWebhookHandler(provider);
            if (handler is null)
            {
                logger.LogWarning("No webhook handler registered for provider: {Provider}", provider);
                return Results.NotFound(new { error = $"Provider '{provider}' webhook handler not found." });
            }

            if (request.ContentLength is > DefaultMaxWebhookBodyBytes)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            var payload = await ReadBoundedBodyAsync(request.Body, DefaultMaxWebhookBodyBytes, request.HttpContext.RequestAborted).ConfigureAwait(false);
            if (payload is null)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            var headers = request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);

            // Allowlist query-string signature params (e.g. Paymob's 'hmac') instead of merging all
            // query keys into headers, preventing header credentials like Authorization from URLs.
            foreach (var q in request.Query)
            {
                if (AllowedQueryParameters.Contains(q.Key))
                {
                    headers.TryAdd(q.Key, q.Value.ToString());
                }
            }

            var isValid = await handler.ValidateSignatureAsync(payload, headers, request.HttpContext.RequestAborted).ConfigureAwait(false);
            if (!isValid)
            {
                logger.LogWarning("Invalid webhook signature for provider: {Provider}", handler.ProviderName);
                return Results.BadRequest(new { error = "Invalid webhook signature." });
            }

            var webhookEvent = await handler.ParseEventAsync(payload, headers, request.HttpContext.RequestAborted).ConfigureAwait(false);
            if (webhookEvent is null)
            {
                return Results.BadRequest(new { error = "Unable to parse webhook payload." });
            }

            var canonicalProvider = handler.ProviderName;
            var replayProtector = serviceProvider.GetService<IKyrolusWebhookReplayProtector>();
            if (replayProtector is not null)
            {
                var scopedEventId = $"{canonicalProvider}:{webhookEvent.EventId}";
                var firstSeen = await replayProtector.ValidateAndRecordWebhookAsync(
                    scopedEventId, webhookEvent.TimestampUtc, cancellationToken: request.HttpContext.RequestAborted).ConfigureAwait(false);
                if (!firstSeen)
                {
                    logger.LogWarning("Rejected replayed/duplicate webhook event {EventId} for provider: {Provider}", webhookEvent.EventId, canonicalProvider);
                    return Results.Conflict(new { error = "Duplicate or replayed webhook event." });
                }
            }

            // 1. Dispatch to generic IKyrolusPaymentEventHandler<T>
            var eventType = webhookEvent.GetType();
            var handlerType = typeof(IKyrolusPaymentEventHandler<>).MakeGenericType(eventType);
            var eventHandlers = serviceProvider.GetServices(handlerType);

            foreach (var eh in eventHandlers)
            {
                if (eh is not null)
                {
                    var handleMethod = handlerType.GetMethod(nameof(IKyrolusPaymentEventHandler<KyrolusWebhookEvent>.HandleAsync));
                    if (handleMethod is not null)
                    {
                        var task = (Task)handleMethod.Invoke(eh, [webhookEvent, request.HttpContext.RequestAborted])!;
                        await task.ConfigureAwait(false);
                    }
                }
            }

            // 2. Publish to IKyrolusMediator if registered in DI
            var mediator = serviceProvider.GetService<IKyrolusMediator>();
            if (mediator is not null)
            {
                if (webhookEvent.PaymentStatus == KyrolusPaymentStatus.Succeeded
                    && !string.IsNullOrWhiteSpace(webhookEvent.TransactionId))
                {
                    await mediator.PublishAsync(new KyrolusPaymentSucceededNotification(
                        canonicalProvider,
                        webhookEvent.TransactionId,
                        webhookEvent.Amount ?? 0m,
                        webhookEvent.Currency ?? string.Empty,
                        OrderId: null,
                        CustomerId: null,
                        TimestampUtc: webhookEvent.TimestampUtc), request.HttpContext.RequestAborted).ConfigureAwait(false);
                }
                else if (webhookEvent.PaymentStatus == KyrolusPaymentStatus.Failed
                    && !string.IsNullOrWhiteSpace(webhookEvent.TransactionId))
                {
                    await mediator.PublishAsync(new KyrolusPaymentFailedNotification(
                        canonicalProvider,
                        webhookEvent.TransactionId,
                        "Payment failed",
                        webhookEvent.Amount,
                        webhookEvent.Currency,
                        OrderId: null,
                        TimestampUtc: webhookEvent.TimestampUtc), request.HttpContext.RequestAborted).ConfigureAwait(false);
                }
                else if (webhookEvent.PaymentStatus == KyrolusPaymentStatus.Refunded
                    && !string.IsNullOrWhiteSpace(webhookEvent.TransactionId))
                {
                    await mediator.PublishAsync(new KyrolusPaymentRefundedNotification(
                        canonicalProvider,
                        webhookEvent.EventId,
                        webhookEvent.TransactionId,
                        webhookEvent.Amount ?? 0m,
                        webhookEvent.Currency ?? string.Empty,
                        TimestampUtc: webhookEvent.TimestampUtc), request.HttpContext.RequestAborted).ConfigureAwait(false);
                }
            }

            return Results.Ok(new { received = true, eventId = webhookEvent.EventId, eventType = webhookEvent.EventType });
        })
        .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(DefaultMaxWebhookBodyBytes))
        .WithTags("Payments")
        .WithName("KyrolusPaymentWebhookEndpoint");

        return endpoints;
    }

    private static async Task<string?> ReadBoundedBodyAsync(Stream body, int maxBytes, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                return null;
            }
            ms.Write(buffer, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }
}
