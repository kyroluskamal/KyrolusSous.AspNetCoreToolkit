using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KyrolusSous.Auth.Passkeys;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers WebAuthn / FIDO2 passkey options, default in-memory store, and <see cref="IKyrolusPasskeyService"/>.
    /// </summary>
    public static IServiceCollection AddKyrolusPasskeys(
        this IServiceCollection services,
        Action<KyrolusPasskeyOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new KyrolusPasskeyOptions();
        configure?.Invoke(options);

        services.TryAddSingleton(options);
        services.TryAddSingleton<IKyrolusPasskeyStore, KyrolusInMemoryPasskeyStore>();
        services.TryAddSingleton<IKyrolusPasskeyService, KyrolusPasskeyService>();

        return services;
    }
}
