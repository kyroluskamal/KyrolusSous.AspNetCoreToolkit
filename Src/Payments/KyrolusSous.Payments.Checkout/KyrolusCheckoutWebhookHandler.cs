using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KyrolusSous.Payments.Abstractions;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Payments.Checkout;

public sealed class KyrolusCheckoutWebhookHandler(IOptions<KyrolusCheckoutOptions> options) : IKyrolusWebhookHandler
{
    public string ProviderName => "Checkout";
    private readonly KyrolusCheckoutOptions _options = options.Value;

    public Task<bool> ValidateSignatureAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.WebhookSecret)) return Task.FromResult(false);
        if (!TryGetHeader(headers, "cko-signature", out var providedSignature) || string.IsNullOrWhiteSpace(providedSignature))
        {
            return Task.FromResult(false);
        }

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_options.WebhookSecret));
        var computedHex = Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));

        return Task.FromResult(CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(computedHex),
            Encoding.UTF8.GetBytes(providedSignature.Trim().ToLowerInvariant())));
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
            var id = root.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
            var type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(type))
                return Task.FromResult<KyrolusWebhookEvent?>(null);

            var timestampUtc = DateTimeOffset.MinValue;
            if (root.TryGetProperty("created_on", out var createdProp)
                && createdProp.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(createdProp.GetString(), out var parsedTs))
            {
                timestampUtc = parsedTs.ToUniversalTime();
            }

            KyrolusPaymentStatus? status = type.ToLowerInvariant() switch
            {
                "payment_captured" or "payment_paid" => KyrolusPaymentStatus.Succeeded,
                "payment_approved" => KyrolusPaymentStatus.Pending,
                "payment_declined" or "payment_capture_declined" or "payment_expired" => KyrolusPaymentStatus.Failed,
                "payment_voided" or "payment_canceled" => KyrolusPaymentStatus.Cancelled,
                "payment_refunded" => KyrolusPaymentStatus.Refunded,
                _ => null
            };

            string? transactionId = null;
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                transactionId = data.TryGetProperty("id", out var tid) && tid.ValueKind == JsonValueKind.String ? tid.GetString() : null;
            }

            return Task.FromResult<KyrolusWebhookEvent?>(new KyrolusWebhookEvent
            {
                EventId = id,
                EventType = type,
                ProviderName = "Checkout",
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
