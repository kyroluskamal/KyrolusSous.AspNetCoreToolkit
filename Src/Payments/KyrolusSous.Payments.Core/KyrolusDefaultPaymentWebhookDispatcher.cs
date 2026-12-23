using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusDefaultPaymentWebhookDispatcher(HttpClient? httpClient = null) : IKyrolusPaymentWebhookDispatcher
{
    private readonly ConcurrentDictionary<string, KyrolusWebhookDispatchSubscription> _subscriptions = new();

    public void RegisterSubscription(KyrolusWebhookDispatchSubscription subscription)
    {
        if (!KyrolusPaymentSecurityHelper.IsSafeExternalHttpsUrl(subscription.DestinationUrl, out _))
        {
            throw new ArgumentException("DestinationUrl must be a valid external HTTPS URL.", nameof(subscription));
        }

        _subscriptions[subscription.SubscriptionId] = subscription;
    }

    public async Task<IReadOnlyList<KyrolusWebhookDeliveryAttemptResult>> DispatchEventAsync(
        string eventType,
        string payloadJson,
        CancellationToken cancellationToken = default)
    {
        var matching = _subscriptions.Values.Where(s =>
            s.SubscribedEventTypes.Contains("*", StringComparer.OrdinalIgnoreCase) ||
            s.SubscribedEventTypes.Contains(eventType, StringComparer.OrdinalIgnoreCase)).ToList();

        var results = new List<KyrolusWebhookDeliveryAttemptResult>();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();

        foreach (var sub in matching)
        {
            if (!KyrolusPaymentSecurityHelper.IsSafeExternalHttpsUrl(sub.DestinationUrl, out var safeUri) || safeUri is null)
            {
                results.Add(new KyrolusWebhookDeliveryAttemptResult
                {
                    SubscriptionId = sub.SubscriptionId,
                    DestinationUrl = sub.DestinationUrl,
                    Succeeded = false,
                    HttpStatusCode = 0,
                    ErrorMessage = "Blocked unsafe webhook destination URL."
                });
                continue;
            }

            var signingInput = $"{timestamp}.{eventType}.{payloadJson}";
            var hmac = ComputeHmacSignature(signingInput, sub.SecretKey);

            if (httpClient is not null)
            {
                try
                {
                    using var content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                    content.Headers.Add("X-Kyrolus-Signature", hmac);
                    content.Headers.Add("X-Kyrolus-Timestamp", timestamp);
                    content.Headers.Add("X-Kyrolus-Event", eventType);

                    var resp = await httpClient.PostAsync(safeUri, content, cancellationToken).ConfigureAwait(false);
                    results.Add(new KyrolusWebhookDeliveryAttemptResult
                    {
                        SubscriptionId = sub.SubscriptionId,
                        DestinationUrl = sub.DestinationUrl,
                        Succeeded = resp.IsSuccessStatusCode,
                        HttpStatusCode = (int)resp.StatusCode
                    });
                }
                catch (Exception)
                {
                    results.Add(new KyrolusWebhookDeliveryAttemptResult
                    {
                        SubscriptionId = sub.SubscriptionId,
                        DestinationUrl = sub.DestinationUrl,
                        Succeeded = false,
                        HttpStatusCode = 0,
                        ErrorMessage = "Webhook delivery failed."
                    });
                }
            }
            else
            {
                // Fail closed when no HttpClient is registered.
                results.Add(new KyrolusWebhookDeliveryAttemptResult
                {
                    SubscriptionId = sub.SubscriptionId,
                    DestinationUrl = sub.DestinationUrl,
                    Succeeded = false,
                    HttpStatusCode = 0,
                    ErrorMessage = "No HttpClient configured for outbound webhook delivery."
                });
            }
        }

        return results.AsReadOnly();
    }

    public static string ComputeHmacSignature(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyHmacSignature(string payload, string secret, string providedHexSignature)
    {
        if (string.IsNullOrWhiteSpace(payload) || string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(providedHexSignature))
        {
            return false;
        }

        var expectedHex = ComputeHmacSignature(payload, secret);
        var expectedBytes = Encoding.UTF8.GetBytes(expectedHex);
        var providedBytes = Encoding.UTF8.GetBytes(providedHexSignature.Trim().ToLowerInvariant());

        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }
}
