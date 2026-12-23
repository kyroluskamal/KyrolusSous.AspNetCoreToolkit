using System.Security.Cryptography;
using System.Text;
using KyrolusSous.Payments.Abstractions;

namespace KyrolusSous.Payments.Core;

public sealed class KyrolusDefaultNetworkTokenizationEngine : IKyrolusNetworkTokenizationEngine
{
    public Task<KyrolusNetworkTokenResult> TokenizeCardAsync(
        KyrolusTokenizePanRequest request,
        CancellationToken cancellationToken = default)
    {
        // Fail closed: do not synthesize active network tokens without a real TSP integration.
        return Task.FromResult(new KyrolusNetworkTokenResult
        {
            NetworkTokenNumber = string.Empty,
            TokenReferenceId = string.Empty,
            Cryptogram = string.Empty,
            EciFlag = string.Empty,
            ExpiryMonth = request.ExpiryMonth,
            ExpiryYear = request.ExpiryYear,
            IsActive = false
        });
    }

    public Task<string> GenerateCryptogramForPaymentAsync(
        string tokenReferenceId,
        decimal amount,
        string currency,
        CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException("A real Token Service Provider (TSP) IKyrolusNetworkTokenizationEngine implementation must be registered to generate payment cryptograms.");
    }
}
