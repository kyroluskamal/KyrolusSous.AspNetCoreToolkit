using System.Collections.Concurrent;
using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusDefaultConditionalReleaseEngine : IKyrolusConditionalReleaseEngine
{
    private readonly ConcurrentDictionary<string, KyrolusConditionalEscrowAgreement> _agreements = new(StringComparer.OrdinalIgnoreCase);

    public void RegisterAgreement(KyrolusConditionalEscrowAgreement agreement)
    {
        if (agreement.TotalEscrowAmount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(agreement), "TotalEscrowAmount must be positive.");

        decimal milestoneSum = 0m;
        foreach (var m in agreement.Milestones)
        {
            if (m.AmountToRelease <= 0m)
                throw new ArgumentOutOfRangeException(nameof(agreement), $"Milestone '{m.MilestoneId}' AmountToRelease must be positive.");
            milestoneSum += m.AmountToRelease;
        }

        if (milestoneSum > agreement.TotalEscrowAmount)
            throw new ArgumentOutOfRangeException(nameof(agreement), "Total milestone amounts cannot exceed TotalEscrowAmount.");

        _agreements[agreement.AgreementId] = agreement;
    }

    public KyrolusMilestoneReleaseResult TriggerMilestoneRelease(string agreementId, string milestoneId)
    {
        while (true)
        {
            if (!_agreements.TryGetValue(agreementId, out var agreement))
            {
                throw new KeyNotFoundException($"Escrow agreement '{agreementId}' not found.");
            }

            var updatedMilestones = new List<KyrolusEscrowMilestone>();
            decimal newlyReleased = 0m;
            var changed = false;

            var alreadyReleased = agreement.Milestones
                .Where(m => m.Status == KyrolusMilestoneStatus.Released)
                .Sum(m => m.AmountToRelease);

            foreach (var m in agreement.Milestones)
            {
                if (m.MilestoneId.Equals(milestoneId, StringComparison.OrdinalIgnoreCase))
                {
                    if (m.Status is KyrolusMilestoneStatus.Cancelled or KyrolusMilestoneStatus.Released)
                    {
                        updatedMilestones.Add(m);
                    }
                    else if (m.AmountToRelease > 0m && alreadyReleased + m.AmountToRelease <= agreement.TotalEscrowAmount)
                    {
                        newlyReleased = m.AmountToRelease;
                        alreadyReleased += m.AmountToRelease;
                        changed = true;
                        updatedMilestones.Add(m with { Status = KyrolusMilestoneStatus.Released, SatisfiedAtUtc = DateTimeOffset.UtcNow });
                    }
                    else
                    {
                        updatedMilestones.Add(m);
                    }
                }
                else
                {
                    updatedMilestones.Add(m);
                }
            }

            var updatedAgreement = changed ? agreement with { Milestones = updatedMilestones.AsReadOnly() } : agreement;
            if (changed && !_agreements.TryUpdate(agreementId, updatedAgreement, agreement))
            {
                continue;
            }

            var totalReleased = updatedAgreement.Milestones.Where(m => m.Status == KyrolusMilestoneStatus.Released).Sum(m => m.AmountToRelease);
            var remaining = Math.Max(0m, updatedAgreement.TotalEscrowAmount - totalReleased);

            return new KyrolusMilestoneReleaseResult
            {
                AgreementId = agreementId,
                MilestoneId = milestoneId,
                ReleasedAmount = newlyReleased,
                RemainingLockedAmount = remaining,
                IsAgreementFullySettled = remaining == 0m
            };
        }
    }
}
