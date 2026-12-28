using KyrolusSous.Audit.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Audit.Core;

/// <summary>
/// Dependency injection registration extensions for core KyrolusSous auditing services.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the default audit options, in-memory store, storage-agnostic writer, and EF Core interceptor.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Optional delegate to configure <see cref="KyrolusAuditOptions"/>.</param>
    /// <returns>The modified <paramref name="services"/> instance.</returns>
    public static IServiceCollection AddKyrolusAudit(
        this IServiceCollection services,
        Action<KyrolusAuditOptions>? configure = null)
    {
        var optionsBuilder = services.AddOptions<KyrolusAuditOptions>();
        if (configure is not null)
        {
            optionsBuilder.Configure(configure);
        }

        services.TryAddSingleton<IKyrolusAuditStore>(sp =>
        {
            var accessor = sp.GetService<IHttpContextAccessor>();
            return new KyrolusInMemoryAuditStore(
                contextProvider: null,
                options: sp.GetService<IOptions<KyrolusAuditOptions>>()?.Value,
                tenantResolver: accessor is null
                    ? null
                    : () => accessor.HttpContext?.RequestServices.GetService<IKyrolusAuditContextProvider>()?.GetCurrentTenantId());
        });
        services.TryAddScoped<IKyrolusAuditWriter, KyrolusAuditWriter>();
        services.TryAddScoped<KyrolusAuditDbContextInterceptor>();
        return services;
    }

    /// <summary>
    /// Registers <see cref="KyrolusHttpAuditContextProvider"/> and <c>IHttpContextAccessor</c>.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <returns>The modified <paramref name="services"/> instance.</returns>
    public static IServiceCollection AddKyrolusHttpAuditContextProvider(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.RemoveAll<IKyrolusAuditContextProvider>();
        services.AddScoped<IKyrolusAuditContextProvider, KyrolusHttpAuditContextProvider>();
        return services;
    }

    /// <summary>
    /// Replaces the registered <see cref="IKyrolusAuditStore"/> with a <see cref="KyrolusCompositeAuditStore"/> fanning out to multiple sinks.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="factory">Factory producing the ordered audit store sinks.</param>
    /// <returns>The modified <paramref name="services"/> instance.</returns>
    public static IServiceCollection AddKyrolusCompositeAuditStore(
        this IServiceCollection services,
        Func<IServiceProvider, IEnumerable<IKyrolusAuditStore>> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        services.RemoveAll<IKyrolusAuditStore>();
        services.AddScoped<IKyrolusAuditStore>(sp => new KyrolusCompositeAuditStore(factory(sp)));
        return services;
    }
}
