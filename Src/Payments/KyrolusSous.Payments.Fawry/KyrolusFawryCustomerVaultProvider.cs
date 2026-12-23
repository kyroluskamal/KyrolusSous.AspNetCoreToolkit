using System.Collections.Concurrent;
using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Fawry;

public sealed class KyrolusFawryCustomerVaultProvider : IKyrolusCustomerVaultProvider
{
    private const int MaxCustomers = 10_000;
    private const int MaxMethodsPerCustomer = 20;
    public string ProviderName => "Fawry";
    private readonly ConcurrentDictionary<string, List<KyrolusSavedPaymentMethod>> _vault = new();

    public Task<KyrolusVaultCustomer> CreateCustomerAsync(KyrolusPaymentCustomer customer, CancellationToken cancellationToken = default)
    {
        var id = customer.CustomerId ?? $"fawry_cust_{Guid.NewGuid():N}";
        if (_vault.Count >= MaxCustomers && !_vault.ContainsKey(id))
            throw new InvalidOperationException("In-memory customer vault capacity reached.");
        _vault.TryAdd(id, []);
        return Task.FromResult(new KyrolusVaultCustomer
        {
            CustomerId = id,
            Name = customer.Name,
            Email = customer.Email,
            PhoneNumber = customer.PhoneNumber
        });
    }

    public Task<KyrolusVaultResult> SavePaymentMethodAsync(KyrolusSavePaymentMethodRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.CustomerId) || string.IsNullOrWhiteSpace(request.PaymentTokenOrNonce))
        {
            return Task.FromResult(new KyrolusVaultResult { Succeeded = false, ErrorMessage = "CustomerId and PaymentTokenOrNonce are required." });
        }

        if (_vault.Count >= MaxCustomers && !_vault.ContainsKey(request.CustomerId))
        {
            return Task.FromResult(new KyrolusVaultResult { Succeeded = false, ErrorMessage = "Customer vault capacity reached." });
        }

        var cardToken = request.PaymentTokenOrNonce;
        var list = _vault.GetOrAdd(request.CustomerId, _ => []);
        lock (list)
        {
            if (list.Count >= MaxMethodsPerCustomer)
            {
                return Task.FromResult(new KyrolusVaultResult { Succeeded = false, ErrorMessage = "Maximum saved payment methods reached." });
            }

            if (request.SetAsDefault)
            {
                for (var i = 0; i < list.Count; i++)
                    list[i] = list[i] with { IsDefault = false };
            }

            list.Add(new KyrolusSavedPaymentMethod
            {
                PaymentMethodId = cardToken,
                CustomerId = request.CustomerId,
                MethodType = KyrolusPaymentMethodType.CreditCard,
                IsDefault = request.SetAsDefault
            });
        }

        return Task.FromResult(new KyrolusVaultResult
        {
            Succeeded = true,
            CustomerId = request.CustomerId,
            PaymentMethodId = cardToken
        });
    }

    public Task<IReadOnlyList<KyrolusSavedPaymentMethod>> ListPaymentMethodsAsync(string customerId, CancellationToken cancellationToken = default)
    {
        if (_vault.TryGetValue(customerId, out var list))
        {
            lock (list) return Task.FromResult<IReadOnlyList<KyrolusSavedPaymentMethod>>(list.ToList().AsReadOnly());
        }
        return Task.FromResult<IReadOnlyList<KyrolusSavedPaymentMethod>>([]);
    }

    public Task<bool> DeletePaymentMethodAsync(string customerId, string paymentMethodId, CancellationToken cancellationToken = default)
    {
        if (_vault.TryGetValue(customerId, out var list))
        {
            var removed = false;
            var empty = false;
            lock (list)
            {
                var item = list.FirstOrDefault(c => c.PaymentMethodId == paymentMethodId);
                if (item != null)
                {
                    list.Remove(item);
                    removed = true;
                    empty = list.Count == 0;
                }
            }
            if (empty) _vault.TryRemove(new KeyValuePair<string, List<KyrolusSavedPaymentMethod>>(customerId, list));
            return Task.FromResult(removed);
        }
        return Task.FromResult(false);
    }

    public Task<bool> SetDefaultPaymentMethodAsync(string customerId, string paymentMethodId, CancellationToken cancellationToken = default)
    {
        if (_vault.TryGetValue(customerId, out var list))
        {
            lock (list)
            {
                if (!list.Any(c => c.PaymentMethodId == paymentMethodId))
                    return Task.FromResult(false);

                for (var i = 0; i < list.Count; i++)
                {
                    list[i] = list[i] with { IsDefault = list[i].PaymentMethodId == paymentMethodId };
                }
                return Task.FromResult(true);
            }
        }
        return Task.FromResult(false);
    }
}
