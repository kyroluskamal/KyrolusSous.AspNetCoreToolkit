using KyrolusSous.Audit.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KyrolusSous.Audit.Marten;

/// <summary>
/// Dependency injection registration extensions for the Marten audit store.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the registered <see cref="IKyrolusAuditStore"/> with <see cref="KyrolusMartenAuditStore"/>.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <returns>The modified <paramref name="services"/> instance.</returns>
    public static IServiceCollection AddKyrolusMartenAuditStore(this IServiceCollection services)
    {
        services.RemoveAll<IKyrolusAuditStore>();
        services.AddSingleton<IKyrolusAuditStore, KyrolusMartenAuditStore>();
        return services;
    }
}
