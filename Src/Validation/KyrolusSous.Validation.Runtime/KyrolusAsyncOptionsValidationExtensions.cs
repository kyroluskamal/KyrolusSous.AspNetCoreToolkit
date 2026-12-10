using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Validation.Runtime;

/// <summary>
/// Helpers for registering and executing .NET 11 <see cref="IAsyncValidateOptions{TOptions}"/> and
/// <see cref="IAsyncStartupValidator"/> validators cleanly across ASP.NET Core and worker hosts.
/// </summary>
public static class KyrolusAsyncOptionsValidationExtensions
{
    /// <summary>
    /// Registers an <see cref="IAsyncValidateOptions{TOptions}"/> implementation and wires a matching
    /// <see cref="IAsyncStartupValidator"/> so options can be validated asynchronously at startup.
    /// </summary>
    public static IServiceCollection AddKyrolusAsyncOptionsValidation<TOptions, TValidator>(
        this IServiceCollection services,
        string? name = null)
        where TOptions : class
        where TValidator : class, IAsyncValidateOptions<TOptions>
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAsyncValidateOptions<TOptions>, TValidator>());
        services.AddSingleton<IAsyncStartupValidator>(sp =>
            new KyrolusOptionsAsyncStartupValidator<TOptions>(
                sp.GetRequiredService<IOptionsMonitor<TOptions>>(),
                sp.GetServices<IAsyncValidateOptions<TOptions>>(),
                name ?? Options.DefaultName));

        return services;
    }

    /// <summary>
    /// Executes all registered .NET 11 <see cref="IAsyncStartupValidator"/> instances sequentially.
    /// </summary>
    public static async Task ValidateAllKyrolusOptionsAsync(
        this IServiceProvider serviceProvider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);

        foreach (var validator in serviceProvider.GetServices<IAsyncStartupValidator>())
        {
            await validator.ValidateAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class KyrolusOptionsAsyncStartupValidator<TOptions>(
        IOptionsMonitor<TOptions> monitor,
        IEnumerable<IAsyncValidateOptions<TOptions>> validators,
        string name) : IAsyncStartupValidator
        where TOptions : class
    {
        public async Task ValidateAsync(CancellationToken cancellationToken)
        {
            var options = monitor.Get(name);
            List<string>? failures = null;

            foreach (var validator in validators)
            {
                var result = await validator.ValidateAsync(name, options, cancellationToken).ConfigureAwait(false);
                if (result.Failed)
                {
                    failures ??= [];
                    if (result.Failures is not null)
                    {
                        failures.AddRange(result.Failures);
                    }
                    else if (!string.IsNullOrWhiteSpace(result.FailureMessage))
                    {
                        failures.Add(result.FailureMessage);
                    }
                }
            }

            if (failures is { Count: > 0 })
            {
                throw new OptionsValidationException(name, typeof(TOptions), failures);
            }
        }
    }
}
