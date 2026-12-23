using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusDefaultCardAccountUpdater : IKyrolusCardAccountUpdater
{
    public Task<KyrolusAccountUpdateResult> CheckForUpdatesAsync(
        KyrolusAccountUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        // Fail closed: do not fabricate card expiry renewals without a real VAU/ABU integration.
        return Task.FromResult(new KyrolusAccountUpdateResult
        {
            PaymentMethodId = request.PaymentMethodId,
            Action = KyrolusAccountUpdateAction.NoChange
        });
    }
}
