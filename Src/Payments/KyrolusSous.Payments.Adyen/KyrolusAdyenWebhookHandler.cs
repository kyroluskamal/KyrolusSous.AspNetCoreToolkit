using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KyrolusSous.Payments.Abstractions;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Payments.Adyen;

public sealed class KyrolusAdyenWebhookHandler(IOptions<KyrolusAdyenOptions> options) : IKyrolusWebhookHandler
{
    public string ProviderName => "Adyen";
    private readonly KyrolusAdyenOptions _options = options.Value;

    public Task<bool> ValidateSignatureAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.HmacKey)) return Task.FromResult(false);

        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (!doc.RootElement.TryGetProperty("notificationItems", out var items)
                || items.ValueKind != JsonValueKind.Array
                || items.GetArrayLength() == 0)
            {
                return Task.FromResult(false);
            }

            var keyBytes = Convert.FromHexString(_options.HmacKey);
            using var hmac = new HMACSHA256(keyBytes);

            // Verify EVERY item in notificationItems so unsigned items cannot be smuggled in RawPayload.
            foreach (var entry in items.EnumerateArray())
            {
                if (!entry.TryGetProperty("NotificationRequestItem", out var item))
                    return Task.FromResult(false);

                if (!item.TryGetProperty("additionalData", out var additionalData) ||
                    !additionalData.TryGetProperty("hmacSignature", out var sigProp) ||
                    sigProp.ValueKind != JsonValueKind.String)
                {
                    return Task.FromResult(false);
                }

                var providedSignature = sigProp.GetString();
                if (string.IsNullOrWhiteSpace(providedSignature))
                    return Task.FromResult(false);

                var merchantAccount = GetString(item, "merchantAccountCode");
                if (!string.IsNullOrWhiteSpace(_options.MerchantAccount)
                    && !string.Equals(merchantAccount, _options.MerchantAccount, StringComparison.Ordinal))
                {
                    return Task.FromResult(false);
                }

                if (!item.TryGetProperty("amount", out var amount) || amount.ValueKind != JsonValueKind.Object)
                    return Task.FromResult(false);

                // Adyen's documented HMAC escaping: escape '\' -> '\\' and ':' -> '\:' before joining with ':'.
                var signingString = string.Join(':',
                    EscapeAdyenField(GetString(item, "pspReference")),
                    EscapeAdyenField(GetString(item, "originalReference")),
                    EscapeAdyenField(merchantAccount),
                    EscapeAdyenField(GetString(item, "merchantReference")),
                    EscapeAdyenField(GetString(amount, "value")),
                    EscapeAdyenField(GetString(amount, "currency")),
                    EscapeAdyenField(GetString(item, "eventCode")),
                    EscapeAdyenField(GetString(item, "success")));

                var computedSignature = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(signingString)));
                if (!KyrolusPaymentSecurityHelper.FixedTimeEqualsString(computedSignature, providedSignature))
                {
                    return Task.FromResult(false);
                }
            }

            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    private static string EscapeAdyenField(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(":", "\\:", StringComparison.Ordinal);

    private static string GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop)
            ? (prop.ValueKind == JsonValueKind.String ? prop.GetString() ?? string.Empty : prop.GetRawText())
            : string.Empty;

    public Task<KyrolusWebhookEvent?> ParseEventAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (!root.TryGetProperty("notificationItems", out var items)
                || items.ValueKind != JsonValueKind.Array
                || items.GetArrayLength() == 0)
            {
                return Task.FromResult<KyrolusWebhookEvent?>(null);
            }

            var first = items.EnumerateArray().First();
            var item = first.GetProperty("NotificationRequestItem");

            var eventCode = item.GetProperty("eventCode").GetString() ?? string.Empty;
            var success = string.Equals(GetString(item, "success"), "true", StringComparison.OrdinalIgnoreCase);
            var pspRef = item.TryGetProperty("pspReference", out var pspProp) ? pspProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(pspRef))
                return Task.FromResult<KyrolusWebhookEvent?>(null);

            var timestampUtc = DateTimeOffset.MinValue;
            if (item.TryGetProperty("eventDate", out var dateProp)
                && dateProp.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(dateProp.GetString(), out var parsedDate))
            {
                timestampUtc = parsedDate.ToUniversalTime();
            }

            decimal? amount = null;
            string? currency = null;
            if (item.TryGetProperty("amount", out var amtObj) && amtObj.ValueKind == JsonValueKind.Object)
            {
                currency = amtObj.TryGetProperty("currency", out var cProp) ? cProp.GetString() : null;
                if (amtObj.TryGetProperty("value", out var vProp) && vProp.TryGetInt64(out var minor) && !string.IsNullOrWhiteSpace(currency))
                {
                    amount = KyrolusCurrencyHelper.FromSmallestUnit(minor, currency);
                }
            }

            KyrolusPaymentStatus? status = eventCode.ToUpperInvariant() switch
            {
                "AUTHORISATION" or "CAPTURE" => success ? KyrolusPaymentStatus.Succeeded : KyrolusPaymentStatus.Failed,
                "REFUND" or "CANCEL_OR_REFUND" => success ? KyrolusPaymentStatus.Refunded : KyrolusPaymentStatus.Failed,
                "CANCELLATION" or "OFFER_CLOSED" or "EXPIRE" => success ? KyrolusPaymentStatus.Cancelled : KyrolusPaymentStatus.Pending,
                "CHARGEBACK" => KyrolusPaymentStatus.Failed,
                _ => null
            };

            return Task.FromResult<KyrolusWebhookEvent?>(new KyrolusWebhookEvent
            {
                EventId = $"{pspRef}:{eventCode}",
                EventType = eventCode,
                ProviderName = "Adyen",
                TransactionId = pspRef,
                PaymentStatus = status,
                Amount = amount,
                Currency = currency,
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
