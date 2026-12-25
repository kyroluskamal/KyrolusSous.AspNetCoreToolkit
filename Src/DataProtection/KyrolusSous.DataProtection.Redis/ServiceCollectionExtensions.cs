using KyrolusSous.DataProtection.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace KyrolusSous.DataProtection.Redis;

public static class ServiceCollectionExtensions
{
    public static KyrolusDataProtectionBuilder AddKyrolusDataProtectionRedis(
        this KyrolusDataProtectionBuilder builder,
        IConnectionMultiplexer connection,
        string? key = null)
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        var resolvedKey = ResolveRedisKey(builder, key);

        builder.Services.TryAddSingleton(connection);
        builder.DataProtection.PersistKeysToStackExchangeRedis(connection, resolvedKey);
        return builder;
    }

    public static KyrolusDataProtectionBuilder AddKyrolusDataProtectionRedis(
        this KyrolusDataProtectionBuilder builder,
        string connectionString,
        string? key = null)
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Connection string is required.", nameof(connectionString));
        }

        var resolvedKey = ResolveRedisKey(builder, key);
        var connection = ConnectionMultiplexer.Connect(connectionString);
        builder.Services.TryAddSingleton<IConnectionMultiplexer>(connection);
        builder.DataProtection.PersistKeysToStackExchangeRedis(connection, resolvedKey);
        return builder;
    }

    private static string ResolveRedisKey(KyrolusDataProtectionBuilder builder, string? key)
    {
        if (key is not null)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("Redis key cannot be empty or whitespace.", nameof(key));
            }

            return key;
        }

        if (string.IsNullOrWhiteSpace(builder.Options.ApplicationName) ||
            string.Equals(builder.Options.ApplicationName, "default", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "A Redis key is required when ApplicationName is not explicitly configured to a non-default value.",
                nameof(key));
        }

        return $"DataProtection-Keys:{builder.Options.ApplicationName}";
    }

    public static KyrolusDataProtectionBuilder AddKyrolusDataProtectionRedisKeyRingRefreshNotifications(
        this KyrolusDataProtectionBuilder builder,
        Action<KyrolusRedisKeyRingRefreshOptions>? configure = null)
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));

        if (configure is not null)
        {
            builder.Services.Configure(configure);
        }

        builder.Services.TryAddSingleton<KyrolusRedisKeyRingRefreshNotifier>();
        builder.Services.Replace(ServiceDescriptor.Singleton<IKyrolusKeyRingRefreshNotifier>(
            sp => sp.GetRequiredService<KyrolusRedisKeyRingRefreshNotifier>()));

        builder.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IConfigureOptions<KyrolusDataProtectionKeyRingRefreshOptions>>(
                new KyrolusKeyRingRefreshOptionsConfigurator()));

        return builder;
    }

    private sealed class KyrolusKeyRingRefreshOptionsConfigurator
        : IConfigureOptions<KyrolusDataProtectionKeyRingRefreshOptions>
    {
        public void Configure(KyrolusDataProtectionKeyRingRefreshOptions options)
        {
            options.EnableCrossInstanceNotifications = true;
            options.RefreshOnExternalSignal = true;
            options.PublishLocalChanges = true;
        }
    }
}
