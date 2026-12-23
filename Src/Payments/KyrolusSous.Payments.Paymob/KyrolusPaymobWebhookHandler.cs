using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KyrolusSous.Payments.Abstractions;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Payments.Paymob;

public sealed class KyrolusPaymobWebhookHandler(IOptions<KyrolusPaymobOptions> options) : IKyrolusWebhookHandler
{
    public string ProviderName => "Paymob";
    private readonly KyrolusPaymobOptions _options = options.Value;

    public Task<bool> ValidateSignatureAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.HmacSecret)) return Task.FromResult(false);
        if (!TryGetHeader(headers, "hmac", out var providedHmac) || string.IsNullOrWhiteSpace(providedHmac))
        {
            return Task.FromResult(false);
        }

        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            var obj = root.TryGetProperty("obj", out var o) ? o : root;

            if (obj.ValueKind != JsonValueKind.Object) return Task.FromResult(false);
            if (!obj.TryGetProperty("source_data", out var sourceData) || sourceData.ValueKind != JsonValueKind.Object) return Task.FromResult(false);
            if (!obj.TryGetProperty("order", out var order) || order.ValueKind != JsonValueKind.Object) return Task.FromResult(false);

            // Require all 20 documented fields with strict JSON types to prevent boundary shifting.
            if (!TryGetHmacNumber(obj, "amount_cents", out var amountCents)
                || !TryGetHmacString(obj, "created_at", out var createdAt)
                || !TryGetHmacString(obj, "currency", out var currency)
                || !TryGetHmacBool(obj, "error_occured", out var errorOccured)
                || !TryGetHmacBool(obj, "has_parent_transaction", out var hasParentTx)
                || !TryGetHmacNumber(obj, "id", out var id)
                || !TryGetHmacNumber(obj, "integration_id", out var integrationId)
                || !TryGetHmacBool(obj, "is_3d_secure", out var is3ds)
                || !TryGetHmacBool(obj, "is_auction", out var isAuction)
                || !TryGetHmacBool(obj, "is_capture", out var isCapture)
                || !TryGetHmacBool(obj, "is_refunded", out var isRefunded)
                || !TryGetHmacBool(obj, "is_standalone_payment", out var isStandalone)
                || !TryGetHmacBool(obj, "is_voided", out var isVoided)
                || !TryGetHmacNumber(order, "id", out var orderId)
                || !TryGetHmacNumber(obj, "owner", out var owner)
                || !TryGetHmacBool(obj, "pending", out var pending)
                || !TryGetHmacString(sourceData, "pan", out var pan)
                || !TryGetHmacString(sourceData, "sub_type", out var subType)
                || !TryGetHmacString(sourceData, "type", out var sdType)
                || !TryGetHmacBool(obj, "success", out var success))
            {
                return Task.FromResult(false);
            }

            if (_options.IntegrationId > 0 && integrationId != _options.IntegrationId.ToString())
            {
                return Task.FromResult(false);
            }

            var concatenated = string.Concat(
                amountCents, createdAt, currency, errorOccured, hasParentTx,
                id, integrationId, is3ds, isAuction, isCapture,
                isRefunded, isStandalone, isVoided, orderId, owner,
                pending, pan, subType, sdType, success);

            using var hmac = new HMACSHA512(Encoding.UTF8.GetBytes(_options.HmacSecret));
            var computedHex = Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(concatenated)));

            return Task.FromResult(CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(computedHex),
                Encoding.UTF8.GetBytes(providedHmac.Trim().ToLowerInvariant())));
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    private static bool TryGetHmacBool(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(propertyName, out var prop)) return false;
        if (prop.ValueKind == JsonValueKind.True) { value = "true"; return true; }
        if (prop.ValueKind == JsonValueKind.False) { value = "false"; return true; }
        return false;
    }

    private static bool TryGetHmacNumber(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Number) return false;
        value = prop.GetRawText();
        return !string.IsNullOrEmpty(value);
    }

    private static bool TryGetHmacString(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.String) return false;
        value = prop.GetString() ?? string.Empty;
        return true;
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
            var obj = root.TryGetProperty("obj", out var o) ? o : root;

            if (!obj.TryGetProperty("id", out var idProp) || idProp.ValueKind != JsonValueKind.Number)
                return Task.FromResult<KyrolusWebhookEvent?>(null);

            var id = idProp.GetInt64().ToString();
            var success = obj.TryGetProperty("success", out var sProp) && sProp.ValueKind == JsonValueKind.True;
            var isVoided = obj.TryGetProperty("is_voided", out var vProp) && vProp.ValueKind == JsonValueKind.True;
            var isRefunded = obj.TryGetProperty("is_refunded", out var rProp) && rProp.ValueKind == JsonValueKind.True;
            var pending = obj.TryGetProperty("pending", out var pProp) && pProp.ValueKind == JsonValueKind.True;
            var errorOccured = obj.TryGetProperty("error_occured", out var eProp) && eProp.ValueKind == JsonValueKind.True;

            KyrolusPaymentStatus status;
            if (isRefunded) status = KyrolusPaymentStatus.Refunded;
            else if (isVoided) status = KyrolusPaymentStatus.Cancelled;
            else if (errorOccured || !success) status = pending ? KyrolusPaymentStatus.Pending : KyrolusPaymentStatus.Failed;
            else if (pending) status = KyrolusPaymentStatus.Pending;
            else status = KyrolusPaymentStatus.Succeeded;

            var timestampUtc = DateTimeOffset.MinValue;
            if (obj.TryGetProperty("created_at", out var cProp)
                && cProp.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(cProp.GetString(), out var parsedTs))
            {
                timestampUtc = parsedTs.ToUniversalTime();
            }

            string? currency = obj.TryGetProperty("currency", out var curProp) && curProp.ValueKind == JsonValueKind.String
                ? curProp.GetString()
                : null;
            decimal? amount = null;
            if (obj.TryGetProperty("amount_cents", out var amtProp) && amtProp.TryGetInt64(out var minor) && !string.IsNullOrWhiteSpace(currency))
            {
                amount = KyrolusCurrencyHelper.FromSmallestUnit(minor, currency);
            }

            var verifiedRaw = JsonSerializer.Serialize(new
            {
                id,
                success,
                is_voided = isVoided,
                is_refunded = isRefunded,
                pending,
                error_occured = errorOccured,
                currency,
                amount_cents = obj.TryGetProperty("amount_cents", out var ac) ? ac.GetRawText() : null
            });

            return Task.FromResult<KyrolusWebhookEvent?>(new KyrolusWebhookEvent
            {
                EventId = $"{id}:{status}",
                EventType = status switch
                {
                    KyrolusPaymentStatus.Succeeded => "TRANSACTION_SUCCESS",
                    KyrolusPaymentStatus.Refunded => "TRANSACTION_REFUNDED",
                    KyrolusPaymentStatus.Cancelled => "TRANSACTION_VOIDED",
                    KyrolusPaymentStatus.Pending => "TRANSACTION_PENDING",
                    _ => "TRANSACTION_FAILED"
                },
                ProviderName = "Paymob",
                TransactionId = id,
                PaymentStatus = status,
                Amount = amount,
                Currency = currency,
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
