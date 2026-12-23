using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusMockWebhookHandler(string? mockSecret = null) : IKyrolusWebhookHandler
{
    public string ProviderName => "Mock";

    public Task<bool> ValidateSignatureAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(payload) || string.IsNullOrWhiteSpace(mockSecret))
            return Task.FromResult(false);

        if (!headers.TryGetValue("X-Mock-Signature", out var provided) || string.IsNullOrWhiteSpace(provided))
            return Task.FromResult(false);

        return Task.FromResult(KyrolusPaymentSecurityHelper.FixedTimeEqualsString(mockSecret, provided));
    }

    public Task<KyrolusWebhookEvent?> ParseEventAsync(string payload, IDictionary<string, string> headers, CancellationToken cancellationToken = default)
    {
        var eventId = headers.TryGetValue("X-Mock-Event-Id", out var eid) && !string.IsNullOrWhiteSpace(eid)
            ? eid
            : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload)))[..16];

        return Task.FromResult<KyrolusWebhookEvent?>(new KyrolusWebhookEvent
        {
            EventId = $"mock_evt_{eventId}",
            EventType = "payment.succeeded",
            ProviderName = "Mock",
            TransactionId = $"mock_tx_{eventId}",
            PaymentStatus = KyrolusPaymentStatus.Succeeded,
            TimestampUtc = DateTimeOffset.UtcNow,
            RawPayload = payload
        });
    }
}
