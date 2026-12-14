using KyrolusSous.Auth.Abstractions;
using KyrolusSous.Auth.TokenRevocation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KyrolusSous.Auth.EntityFramework;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Entity Framework Core user store and lockout store implementations into the DI container.
    /// </summary>
    public static IServiceCollection AddKyrolusEfAuthStore<TDbContext>(
        this IServiceCollection services,
        Action<KyrolusTokenRevocationOptions>? configureRevocation = null)
        where TDbContext : DbContext
    {
        RegisterRevocationOptions(services, configureRevocation);
        services.AddScoped<KyrolusEfAuthUserStore<TDbContext>>();
        services.AddScoped<IKyrolusAuthUserStore>(sp => sp.GetRequiredService<KyrolusEfAuthUserStore<TDbContext>>());
        services.AddScoped<IKyrolusAuthUserLockoutStore>(sp => sp.GetRequiredService<KyrolusEfAuthUserStore<TDbContext>>());
        services.AddScoped<IKyrolusAtomicAuthUserLockoutStore>(sp => sp.GetRequiredService<KyrolusEfAuthUserStore<TDbContext>>());
        services.AddScoped<IKyrolusAuthUserPasswordStore>(sp => sp.GetRequiredService<KyrolusEfAuthUserStore<TDbContext>>());
        services.AddScoped<IKyrolusTokenBlacklist, KyrolusEfTokenBlacklist<TDbContext>>();
        services.AddScoped<Sessions.IKyrolusSessionStore, KyrolusEfSessionStore<TDbContext>>();
        services.AddScoped<MagicLink.IKyrolusMagicLinkStore, KyrolusEfMagicLinkStore<TDbContext>>();
        return services;
    }

    public static IServiceCollection AddKyrolusEfTokenBlacklist<TDbContext>(
        this IServiceCollection services,
        Action<KyrolusTokenRevocationOptions>? configureRevocation = null)
        where TDbContext : DbContext
    {
        RegisterRevocationOptions(services, configureRevocation);
        services.AddScoped<IKyrolusTokenBlacklist, KyrolusEfTokenBlacklist<TDbContext>>();
        return services;
    }

    public static IServiceCollection AddKyrolusEfSessionStore<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        services.AddScoped<Sessions.IKyrolusSessionStore, KyrolusEfSessionStore<TDbContext>>();
        return services;
    }

    public static IServiceCollection AddKyrolusEfMagicLinkStore<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        services.AddScoped<MagicLink.IKyrolusMagicLinkStore, KyrolusEfMagicLinkStore<TDbContext>>();
        return services;
    }

    private static void RegisterRevocationOptions(
        IServiceCollection services,
        Action<KyrolusTokenRevocationOptions>? configureRevocation)
    {
        if (configureRevocation is not null)
        {
            var options = new KyrolusTokenRevocationOptions();
            configureRevocation(options);
            services.Replace(ServiceDescriptor.Singleton(options));
        }
        else
        {
            services.TryAddSingleton<KyrolusTokenRevocationOptions>();
        }
    }
}
