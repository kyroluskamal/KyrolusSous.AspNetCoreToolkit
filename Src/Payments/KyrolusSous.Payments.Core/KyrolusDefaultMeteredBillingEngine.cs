using System.Collections.Concurrent;
using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusDefaultMeteredBillingEngine : IKyrolusMeteredBillingEngine
{
    private readonly ConcurrentDictionary<(string SubscriptionId, string MetricName), decimal> _usageTotals = new(KeyComparer.Instance);

    private sealed class KeyComparer : IEqualityComparer<(string SubscriptionId, string MetricName)>
    {
        public static readonly KeyComparer Instance = new();
        public bool Equals((string SubscriptionId, string MetricName) x, (string SubscriptionId, string MetricName) y)
            => string.Equals(x.SubscriptionId, y.SubscriptionId, StringComparison.OrdinalIgnoreCase)
               && string.Equals(x.MetricName, y.MetricName, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string SubscriptionId, string MetricName) obj)
            => HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.SubscriptionId ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.MetricName ?? string.Empty));
    }

    public void RecordUsage(KyrolusUsageRecord record)
    {
        if (record.Quantity <= 0m)
            throw new ArgumentOutOfRangeException(nameof(record), "Usage Quantity must be positive.");

        var key = (record.SubscriptionId, record.MetricName);
        _usageTotals.AddOrUpdate(key, record.Quantity, (_, current) => current + record.Quantity);
    }

    public KyrolusMeteredBillingSummary CalculateSummary(
        string subscriptionId,
        KyrolusMeteredMetricTier tier,
        string currency = "USD")
    {
        var key = (subscriptionId, tier.MetricName);
        _usageTotals.TryGetValue(key, out var totalUsage);

        var billable = Math.Max(0m, totalUsage - tier.IncludedQuantity);
        var cost = Math.Round(billable * tier.UnitPrice, 2);

        return new KyrolusMeteredBillingSummary
        {
            SubscriptionId = subscriptionId,
            MetricName = tier.MetricName,
            TotalUsageQuantity = totalUsage,
            BilledQuantity = billable,
            UnitPrice = tier.UnitPrice,
            TotalCost = cost,
            Currency = currency
        };
    }

    public void ResetUsage(string subscriptionId, string metricName)
    {
        var key = (subscriptionId, metricName);
        _usageTotals.TryRemove(key, out _);
    }
}
