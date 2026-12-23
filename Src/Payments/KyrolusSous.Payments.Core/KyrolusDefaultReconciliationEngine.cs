using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusDefaultReconciliationEngine : IKyrolusReconciliationEngine
{
    public KyrolusReconciliationReport ReconcileBatch(
        string batchId,
        IReadOnlyList<KyrolusInternalTransactionRecord> internalRecords,
        IReadOnlyList<KyrolusSettlementRecord> settlementRecords)
    {
        var settlementGroups = settlementRecords
            .GroupBy(s => s.TransactionId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var discrepancies = new List<KyrolusReconciliationDiscrepancy>();
        int matched = 0;
        decimal totalSettled = 0m;
        decimal totalFees = 0m;

        foreach (var internalRecord in internalRecords)
        {
            if (settlementGroups.TryGetValue(internalRecord.TransactionId, out var matches))
            {
                if (matches.Count > 1)
                {
                    foreach (var dup in matches)
                    {
                        totalSettled += dup.SettledAmount;
                        totalFees += dup.FeeAmount;
                    }
                    discrepancies.Add(new KyrolusReconciliationDiscrepancy
                    {
                        TransactionId = internalRecord.TransactionId,
                        Reason = $"Duplicate settlement records found ({matches.Count})",
                        ExpectedAmount = internalRecord.ExpectedAmount,
                        ActualAmount = matches.Sum(m => m.SettledAmount)
                    });
                    settlementGroups.Remove(internalRecord.TransactionId);
                    continue;
                }

                var settlement = matches[0];
                totalSettled += settlement.SettledAmount;
                totalFees += settlement.FeeAmount;

                if (!string.Equals(settlement.Currency, internalRecord.Currency, StringComparison.OrdinalIgnoreCase))
                {
                    discrepancies.Add(new KyrolusReconciliationDiscrepancy
                    {
                        TransactionId = internalRecord.TransactionId,
                        Reason = $"Currency mismatch: Expected {internalRecord.Currency} but settled {settlement.Currency}",
                        ExpectedAmount = internalRecord.ExpectedAmount,
                        ActualAmount = settlement.SettledAmount
                    });
                }
                else if (settlement.SettledAmount != internalRecord.ExpectedAmount)
                {
                    discrepancies.Add(new KyrolusReconciliationDiscrepancy
                    {
                        TransactionId = internalRecord.TransactionId,
                        Reason = $"Amount mismatch: Expected {internalRecord.ExpectedAmount} but settled {settlement.SettledAmount}",
                        ExpectedAmount = internalRecord.ExpectedAmount,
                        ActualAmount = settlement.SettledAmount
                    });
                }
                else
                {
                    matched++;
                }

                settlementGroups.Remove(internalRecord.TransactionId);
            }
            else
            {
                discrepancies.Add(new KyrolusReconciliationDiscrepancy
                {
                    TransactionId = internalRecord.TransactionId,
                    Reason = "Transaction missing from gateway settlement batch",
                    ExpectedAmount = internalRecord.ExpectedAmount,
                    ActualAmount = 0m
                });
            }
        }

        // Any leftover in settlementGroups was unexpected
        foreach (var group in settlementGroups.Values)
        {
            foreach (var leftover in group)
            {
                totalSettled += leftover.SettledAmount;
                totalFees += leftover.FeeAmount;

                discrepancies.Add(new KyrolusReconciliationDiscrepancy
                {
                    TransactionId = leftover.TransactionId,
                    Reason = "Unexpected transaction in settlement batch not found in internal records",
                    ExpectedAmount = 0m,
                    ActualAmount = leftover.SettledAmount
                });
            }
        }

        return new KyrolusReconciliationReport
        {
            BatchId = batchId,
            TotalMatched = matched,
            DiscrepancyCount = discrepancies.Count,
            TotalSettledAmount = totalSettled,
            TotalFeesAmount = totalFees,
            Discrepancies = discrepancies.AsReadOnly()
        };
    }
}
