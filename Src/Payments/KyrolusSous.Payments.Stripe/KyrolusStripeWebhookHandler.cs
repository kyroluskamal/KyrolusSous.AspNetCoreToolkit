using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KyrolusSous.Payments.Abstractions;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Payments.Stripe;

public sealed class KyrolusStripeWebhookHandler(IOptions<KyrolusStripeOptions> options) : IKyrolusWebhookHandler
{
    public string ProviderName => "Stripe";
    private readonly KyrolusStripeOptions _options = options.Value;

    public Task<bool> ValidateSignatureAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.WebhookSecret) || payload is null || headers is null)
        {
            return Task.FromResult(false);
        }

        if (!headers.TryGetValue("Stripe-Signature", out var signatureHeader) &&
            !headers.TryGetValue("stripe-signature", out signatureHeader))
        {
            return Task.FromResult(false);
        }

        if (string.IsNullOrWhiteSpace(signatureHeader))
        {
            return Task.FromResult(false);
        }

        try
        {
            var items = signatureHeader.Split(',');
            string? timestamp = null;
            List<string>? signatures = null;
            foreach (var item in items)
            {
                var parts = item.Trim().Split('=', 2);
                if (parts.Length == 2)
                {
                    if (parts[0] == "t") timestamp = parts[1].Trim();
                    else if (parts[0] == "v1" && !string.IsNullOrWhiteSpace(parts[1]))
                    {
                        signatures ??= [];
                        signatures.Add(parts[1].Trim());
                    }
                }
            }

            if (timestamp is null || signatures is null || signatures.Count == 0)
            {
                return Task.FromResult(false);
            }

            if (!long.TryParse(timestamp, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSeconds))
            {
                return Task.FromResult(false);
            }

            if (_options.WebhookTolerance > TimeSpan.Zero)
            {
                var eventTime = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
                var drift = (DateTimeOffset.UtcNow - eventTime).Duration();
                if (drift > _options.WebhookTolerance)
                {
                    return Task.FromResult(false);
                }
            }

            var signedPayload = $"{timestamp}.{payload}";
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_options.WebhookSecret));
            var computedHashBytes = Encoding.UTF8.GetBytes(
                Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(signedPayload))));

            foreach (var sig in signatures)
            {
                var sigBytes = Encoding.UTF8.GetBytes(sig.ToLowerInvariant());
                if (sigBytes.Length == computedHashBytes.Length &&
                    CryptographicOperations.FixedTimeEquals(computedHashBytes, sigBytes))
                {
                    return Task.FromResult(true);
                }
            }

            return Task.FromResult(false);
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
            var eventId = root.GetProperty("id").GetString() ?? Guid.NewGuid().ToString("N");
            var eventType = root.GetProperty("type").GetString() ?? "unknown";

            string? txId = null;
            KyrolusPaymentStatus? status = null;

            if (root.TryGetProperty("data", out var data) && data.TryGetProperty("object", out var obj))
            {
                if (obj.TryGetProperty("id", out var idProp)) txId = idProp.GetString();
                if (eventType.Contains("succeeded", StringComparison.OrdinalIgnoreCase)) status = KyrolusPaymentStatus.Succeeded;
                else if (eventType.Contains("failed", StringComparison.OrdinalIgnoreCase)) status = KyrolusPaymentStatus.Failed;
            }

            return Task.FromResult<KyrolusWebhookEvent?>(new KyrolusWebhookEvent
            {
                EventId = eventId,
                EventType = eventType,
                ProviderName = "Stripe",
                TransactionId = txId,
                PaymentStatus = status,
                RawPayload = payload
            });
        }
        catch
        {
            return Task.FromResult<KyrolusWebhookEvent?>(null);
        }
    }
}
