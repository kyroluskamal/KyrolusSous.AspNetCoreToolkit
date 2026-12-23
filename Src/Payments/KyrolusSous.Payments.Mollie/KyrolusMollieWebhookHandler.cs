using System.Text.RegularExpressions;
using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Mollie;

public sealed partial class KyrolusMollieWebhookHandler(IKyrolusPaymentProvider? paymentProvider = null) : IKyrolusWebhookHandler
{
    public string ProviderName => "Mollie";

    [GeneratedRegex(@"^tr_[A-Za-z0-9_-]{6,64}$")]
    private static partial Regex MolliePaymentIdRegex();

    public async Task<bool> ValidateSignatureAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(payload)) return false;

        var id = ExtractPaymentId(payload);
        if (id is null || !MolliePaymentIdRegex().IsMatch(id)) return false;

        // Mollie webhooks do not carry an HMAC signature by default; verify by fetching the payment
        // from Mollie's API when a provider instance is available, otherwise fail closed.
        if (paymentProvider is null) return false;

        try
        {
            var result = await paymentProvider.GetPaymentStatusAsync(id, cancellationToken).ConfigureAwait(false);
            return result.ErrorCode is not "404" && !string.IsNullOrWhiteSpace(result.TransactionId);
        }
        catch
        {
            return false;
        }
    }

    public Task<KyrolusWebhookEvent?> ParseEventAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        var id = ExtractPaymentId(payload);
        if (id is null || !MolliePaymentIdRegex().IsMatch(id))
            return Task.FromResult<KyrolusWebhookEvent?>(null);

        return Task.FromResult<KyrolusWebhookEvent?>(new KyrolusWebhookEvent
        {
            EventId = id,
            EventType = "payment.updated",
            ProviderName = "Mollie",
            TransactionId = id,
            TimestampUtc = DateTimeOffset.UtcNow,
            RawPayload = id
        });
    }

    private static string? ExtractPaymentId(string payload)
    {
        var trimmed = payload.Trim();
        var raw = trimmed.StartsWith("id=", StringComparison.OrdinalIgnoreCase) ? trimmed[3..] : trimmed;
        return string.IsNullOrWhiteSpace(raw) ? null : Uri.UnescapeDataString(raw);
    }
}
