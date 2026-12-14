using KyrolusSous.Auth.Abstractions;
using KyrolusSous.Auth.TokenRevocation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KyrolusSous.Auth.Marten;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Marten user store and lockout store implementations into the DI container.
    /// </summary>
    public static IServiceCollection AddKyrolusMartenAuthStore(
        this IServiceCollection services,
        Action<KyrolusTokenRevocationOptions>? configureRevocation = null)
    {
        RegisterRevocationOptions(services, configureRevocation);
        services.AddScoped<KyrolusMartenAuthUserStore>();
        services.AddScoped<IKyrolusAuthUserStore>(sp => sp.GetRequiredService<KyrolusMartenAuthUserStore>());
        services.AddScoped<IKyrolusAuthUserLockoutStore>(sp => sp.GetRequiredService<KyrolusMartenAuthUserStore>());
        services.AddScoped<IKyrolusAtomicAuthUserLockoutStore>(sp => sp.GetRequiredService<KyrolusMartenAuthUserStore>());
        services.AddScoped<IKyrolusAuthUserPasswordStore>(sp => sp.GetRequiredService<KyrolusMartenAuthUserStore>());
        services.AddScoped<IKyrolusTokenBlacklist, KyrolusMartenTokenBlacklist>();
        services.AddScoped<Sessions.IKyrolusSessionStore, KyrolusMartenSessionStore>();
        services.AddScoped<MagicLink.IKyrolusMagicLinkStore, KyrolusMartenMagicLinkStore>();
        return services;
    }

    public static IServiceCollection AddKyrolusMartenTokenBlacklist(
        this IServiceCollection services,
        Action<KyrolusTokenRevocationOptions>? configureRevocation = null)
    {
        RegisterRevocationOptions(services, configureRevocation);
        services.AddScoped<IKyrolusTokenBlacklist, KyrolusMartenTokenBlacklist>();
        return services;
    }

    public static IServiceCollection AddKyrolusMartenSessionStore(this IServiceCollection services)
    {
        services.AddScoped<Sessions.IKyrolusSessionStore, KyrolusMartenSessionStore>();
        return services;
    }

    public static IServiceCollection AddKyrolusMartenMagicLinkStore(this IServiceCollection services)
    {
        services.AddScoped<MagicLink.IKyrolusMagicLinkStore, KyrolusMartenMagicLinkStore>();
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
