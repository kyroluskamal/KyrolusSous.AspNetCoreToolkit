namespace KyrolusSous.Payments.Abstractions;

public interface IKyrolusGiftCardPassEngine
{
    KyrolusGiftCard IssueGiftCard(KyrolusIssueGiftCardRequest request);
    KyrolusRedeemGiftCardResult RedeemGiftCard(string cardCode, string pin, decimal amountToDeduct);
    KyrolusRedeemGiftCardResult RedeemGiftCard(string cardCode, string pin, decimal amountToDeduct, string? currency)
        => RedeemGiftCard(cardCode, pin, amountToDeduct);
    decimal GetBalance(string cardCode, string pin);
}
