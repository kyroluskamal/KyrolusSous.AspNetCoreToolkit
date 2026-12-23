using System.Collections.Concurrent;
using System.Security.Cryptography;
using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusDefaultDirectDebitMandateEngine : IKyrolusDirectDebitMandateEngine
{
    private readonly ConcurrentDictionary<string, (KyrolusDirectDebitMandate Mandate, decimal? MaxAmount)> _mandates = new();

    public Task<KyrolusDirectDebitMandate> CreateMandateAsync(
        KyrolusCreateMandateRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.MaximumDebitAmountPerTransaction.HasValue && request.MaximumDebitAmountPerTransaction.Value <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "MaximumDebitAmountPerTransaction must be positive.");
        }

        var mandateId = $"man_{Guid.NewGuid():N}";
        var mandateRef = $"MANDATE-{request.Scheme}-{RandomNumberGenerator.GetInt32(100000, 1000000)}";

        // Fail closed: require explicit bank/PSP mandate authorization instead of auto-activating.
        var mandate = new KyrolusDirectDebitMandate
        {
            MandateId = mandateId,
            CustomerId = request.CustomerId,
            MandateReference = mandateRef,
            Scheme = request.Scheme,
            Status = KyrolusMandateStatus.PendingSignature,
            Currency = request.Currency
        };

        _mandates[mandateId] = (mandate, request.MaximumDebitAmountPerTransaction);
        return Task.FromResult(mandate);
    }

    public Task<KyrolusExecuteDebitResult> ExecuteDebitAsync(
        string mandateId,
        decimal amount,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        if (amount <= 0m)
        {
            return Task.FromResult(new KyrolusExecuteDebitResult
            {
                TransactionId = string.Empty,
                MandateId = mandateId,
                Amount = amount,
                Currency = string.Empty,
                Succeeded = false,
                ErrorMessage = "Debit amount must be positive."
            });
        }

        if (_mandates.TryGetValue(mandateId, out var entry) && entry.Mandate.Status == KyrolusMandateStatus.Active)
        {
            if (entry.MaxAmount.HasValue && amount > entry.MaxAmount.Value)
            {
                return Task.FromResult(new KyrolusExecuteDebitResult
                {
                    TransactionId = string.Empty,
                    MandateId = mandateId,
                    Amount = amount,
                    Currency = entry.Mandate.Currency,
                    Succeeded = false,
                    ErrorMessage = "Debit amount exceeds mandate maximum per transaction."
                });
            }

            return Task.FromResult(new KyrolusExecuteDebitResult
            {
                TransactionId = string.Empty,
                MandateId = mandateId,
                Amount = amount,
                Currency = entry.Mandate.Currency,
                Succeeded = false,
                ErrorMessage = "No real direct debit provider is configured."
            });
        }

        return Task.FromResult(new KyrolusExecuteDebitResult
        {
            TransactionId = string.Empty,
            MandateId = mandateId,
            Amount = amount,
            Currency = string.Empty,
            Succeeded = false,
            ErrorMessage = "Mandate is not active or not found."
        });
    }

    public Task<bool> RevokeMandateAsync(string mandateId, CancellationToken cancellationToken = default)
    {
        while (_mandates.TryGetValue(mandateId, out var entry))
        {
            var updated = (entry.Mandate with { Status = KyrolusMandateStatus.Revoked }, entry.MaxAmount);
            if (_mandates.TryUpdate(mandateId, updated, entry))
            {
                return Task.FromResult(true);
            }
        }
        return Task.FromResult(false);
    }
}
