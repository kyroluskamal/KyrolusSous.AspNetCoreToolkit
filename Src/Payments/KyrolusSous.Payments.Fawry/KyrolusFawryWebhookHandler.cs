using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KyrolusSous.Payments.Abstractions;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Payments.Fawry;

public sealed class KyrolusFawryWebhookHandler(IOptions<KyrolusFawryOptions> options) : IKyrolusWebhookHandler
{
    public string ProviderName => "Fawry";
    private readonly KyrolusFawryOptions _options = options.Value;

    // Same "SHA256(data + SecurityKey)" scheme KyrolusFawryPaymentProvider.ComputeSignature already
    // uses for outbound requests. Field order per Fawry's V2 notification spec; verify against
    // current Fawry docs if notifications stop matching.
    public Task<bool> ValidateSignatureAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.SecurityKey)) return Task.FromResult(false);

        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;

            var providedSignature = root.TryGetProperty("signature", out var sigProp) && sigProp.ValueKind == JsonValueKind.String
                ? sigProp.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(providedSignature)) return Task.FromResult(false);

            // Require all 6 signed fields to be present so omitted fields cannot trigger boundary shifting.
            string[] required = ["referenceNumber", "merchantRefNumber", "paymentAmount", "orderAmount", "orderStatus", "paymentMethod"];
            var values = new string[required.Length];
            for (var idx = 0; idx < required.Length; idx++)
            {
                if (!root.TryGetProperty(required[idx], out var p)
                    || p.ValueKind is JsonValueKind.Null or JsonValueKind.Object or JsonValueKind.Array)
                {
                    return Task.FromResult(false);
                }

                values[idx] = p.ValueKind == JsonValueKind.String ? p.GetString() ?? string.Empty : p.GetRawText();
                if (string.IsNullOrEmpty(values[idx]))
                    return Task.FromResult(false);
            }

            var rawData = string.Concat(values);
            using var sha256 = SHA256.Create();
            var computedHex = Convert.ToHexStringLower(sha256.ComputeHash(Encoding.UTF8.GetBytes(rawData + _options.SecurityKey)));

            return Task.FromResult(CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(computedHex),
                Encoding.UTF8.GetBytes(providedSignature.Trim().ToLowerInvariant())));
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public Task<KyrolusWebhookEvent?> ParseEventAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            var refNumber = root.TryGetProperty("referenceNumber", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            var statusStr = root.TryGetProperty("orderStatus", out var os) && os.ValueKind == JsonValueKind.String ? os.GetString() : null;

            if (string.IsNullOrWhiteSpace(refNumber) || string.IsNullOrWhiteSpace(statusStr))
                return Task.FromResult<KyrolusWebhookEvent?>(null);

            decimal? amount = null;
            if (root.TryGetProperty("paymentAmount", out var pa))
            {
                if (pa.ValueKind == JsonValueKind.Number && pa.TryGetDecimal(out var d)) amount = d;
                else if (pa.ValueKind == JsonValueKind.String && decimal.TryParse(pa.GetString(), out var ds)) amount = ds;
            }

            var status = statusStr.ToUpperInvariant() switch
            {
                "PAID" => KyrolusPaymentStatus.Succeeded,
                "REFUNDED" => KyrolusPaymentStatus.Refunded,
                "CANCELED" or "CANCELLED" or "EXPIRED" => KyrolusPaymentStatus.Cancelled,
                "FAILED" => KyrolusPaymentStatus.Failed,
                _ => KyrolusPaymentStatus.Pending
            };

            // Only expose the authenticated fields in RawPayload (do not forward unverified extra JSON properties).
            var verifiedRaw = JsonSerializer.Serialize(new
            {
                referenceNumber = refNumber,
                merchantRefNumber = root.TryGetProperty("merchantRefNumber", out var m) ? m.ToString() : null,
                paymentAmount = amount,
                orderAmount = root.TryGetProperty("orderAmount", out var oa) ? oa.ToString() : null,
                orderStatus = statusStr,
                paymentMethod = root.TryGetProperty("paymentMethod", out var pm) ? pm.ToString() : null
            });

            var timestampUtc = DateTimeOffset.MinValue;
            if (root.TryGetProperty("paymentTime", out var pt))
            {
                if (pt.ValueKind == JsonValueKind.Number && pt.TryGetInt64(out var ms))
                    timestampUtc = DateTimeOffset.FromUnixTimeMilliseconds(ms);
                else if (pt.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(pt.GetString(), out var parsedTs))
                    timestampUtc = parsedTs.ToUniversalTime();
            }

            return Task.FromResult<KyrolusWebhookEvent?>(new KyrolusWebhookEvent
            {
                EventId = $"{refNumber}:{statusStr}",
                EventType = statusStr,
                ProviderName = "Fawry",
                TransactionId = refNumber,
                PaymentStatus = status,
                Amount = amount,
                TimestampUtc = timestampUtc,
                RawPayload = verifiedRaw
            });
        }
        catch
        {
            return Task.FromResult<KyrolusWebhookEvent?>(null);
        }
    }
}
