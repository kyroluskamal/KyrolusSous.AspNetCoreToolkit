using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KyrolusSous.Payments.Abstractions;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Payments.Square;

public sealed class KyrolusSquareWebhookHandler(IOptions<KyrolusSquareOptions> options) : IKyrolusWebhookHandler
{
    public string ProviderName => "Square";
    private readonly KyrolusSquareOptions _options = options.Value;

    public Task<bool> ValidateSignatureAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(payload)
            || string.IsNullOrWhiteSpace(_options.WebhookSignatureKey)
            || string.IsNullOrWhiteSpace(_options.WebhookNotificationUrl))
        {
            return Task.FromResult(false);
        }

        if (!TryGetHeader(headers, "x-square-hmacsha256-signature", out var providedSignature)
            || string.IsNullOrWhiteSpace(providedSignature))
        {
            return Task.FromResult(false);
        }

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_options.WebhookSignatureKey));
        var computed = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(_options.WebhookNotificationUrl + payload)));

        return Task.FromResult(KyrolusPaymentSecurityHelper.FixedTimeEqualsString(computed, providedSignature.Trim()));
    }

    private static bool TryGetHeader(IDictionary<string, string> headers, string name, out string value)
    {
        foreach (var kvp in headers)
        {
            if (string.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = kvp.Value;
                return true;
            }
        }
        value = string.Empty;
        return false;
    }

    public Task<KyrolusWebhookEvent?> ParseEventAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;

            var eventId = root.TryGetProperty("event_id", out var e) ? e.GetString() : null;
            if (string.IsNullOrWhiteSpace(eventId))
                return Task.FromResult<KyrolusWebhookEvent?>(null);

            var eventType = root.TryGetProperty("type", out var t) ? t.GetString() : "payment.updated";

            var timestampUtc = DateTimeOffset.MinValue;
            if (root.TryGetProperty("created_at", out var createdProp)
                && createdProp.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(createdProp.GetString(), out var parsedTs))
            {
                timestampUtc = parsedTs.ToUniversalTime();
            }

            if (_options.WebhookTolerance > TimeSpan.Zero
                && timestampUtc != DateTimeOffset.MinValue
                && !KyrolusPaymentSecurityHelper.IsTimestampFresh(timestampUtc, _options.WebhookTolerance))
            {
                return Task.FromResult<KyrolusWebhookEvent?>(null);
            }

            string? transactionId = null;
            string? statusStr = null;
            if (root.TryGetProperty("data", out var data) &&
                data.TryGetProperty("object", out var obj) &&
                obj.TryGetProperty("payment", out var payment))
            {
                transactionId = payment.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                statusStr = payment.TryGetProperty("status", out var sProp) ? sProp.GetString() : null;
            }

            var status = statusStr switch
            {
                "COMPLETED" => KyrolusPaymentStatus.Succeeded,
                "CANCELED" => KyrolusPaymentStatus.Cancelled,
                "FAILED" => KyrolusPaymentStatus.Failed,
                _ => KyrolusPaymentStatus.Pending
            };

            return Task.FromResult<KyrolusWebhookEvent?>(new KyrolusWebhookEvent
            {
                EventId = eventId,
                EventType = eventType ?? "payment.updated",
                ProviderName = "Square",
                TransactionId = transactionId,
                PaymentStatus = status,
                TimestampUtc = timestampUtc,
                RawPayload = payload
            });
        }
        catch
        {
            return Task.FromResult<KyrolusWebhookEvent?>(null);
        }
    }
}
