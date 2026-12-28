using KyrolusSous.Audit.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KyrolusSous.Audit.Logger;

/// <summary>
/// Dependency injection registration extensions for the structured logger audit store.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the registered <see cref="IKyrolusAuditStore"/> with <see cref="KyrolusLoggerAuditStore"/>.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Optional delegate to configure <see cref="KyrolusLoggerAuditStoreOptions"/>.</param>
    /// <returns>The modified <paramref name="services"/> instance.</returns>
    public static IServiceCollection AddKyrolusLoggerAuditStore(
        this IServiceCollection services,
        Action<KyrolusLoggerAuditStoreOptions>? configure = null)
    {
        var optionsBuilder = services.AddOptions<KyrolusLoggerAuditStoreOptions>();
        if (configure is not null)
        {
            optionsBuilder.Configure(configure);
        }

        services.RemoveAll<IKyrolusAuditStore>();
        services.AddSingleton<IKyrolusAuditStore, KyrolusLoggerAuditStore>();
        return services;
    }
}
