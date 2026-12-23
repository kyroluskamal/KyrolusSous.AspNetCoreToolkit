using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusDefaultThreeDSecureEngine : IKyrolusThreeDSecureEngine
{
    public KyrolusThreeDSecureEvaluationResult EvaluateRiskAndFlow(KyrolusThreeDSecureEvaluationRequest request)
    {
        if (request.Amount <= 0m)
        {
            return new KyrolusThreeDSecureEvaluationResult
            {
                RecommendedFlow = KyrolusThreeDSecureFlow.ChallengeRequired,
                EciFlag = "07",
                ExemptionReason = "Invalid non-positive amount requires verification."
            };
        }

        // 1. Low Value Exemption (< $30 or < 30 EUR)
        var isEurOrUsd = request.Currency.Equals("EUR", StringComparison.OrdinalIgnoreCase)
                         || request.Currency.Equals("USD", StringComparison.OrdinalIgnoreCase);
        if (request.Amount < 30m && isEurOrUsd)
        {
            return new KyrolusThreeDSecureEvaluationResult
            {
                RecommendedFlow = KyrolusThreeDSecureFlow.ExemptedLowValue,
                EciFlag = "06",
                ExemptionReason = "SCA Exemption: Low Value Transaction (< 30 EUR/USD)"
            };
        }

        // 2. Trusted Beneficiary Exemption
        if (request.IsTrustedBeneficiary || request.IsRecurringTransaction)
        {
            return new KyrolusThreeDSecureEvaluationResult
            {
                RecommendedFlow = KyrolusThreeDSecureFlow.ExemptedTrustedMerchant,
                EciFlag = "06",
                ExemptionReason = "SCA Exemption: Merchant Initiated / Whitelisted Beneficiary"
            };
        }

        // 3. Frictionless flow only for standard amounts in EUR/USD (avoid currency-blind bypass)
        if (isEurOrUsd && request.Amount <= 250m)
        {
            return new KyrolusThreeDSecureEvaluationResult
            {
                RecommendedFlow = KyrolusThreeDSecureFlow.Frictionless,
                EciFlag = "05"
            };
        }

        // 4. High-value / high-risk / unknown currency -> Challenge Required (do not emit hardcoded external ACS URL)
        return new KyrolusThreeDSecureEvaluationResult
        {
            RecommendedFlow = KyrolusThreeDSecureFlow.ChallengeRequired,
            EciFlag = "07",
            ChallengeUrl = null
        };
    }
}
