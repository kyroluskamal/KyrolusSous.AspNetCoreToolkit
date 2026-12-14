using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KyrolusSous.Auth.Impersonation;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds Kyrolus user impersonation services.
    /// </summary>
    public static IServiceCollection AddKyrolusImpersonation(
        this IServiceCollection services,
        Action<KyrolusImpersonationOptions>? configure = null)
    {
        var options = new KyrolusImpersonationOptions();
        configure?.Invoke(options);
        services.TryAddSingleton(options);
        services.TryAddSingleton<IKyrolusImpersonationService, KyrolusImpersonationService>();
        return services;
    }
}
