using System.Collections.Concurrent;
using System.Security.Cryptography;
using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusDefaultGiftCardPassEngine : IKyrolusGiftCardPassEngine
{
    private const int MaxFailedPinAttempts = 5;
    private readonly ConcurrentDictionary<string, KyrolusGiftCard> _cards = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _failedAttempts = new(StringComparer.OrdinalIgnoreCase);

    public KyrolusGiftCard IssueGiftCard(KyrolusIssueGiftCardRequest request)
    {
        if (request.InitialBalance <= 0m)
            throw new ArgumentOutOfRangeException(nameof(request), "InitialBalance must be positive.");

        string code;
        KyrolusGiftCard card;
        var pin = $"{RandomNumberGenerator.GetInt32(0, 10000):D4}";

        do
        {
            code = $"GC-{RandomNumberGenerator.GetInt32(1000, 10000)}-{RandomNumberGenerator.GetInt32(1000, 10000)}-{RandomNumberGenerator.GetInt32(1000, 10000)}";
            card = new KyrolusGiftCard
            {
                CardCode = code,
                Pin = pin,
                CurrentBalance = request.InitialBalance,
                Currency = request.Currency,
                IsActive = true,
                ExpiresAtUtc = DateTimeOffset.UtcNow.Add(request.ValidityPeriod ?? TimeSpan.FromDays(365))
            };
        } while (!_cards.TryAdd(code, card));

        return card;
    }

    public KyrolusRedeemGiftCardResult RedeemGiftCard(string cardCode, string pin, decimal amountToDeduct)
        => RedeemGiftCard(cardCode, pin, amountToDeduct, currency: null);

    public KyrolusRedeemGiftCardResult RedeemGiftCard(string cardCode, string pin, decimal amountToDeduct, string? currency)
    {
        if (amountToDeduct <= 0m)
        {
            return new KyrolusRedeemGiftCardResult
            {
                Succeeded = false,
                ErrorMessage = "Amount to deduct must be positive."
            };
        }

        if (_failedAttempts.TryGetValue(cardCode, out var attempts) && attempts >= MaxFailedPinAttempts)
        {
            return new KyrolusRedeemGiftCardResult
            {
                Succeeded = false,
                ErrorMessage = "Gift card is locked due to too many failed PIN attempts."
            };
        }

        while (true)
        {
            if (!_cards.TryGetValue(cardCode, out var card) || !card.IsActive)
            {
                return new KyrolusRedeemGiftCardResult
                {
                    Succeeded = false,
                    ErrorMessage = "Invalid card code or PIN."
                };
            }

            if (DateTimeOffset.UtcNow > card.ExpiresAtUtc)
            {
                return new KyrolusRedeemGiftCardResult
                {
                    Succeeded = false,
                    ErrorMessage = "Gift card has expired."
                };
            }

            if (!KyrolusPaymentSecurityHelper.FixedTimeEqualsString(card.Pin, pin))
            {
                _failedAttempts.AddOrUpdate(cardCode, 1, (_, c) => c + 1);
                return new KyrolusRedeemGiftCardResult
                {
                    Succeeded = false,
                    ErrorMessage = "Invalid card code or PIN."
                };
            }

            _failedAttempts.TryRemove(cardCode, out _);

            if (!string.IsNullOrWhiteSpace(currency)
                && !string.Equals(card.Currency, currency, StringComparison.OrdinalIgnoreCase))
            {
                return new KyrolusRedeemGiftCardResult
                {
                    Succeeded = false,
                    ErrorMessage = $"Gift card currency ({card.Currency}) does not match order currency ({currency})."
                };
            }

            if (card.CurrentBalance < amountToDeduct)
            {
                return new KyrolusRedeemGiftCardResult
                {
                    Succeeded = false,
                    RemainingCardBalance = card.CurrentBalance,
                    ErrorMessage = $"Insufficient balance. Available: {card.CurrentBalance}"
                };
            }

            var newBalance = card.CurrentBalance - amountToDeduct;
            var updated = card with { CurrentBalance = newBalance };

            if (_cards.TryUpdate(cardCode, updated, card))
            {
                return new KyrolusRedeemGiftCardResult
                {
                    Succeeded = true,
                    RedeemedAmount = amountToDeduct,
                    RemainingCardBalance = newBalance
                };
            }
        }
    }

    public decimal GetBalance(string cardCode, string pin)
    {
        if (_failedAttempts.TryGetValue(cardCode, out var attempts) && attempts >= MaxFailedPinAttempts)
            return 0m;

        if (_cards.TryGetValue(cardCode, out var card)
            && card.IsActive
            && DateTimeOffset.UtcNow <= card.ExpiresAtUtc)
        {
            if (KyrolusPaymentSecurityHelper.FixedTimeEqualsString(card.Pin, pin))
            {
                _failedAttempts.TryRemove(cardCode, out _);
                return card.CurrentBalance;
            }
            _failedAttempts.AddOrUpdate(cardCode, 1, (_, c) => c + 1);
        }
        return 0m;
    }
}
