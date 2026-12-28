using System.Collections.Concurrent;
using System.Reflection;
using KyrolusSous.Validation.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace KyrolusSous.EndpointKit.Core.Filters;

/// <summary>
/// Minimal API Endpoint Filter that automatically validates request models using <see cref="IKyrolusValidationEngine"/>.
/// Reuses existing validation and error handling abstractions without duplicate code.
/// </summary>
public sealed class KyrolusValidationEndpointFilter : IEndpointFilter
{
    private static readonly ConcurrentDictionary<Type, Func<IKyrolusValidationEngine, object, CancellationToken, ValueTask<IReadOnlyList<KyrolusValidationFailure>>>> DispatchCache = new();

    private static readonly MethodInfo CreateInvokerMethod = typeof(KyrolusValidationEndpointFilter)
        .GetMethod(nameof(CreateInvoker), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static Func<IKyrolusValidationEngine, object, CancellationToken, ValueTask<IReadOnlyList<KyrolusValidationFailure>>> CreateInvoker<TRequest>()
        => static (engine, request, ct) => engine.ValidateAsync((TRequest)request, ct);

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var validationEngine = context.HttpContext.RequestServices.GetService<IKyrolusValidationEngine>();
        if (validationEngine is null)
        {
            return await next(context);
        }

        foreach (var argument in context.Arguments)
        {
            if (argument is null || argument is CancellationToken || argument is HttpContext)
            {
                continue;
            }

            var type = argument.GetType();
            if (type.IsPrimitive || type == typeof(string) || type == typeof(Guid) || type == typeof(DateTime) || type == typeof(decimal))
            {
                continue;
            }

            var invoker = DispatchCache.GetOrAdd(type, static t =>
                (Func<IKyrolusValidationEngine, object, CancellationToken, ValueTask<IReadOnlyList<KyrolusValidationFailure>>>)
                CreateInvokerMethod.MakeGenericMethod(t).Invoke(null, null)!);

            var failures = await invoker(validationEngine, argument, context.HttpContext.RequestAborted).ConfigureAwait(false);
            if (failures is not null && failures.Count > 0)
            {
                var errors = failures
                    .GroupBy(e => e.PropertyName ?? string.Empty)
                    .ToDictionary(
                        g => g.Key,
                        g => g.Select(e => e.ErrorMessage).ToArray());

                return Results.ValidationProblem(errors);
            }
        }

        return await next(context);
    }
}
