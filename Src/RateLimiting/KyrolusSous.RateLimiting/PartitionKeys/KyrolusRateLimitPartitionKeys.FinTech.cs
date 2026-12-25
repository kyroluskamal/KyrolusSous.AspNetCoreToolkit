using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace KyrolusSous.RateLimiting;

/// <summary>
/// FinTech, Payment Processors, Card Networks (Anti-Carding), Transaction Value Tiers, and Open Banking Clearing Rails partitioning strategies.
/// </summary>
public static partial class KyrolusRateLimitPartitionKeys
{
    private static readonly string[] DefaultProcessorHeaders =
    [
        "X-Payment-Processor",
        "X-Processor",
        "X-Payment-Gateway",
        "X-PSP"
    ];

    private static readonly HashSet<string> AllowedProcessors = new(StringComparer.OrdinalIgnoreCase)
    {
        "stripe", "adyen", "paypal", "paymob", "fawry", "checkout", "braintree", "square", "worldpay", "klarna", "tap", "moyasar"
    };

    /// <summary>
    /// Resolves a partition key based on the targeted Payment Service Provider or Payment Processor (<c>"fin_proc_stripe"</c>, <c>"fin_proc_adyen"</c>, <c>"fin_proc_paypal"</c>).
    /// Requires a non-null <paramref name="isTrustedProxy"/> predicate before honoring upstream payment headers, and allowlists known processors.
    /// </summary>
    public static string GetPaymentProcessorKey(
        HttpContext context,
        string[]? processorHeaderCandidates = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!IsTrustedProxy(context, isTrustedProxy))
            return "fin_proc_unknown";

        var candidates = processorHeaderCandidates is { Length: > 0 } ? processorHeaderCandidates : DefaultProcessorHeaders;
        foreach (var header in candidates)
        {
            if (context.Request.Headers.TryGetValue(header, out var val) && !string.IsNullOrWhiteSpace(val))
            {
                var raw = val.ToString().Trim().ToLowerInvariant();
                if (AllowedProcessors.Contains(raw))
                    return $"fin_proc_{raw}";

                return "fin_proc_unknown";
            }
        }

        return "fin_proc_unknown";
    }

    /// <summary>
    /// Resolves a compound partition key combining the payment processor with a client partition key.
    /// </summary>
    public static string GetPaymentProcessorAndClientKey(
        HttpContext context,
        Func<HttpContext, string>? clientKeyResolver = null,
        string[]? processorHeaderCandidates = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var procKey = GetPaymentProcessorKey(context, processorHeaderCandidates, isTrustedProxy);
        var clientKey = clientKeyResolver?.Invoke(context) ?? GetClientIpKey(context);
        return $"{procKey}:{clientKey}";
    }

    private static readonly string[] DefaultAmountHeaders =
    [
        "X-Transaction-Amount",
        "X-Amount",
        "X-Payment-Amount"
    ];

    /// <summary>
    /// Resolves a partition key based on transaction value tiers (<c>"fin_amount_micropayment"</c>, <c>"fin_amount_standard"</c>, <c>"fin_amount_high_value"</c>).
    /// Guarantees high-value commercial wire transfers receive dedicated throughput while heavily throttling suspicious micro-transactions.
    /// </summary>
    /// <param name="context">The active HTTP context.</param>
    /// <param name="micropaymentThreshold">Threshold up to which a transaction is categorized as a micropayment. Defaults to 5.</param>
    /// <param name="highValueThreshold">Threshold above which a transaction is categorized as high value. Defaults to 10,000.</param>
    /// <param name="amountHeaderCandidates">Optional prioritized list of header names.</param>
    /// <param name="isTrustedProxy">Optional predicate validating whether the immediate connecting remote IP is an authorized reverse proxy.</param>
    /// <returns>The transaction amount tier key.</returns>
    public static string GetTransactionAmountTierKey(
        HttpContext context,
        decimal micropaymentThreshold = 5m,
        decimal highValueThreshold = 10000m,
        string[]? amountHeaderCandidates = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentOutOfRangeException.ThrowIfNegative(micropaymentThreshold);
        ArgumentOutOfRangeException.ThrowIfLessThan(highValueThreshold, micropaymentThreshold);

        if (!IsTrustedProxy(context, isTrustedProxy))
            return "fin_amount_unspecified";

        var candidates = amountHeaderCandidates is { Length: > 0 } ? amountHeaderCandidates : DefaultAmountHeaders;
        foreach (var header in candidates)
        {
            if (context.Request.Headers.TryGetValue(header, out var val) && !string.IsNullOrWhiteSpace(val))
            {
                if (decimal.TryParse(val.ToString().Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) && amount > 0m)
                {
                    if (amount <= micropaymentThreshold)
                        return "fin_amount_micropayment";
                    if (amount >= highValueThreshold)
                        return "fin_amount_high_value";
                    return "fin_amount_standard";
                }

                return "fin_amount_unspecified";
            }
        }

        return "fin_amount_unspecified";
    }

    /// <summary>
    /// Resolves a compound partition key combining the transaction amount tier with a client partition key.
    /// </summary>
    public static string GetTransactionAmountTierAndClientKey(
        HttpContext context,
        Func<HttpContext, string>? clientKeyResolver = null,
        decimal micropaymentThreshold = 5m,
        decimal highValueThreshold = 10000m,
        string[]? amountHeaderCandidates = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var amountKey = GetTransactionAmountTierKey(context, micropaymentThreshold, highValueThreshold, amountHeaderCandidates, isTrustedProxy);
        var clientKey = clientKeyResolver?.Invoke(context) ?? GetClientIpKey(context);
        return $"{amountKey}:{clientKey}";
    }

    private static readonly string[] DefaultCardHeaders =
    [
        "X-Card-Network",
        "X-Card-Brand",
        "X-Payment-Scheme",
        "X-Card-Scheme"
    ];

    /// <summary>
    /// Resolves a partition key based on payment card networks (<c>"card_visa"</c>, <c>"card_mastercard"</c>, <c>"card_amex"</c>, <c>"card_mada"</c>, <c>"card_meeza"</c>).
    /// Defends against automated Carding Attacks (testing stolen PAN credentials) by isolating velocity limits per card network brand.
    /// </summary>
    /// <param name="context">The active HTTP context.</param>
    /// <param name="cardHeaderCandidates">Optional prioritized list of header names.</param>
    /// <param name="isTrustedProxy">Optional predicate validating whether the immediate connecting remote IP is an authorized reverse proxy.</param>
    /// <returns>The card network partition key formatted as <c>"card_{brand}"</c>, or <c>"card_unknown"</c>.</returns>
    public static string GetCardNetworkKey(
        HttpContext context,
        string[]? cardHeaderCandidates = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!IsTrustedProxy(context, isTrustedProxy))
            return "card_unknown";

        var candidates = cardHeaderCandidates is { Length: > 0 } ? cardHeaderCandidates : DefaultCardHeaders;
        foreach (var header in candidates)
        {
            if (context.Request.Headers.TryGetValue(header, out var val) && !string.IsNullOrWhiteSpace(val))
            {
                var raw = val.ToString().Trim().ToLowerInvariant();
                return raw switch
                {
                    "visa" => "card_visa",
                    "mastercard" or "master_card" or "mc" => "card_mastercard",
                    "amex" or "american_express" => "card_amex",
                    "discover" => "card_discover",
                    "unionpay" or "cup" => "card_unionpay",
                    "jcb" => "card_jcb",
                    "mada" => "card_mada",
                    "meeza" => "card_meeza",
                    _ => "card_unknown"
                };
            }
        }

        return "card_unknown";
    }

    /// <summary>
    /// Resolves a compound partition key combining the card network brand with a client partition key.
    /// </summary>
    public static string GetCardNetworkAndClientKey(
        HttpContext context,
        Func<HttpContext, string>? clientKeyResolver = null,
        string[]? cardHeaderCandidates = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var cardKey = GetCardNetworkKey(context, cardHeaderCandidates, isTrustedProxy);
        var clientKey = clientKeyResolver?.Invoke(context) ?? GetClientIpKey(context);
        return $"{cardKey}:{clientKey}";
    }

    /// <summary>
    /// Resolves a partition key based on the payment clearing rail or Open Banking protocol (<c>"fin_rail_instant"</c>, <c>"fin_rail_batch"</c>, <c>"fin_rail_standard"</c>).
    /// Segregates real-time rails (SEPA Instant, FedNow, FasterPayments, PIX) from asynchronous settlement rails (ACH, BACS).
    /// </summary>
    public static string GetPaymentRailKey(HttpContext context, Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!IsTrustedProxy(context, isTrustedProxy))
            return "fin_rail_standard";

        if (context.Request.Headers.TryGetValue("X-Payment-Rail", out var val) ||
            context.Request.Headers.TryGetValue("X-Clearing-System", out val))
        {
            var raw = val.ToString().Trim().ToLowerInvariant();
            return raw switch
            {
                "instant" or "fednow" or "faster" or "fasterpayments" or "pix" or "sepa_instant" => "fin_rail_instant",
                "ach" or "bacs" or "batch" => "fin_rail_batch",
                _ => "fin_rail_standard"
            };
        }

        return "fin_rail_standard";
    }

    /// <summary>
    /// Resolves a compound partition key combining the payment clearing rail with a client partition key.
    /// </summary>
    public static string GetPaymentRailAndClientKey(
        HttpContext context,
        Func<HttpContext, string>? clientKeyResolver = null,
        Func<IPAddress, bool>? isTrustedProxy = null)
    {
        ArgumentNullException.ThrowIfNull(context);

        var railKey = GetPaymentRailKey(context, isTrustedProxy);
        var clientKey = clientKeyResolver?.Invoke(context) ?? GetClientIpKey(context);
        return $"{railKey}:{clientKey}";
    }
}
