using System.Net;
using KyrolusSous.RateLimiting;
using Microsoft.AspNetCore.Http;
using Shouldly;
using Xunit;

namespace KyrolusSous.RateLimiting.UnitTests;

public sealed class FinTechPartitionKeysTests
{
    private static readonly IPAddress BaseIp = IPAddress.Parse("198.51.100.42");

    [Fact(DisplayName = "Payment Processor, Transaction Amount Tier, Card Network, and Payment Rail resolve accurately")]
    public void FinTech_Keys_ResolveAccurately()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = BaseIp;

        Func<IPAddress, bool> trusted = ip => ip.Equals(BaseIp);

        // Payment Processor (fails closed without trusted proxy)
        KyrolusRateLimitPartitionKeys.GetPaymentProcessorKey(context).ShouldBe("fin_proc_unknown");
        context.Request.Headers["X-Payment-Processor"] = "Stripe";
        KyrolusRateLimitPartitionKeys.GetPaymentProcessorKey(context).ShouldBe("fin_proc_unknown");
        KyrolusRateLimitPartitionKeys.GetPaymentProcessorKey(context, isTrustedProxy: trusted).ShouldBe("fin_proc_stripe");
        KyrolusRateLimitPartitionKeys.GetPaymentProcessorAndClientKey(context, isTrustedProxy: trusted).ShouldBe("fin_proc_stripe:198.51.100.42");

        // Transaction Amount Tier (fails closed without trusted proxy)
        var amtContext = new DefaultHttpContext();
        amtContext.Connection.RemoteIpAddress = BaseIp;
        KyrolusRateLimitPartitionKeys.GetTransactionAmountTierKey(amtContext).ShouldBe("fin_amount_unspecified");

        amtContext.Request.Headers["X-Transaction-Amount"] = "2.50";
        KyrolusRateLimitPartitionKeys.GetTransactionAmountTierKey(amtContext).ShouldBe("fin_amount_unspecified");
        KyrolusRateLimitPartitionKeys.GetTransactionAmountTierKey(amtContext, isTrustedProxy: trusted).ShouldBe("fin_amount_micropayment");
        KyrolusRateLimitPartitionKeys.GetTransactionAmountTierAndClientKey(amtContext, isTrustedProxy: trusted).ShouldBe("fin_amount_micropayment:198.51.100.42");

        amtContext.Request.Headers["X-Transaction-Amount"] = "-5.00";
        KyrolusRateLimitPartitionKeys.GetTransactionAmountTierKey(amtContext, isTrustedProxy: trusted).ShouldBe("fin_amount_unspecified");

        amtContext.Request.Headers["X-Transaction-Amount"] = "250.00";
        KyrolusRateLimitPartitionKeys.GetTransactionAmountTierKey(amtContext, isTrustedProxy: trusted).ShouldBe("fin_amount_standard");

        amtContext.Request.Headers["X-Transaction-Amount"] = "50000.00";
        KyrolusRateLimitPartitionKeys.GetTransactionAmountTierKey(amtContext, isTrustedProxy: trusted).ShouldBe("fin_amount_high_value");

        // Card Network (fails closed without trusted proxy; strict allowlist)
        var cardContext = new DefaultHttpContext();
        cardContext.Connection.RemoteIpAddress = BaseIp;
        KyrolusRateLimitPartitionKeys.GetCardNetworkKey(cardContext).ShouldBe("card_unknown");

        cardContext.Request.Headers["X-Card-Network"] = "visa";
        KyrolusRateLimitPartitionKeys.GetCardNetworkKey(cardContext).ShouldBe("card_unknown");
        KyrolusRateLimitPartitionKeys.GetCardNetworkKey(cardContext, isTrustedProxy: trusted).ShouldBe("card_visa");
        KyrolusRateLimitPartitionKeys.GetCardNetworkAndClientKey(cardContext, isTrustedProxy: trusted).ShouldBe("card_visa:198.51.100.42");

        cardContext.Request.Headers["X-Card-Network"] = "mastercard";
        KyrolusRateLimitPartitionKeys.GetCardNetworkKey(cardContext, isTrustedProxy: trusted).ShouldBe("card_mastercard");

        // Payment Rail (fails closed without trusted proxy; strict allowlist)
        var railContext = new DefaultHttpContext();
        railContext.Connection.RemoteIpAddress = BaseIp;
        KyrolusRateLimitPartitionKeys.GetPaymentRailKey(railContext).ShouldBe("fin_rail_standard");

        railContext.Request.Headers["X-Payment-Rail"] = "SEPA_Instant";
        KyrolusRateLimitPartitionKeys.GetPaymentRailKey(railContext).ShouldBe("fin_rail_standard");
        KyrolusRateLimitPartitionKeys.GetPaymentRailKey(railContext, trusted).ShouldBe("fin_rail_instant");
        KyrolusRateLimitPartitionKeys.GetPaymentRailAndClientKey(railContext, isTrustedProxy: trusted).ShouldBe("fin_rail_instant:198.51.100.42");

        railContext.Request.Headers["X-Payment-Rail"] = "batch";
        KyrolusRateLimitPartitionKeys.GetPaymentRailKey(railContext, trusted).ShouldBe("fin_rail_batch");
    }
}
