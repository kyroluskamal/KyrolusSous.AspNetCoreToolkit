using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusDefaultFraudDetectionEngine : IKyrolusFraudDetectionEngine
{
    private static readonly HashSet<string> DisposableDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "mailinator.com", "tempmail.com", "guerrillamail.com", "10minutemail.com", "trashmail.com", "throwawaymail.com"
    };

    public Task<KyrolusRiskEvaluationResult> EvaluateRiskAsync(
        KyrolusRiskEvaluationRequest request,
        CancellationToken cancellationToken = default)
    {
        var score = 10; // baseline
        var reasons = new List<string>();

        // 1. Check disposable email (normalize domain and match subdomains too)
        if (!string.IsNullOrWhiteSpace(request.CustomerEmail))
        {
            var trimmed = request.CustomerEmail.Trim();
            var at = trimmed.LastIndexOf('@');
            if (at > 0 && at < trimmed.Length - 1)
            {
                var domain = trimmed[(at + 1)..].Trim().TrimEnd('.').ToLowerInvariant();
                if (DisposableDomains.Any(d => domain.Equals(d, StringComparison.OrdinalIgnoreCase)
                        || domain.EndsWith($".{d}", StringComparison.OrdinalIgnoreCase)))
                {
                    score += 50;
                    reasons.Add($"Disposable email domain detected: {domain}");
                }
            }
        }

        // 2. Country mismatch (flag missing billing country when card country is known)
        if (!string.IsNullOrWhiteSpace(request.CardCountry) && string.IsNullOrWhiteSpace(request.BillingCountry))
        {
            score += 15;
            reasons.Add("Missing billing country");
        }
        else if (!string.IsNullOrWhiteSpace(request.CardCountry) &&
                 !string.IsNullOrWhiteSpace(request.BillingCountry) &&
                 !string.Equals(request.CardCountry.Trim(), request.BillingCountry.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            score += 25;
            reasons.Add($"Country mismatch: Card issued in {request.CardCountry} but billing in {request.BillingCountry}");
        }

        // 3. High transaction amount (invalid/non-positive amounts are elevated risk too)
        if (request.Amount <= 0m)
        {
            score += 40;
            reasons.Add($"Invalid non-positive transaction amount: {request.Amount}");
        }
        else if (request.Amount > 5000m)
        {
            score += 20;
            reasons.Add($"High value transaction: {request.Amount} {request.Currency}");
        }

        // 4. Missing IP address
        if (string.IsNullOrWhiteSpace(request.CustomerIpAddress))
        {
            score += 10;
            reasons.Add("Missing customer IP address");
        }

        score = Math.Clamp(score, 0, 100);

        var (level, action) = score switch
        {
            >= 80 => (KyrolusRiskLevel.Blocked, KyrolusRiskAction.Block),
            >= 50 => (KyrolusRiskLevel.High, KyrolusRiskAction.Require3DSecure),
            >= 30 => (KyrolusRiskLevel.Elevated, KyrolusRiskAction.Review),
            _ => (KyrolusRiskLevel.Normal, KyrolusRiskAction.Allow)
        };

        return Task.FromResult(new KyrolusRiskEvaluationResult
        {
            RiskScore = score,
            RiskLevel = level,
            RecommendedAction = action,
            RiskReasons = reasons.AsReadOnly()
        });
    }
}
