using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KyrolusSous.Payments.Abstractions;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Payments.Tap;

public sealed class KyrolusTapWebhookHandler(IOptions<KyrolusTapOptions> options) : IKyrolusWebhookHandler
{
    public string ProviderName => "Tap";
    private readonly KyrolusTapOptions _options = options.Value;

    // Tap signs webhooks with a "hashstring" header. Verified here as HMAC-SHA256 of the raw body
    // using the account's secret key; confirm the exact field/header convention against Tap's
    // current docs if a genuinely-signed notification is ever rejected.
    public Task<bool> ValidateSignatureAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.SecretKey)) return Task.FromResult(false);
        if (!TryGetHeader(headers, "hashstring", out var providedHash) || string.IsNullOrWhiteSpace(providedHash))
        {
            return Task.FromResult(false);
        }

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_options.SecretKey));
        var computedHex = Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));

        return Task.FromResult(CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(computedHex),
            Encoding.UTF8.GetBytes(providedHash.Trim().ToLowerInvariant())));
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
            var id = root.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String ? idProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(id))
                return Task.FromResult<KyrolusWebhookEvent?>(null);

            var statusStr = root.TryGetProperty("status", out var sProp) && sProp.ValueKind == JsonValueKind.String ? sProp.GetString() : null;

            var timestampUtc = DateTimeOffset.MinValue;
            if (root.TryGetProperty("transaction", out var tx)
                && tx.ValueKind == JsonValueKind.Object
                && tx.TryGetProperty("created", out var createdProp)
                && createdProp.ValueKind == JsonValueKind.String
                && long.TryParse(createdProp.GetString(), out var ms))
            {
                timestampUtc = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            }

            var status = statusStr?.ToUpperInvariant() switch
            {
                "CAPTURED" => KyrolusPaymentStatus.Succeeded,
                "FAILED" or "DECLINED" or "RESTRICTED" => KyrolusPaymentStatus.Failed,
                "CANCELLED" or "VOID" or "ABANDONED" or "TIMEDOUT" => KyrolusPaymentStatus.Cancelled,
                _ => KyrolusPaymentStatus.Pending
            };

            return Task.FromResult<KyrolusWebhookEvent?>(new KyrolusWebhookEvent
            {
                EventId = $"{id}:{statusStr ?? "updated"}",
                EventType = statusStr ?? "charge.updated",
                ProviderName = "Tap",
                TransactionId = id,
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
