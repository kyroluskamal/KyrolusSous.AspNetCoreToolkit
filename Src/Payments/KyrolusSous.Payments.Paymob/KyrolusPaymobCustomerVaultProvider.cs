using System.Collections.Concurrent;
using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Paymob;

public sealed class KyrolusPaymobCustomerVaultProvider : IKyrolusCustomerVaultProvider
{
    private const int MaxCustomers = 10_000;
    private const int MaxMethodsPerCustomer = 20;
    public string ProviderName => "Paymob";
    private readonly ConcurrentDictionary<string, List<KyrolusSavedPaymentMethod>> _cards = new();

    public Task<KyrolusVaultCustomer> CreateCustomerAsync(KyrolusPaymentCustomer customer, CancellationToken cancellationToken = default)
    {
        var id = customer.CustomerId ?? $"paymob_cust_{Guid.NewGuid():N}";
        if (_cards.Count >= MaxCustomers && !_cards.ContainsKey(id))
            throw new InvalidOperationException("In-memory customer vault capacity reached.");
        _cards.TryAdd(id, []);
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
        if (string.IsNullOrWhiteSpace(request.CustomerId) || string.IsNullOrWhiteSpace(request.PaymentTokenOrNonce) || request.PaymentTokenOrNonce.Length > 512)
        {
            return Task.FromResult(new KyrolusVaultResult { Succeeded = false, ErrorMessage = "Invalid customerId or payment token." });
        }

        if (_cards.Count >= MaxCustomers && !_cards.ContainsKey(request.CustomerId))
        {
            return Task.FromResult(new KyrolusVaultResult { Succeeded = false, ErrorMessage = "Customer vault capacity reached." });
        }

        var token = request.PaymentTokenOrNonce;
        var list = _cards.GetOrAdd(request.CustomerId, _ => []);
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
                PaymentMethodId = token,
                CustomerId = request.CustomerId,
                MethodType = KyrolusPaymentMethodType.CreditCard,
                IsDefault = request.SetAsDefault
            });
        }

        return Task.FromResult(new KyrolusVaultResult
        {
            Succeeded = true,
            CustomerId = request.CustomerId,
            PaymentMethodId = token
        });
    }

    public Task<IReadOnlyList<KyrolusSavedPaymentMethod>> ListPaymentMethodsAsync(string customerId, CancellationToken cancellationToken = default)
    {
        if (_cards.TryGetValue(customerId, out var list))
        {
            lock (list) return Task.FromResult<IReadOnlyList<KyrolusSavedPaymentMethod>>(list.ToList().AsReadOnly());
        }
        return Task.FromResult<IReadOnlyList<KyrolusSavedPaymentMethod>>([]);
    }

    public Task<bool> DeletePaymentMethodAsync(string customerId, string paymentMethodId, CancellationToken cancellationToken = default)
    {
        if (_cards.TryGetValue(customerId, out var list))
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
            if (empty) _cards.TryRemove(new KeyValuePair<string, List<KyrolusSavedPaymentMethod>>(customerId, list));
            return Task.FromResult(removed);
        }
        return Task.FromResult(false);
    }

    public Task<bool> SetDefaultPaymentMethodAsync(string customerId, string paymentMethodId, CancellationToken cancellationToken = default)
    {
        if (_cards.TryGetValue(customerId, out var list))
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
