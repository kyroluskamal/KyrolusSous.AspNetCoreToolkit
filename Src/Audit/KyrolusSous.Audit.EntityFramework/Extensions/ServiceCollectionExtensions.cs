using KyrolusSous.Audit.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KyrolusSous.Audit.EntityFramework;

/// <summary>
/// Dependency injection registration extensions for the Entity Framework Core audit store.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the registered <see cref="IKyrolusAuditStore"/> with a scoped <see cref="KyrolusEfAuditStore{TContext}"/>.
    /// </summary>
    /// <typeparam name="TContext">The <see cref="DbContext"/> type mapped with <see cref="KyrolusAuditRecord"/>.</typeparam>
    /// <param name="services">The service collection to configure.</param>
    /// <returns>The modified <paramref name="services"/> instance.</returns>
    public static IServiceCollection AddKyrolusEfAuditStore<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        services.RemoveAll<IKyrolusAuditStore>();
        services.AddScoped<IKyrolusAuditStore, KyrolusEfAuditStore<TContext>>();
        return services;
    }

    /// <summary>
    /// Replaces the registered <see cref="IKyrolusAuditStore"/> with a scoped store backed by <see cref="KyrolusAuditDbContext"/>.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <returns>The modified <paramref name="services"/> instance.</returns>
    public static IServiceCollection AddKyrolusEfAuditStore(this IServiceCollection services)
        => services.AddKyrolusEfAuditStore<KyrolusAuditDbContext>();
}
