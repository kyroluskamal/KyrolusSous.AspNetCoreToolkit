using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using KyrolusSous.FeatureManagement.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace KyrolusSous.FeatureManagement.Core;

public enum KyrolusFeatureRequirementType
{
    All = 0,
    Any = 1
}

public sealed class KyrolusFeatureFilterConfiguration
{
    public string Name { get; set; } = string.Empty;
    public Dictionary<string, string> Parameters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class KyrolusFeatureDefinition
{
    public bool Enabled { get; set; } = true;
    public string? FilterName { get; set; }
    public Dictionary<string, string> Parameters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<KyrolusFeatureFilterConfiguration> Filters { get; set; } = [];
    public KyrolusFeatureRequirementType RequirementType { get; set; } = KyrolusFeatureRequirementType.All;
}

public sealed class KyrolusFeatureOptions
{
    public Dictionary<string, KyrolusFeatureDefinition> Features { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets or sets whether the client-supplied <c>X-App-Version</c> header is copied into
    /// <see cref="KyrolusFeatureContext.Properties"/>. Default is <see langword="false"/> because
    /// HTTP headers are client-controlled and must not be trusted as a security gate.
    /// </summary>
    public bool AllowClientAppVersionHeader { get; set; } = false;
}

public sealed class KyrolusPercentageFeatureFilter : IKyrolusFeatureFilter
{
    public string Name => "Percentage";

    public ValueTask<bool> EvaluateAsync(string featureName, KyrolusFeatureContext? context, IDictionary<string, string> parameters, CancellationToken cancellationToken = default)
    {
        if (!parameters.TryGetValue("Value", out var percentageStr) || !int.TryParse(percentageStr, out var percentage))
        {
            return ValueTask.FromResult(false);
        }

        if (percentage <= 0) return ValueTask.FromResult(false);
        if (percentage >= 100) return ValueTask.FromResult(true);

        var key = context?.UserId ?? context?.TenantId ?? featureName;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var value = BitConverter.ToUInt32(hash, 0) % 100;
        return ValueTask.FromResult(value < percentage);
    }
}

public sealed class KyrolusTenantFeatureFilter : IKyrolusFeatureFilter
{
    public string Name => "Tenant";

    public ValueTask<bool> EvaluateAsync(string featureName, KyrolusFeatureContext? context, IDictionary<string, string> parameters, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(context?.TenantId) || !parameters.TryGetValue("AllowedTenants", out var tenantsStr))
        {
            return ValueTask.FromResult(false);
        }

        var allowedTenants = tenantsStr.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var isAllowed = allowedTenants.Contains(context.TenantId, StringComparer.OrdinalIgnoreCase);
        return ValueTask.FromResult(isAllowed);
    }
}

public sealed class KyrolusTimeWindowFeatureFilter : IKyrolusFeatureFilter
{
    public string Name => "TimeWindow";

    public ValueTask<bool> EvaluateAsync(string featureName, KyrolusFeatureContext? context, IDictionary<string, string> parameters, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;

        if (parameters.TryGetValue("Start", out var startStr))
        {
            if (!DateTimeOffset.TryParse(
                    startStr,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var start))
            {
                return ValueTask.FromResult(false);
            }

            if (now < start)
            {
                return ValueTask.FromResult(false);
            }
        }

        if (parameters.TryGetValue("End", out var endStr))
        {
            if (!DateTimeOffset.TryParse(
                    endStr,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var end))
            {
                return ValueTask.FromResult(false);
            }

            if (now > end)
            {
                return ValueTask.FromResult(false);
            }
        }

        return ValueTask.FromResult(true);
    }
}

public sealed class KyrolusRoleFeatureFilter : IKyrolusFeatureFilter
{
    public string Name => "Role";

    public ValueTask<bool> EvaluateAsync(string featureName, KyrolusFeatureContext? context, IDictionary<string, string> parameters, CancellationToken cancellationToken = default)
    {
        if (context?.Roles is null || context.Roles.Count == 0 || !parameters.TryGetValue("AllowedRoles", out var rolesStr))
        {
            return ValueTask.FromResult(false);
        }

        var allowedRoles = rolesStr.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var isAllowed = context.Roles.Any(r => allowedRoles.Contains(r, StringComparer.OrdinalIgnoreCase));
        return ValueTask.FromResult(isAllowed);
    }
}

public sealed class KyrolusAppVersionFeatureFilter : IKyrolusFeatureFilter
{
    public string Name => "AppVersion";

    public ValueTask<bool> EvaluateAsync(string featureName, KyrolusFeatureContext? context, IDictionary<string, string> parameters, CancellationToken cancellationToken = default)
    {
        if (context is null || !context.Properties.TryGetValue("AppVersion", out var versionObj) || versionObj is null)
        {
            return ValueTask.FromResult(false);
        }

        if (!Version.TryParse(versionObj.ToString(), out var clientVersion))
        {
            return ValueTask.FromResult(false);
        }

        if (parameters.TryGetValue("MinVersion", out var minVerStr))
        {
            if (!Version.TryParse(minVerStr, out var minVer) || clientVersion < minVer)
            {
                return ValueTask.FromResult(false);
            }
        }

        if (parameters.TryGetValue("MaxVersion", out var maxVerStr))
        {
            if (!Version.TryParse(maxVerStr, out var maxVer) || clientVersion > maxVer)
            {
                return ValueTask.FromResult(false);
            }
        }

        return ValueTask.FromResult(true);
    }
}

public sealed class KyrolusIpAddressFeatureFilter : IKyrolusFeatureFilter
{
    public string Name => "IpAddress";

    public ValueTask<bool> EvaluateAsync(string featureName, KyrolusFeatureContext? context, IDictionary<string, string> parameters, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(context?.IpAddress) || !parameters.TryGetValue("AllowedIps", out var allowedIpsStr))
        {
            return ValueTask.FromResult(false);
        }

        var allowedIps = allowedIpsStr.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var isAllowed = allowedIps.Contains(context.IpAddress, StringComparer.OrdinalIgnoreCase);
        return ValueTask.FromResult(isAllowed);
    }
}

public sealed class KyrolusInMemoryFeatureStore : IKyrolusFeatureStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _states = new(StringComparer.OrdinalIgnoreCase);

    public Task<bool?> GetFeatureStateAsync(string featureName, CancellationToken cancellationToken = default)
    {
        if (_states.TryGetValue(featureName, out var state))
        {
            return Task.FromResult<bool?>(state);
        }
        return Task.FromResult<bool?>(null);
    }

    public Task SetFeatureStateAsync(string featureName, bool enabled, CancellationToken cancellationToken = default)
    {
        _states[featureName] = enabled;
        return Task.CompletedTask;
    }

    public Task RemoveFeatureStateAsync(string featureName, CancellationToken cancellationToken = default)
    {
        _states.TryRemove(featureName, out _);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<string, bool>> GetAllStatesAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyDictionary<string, bool>>(
            _states.ToDictionary(k => k.Key, v => v.Value, StringComparer.OrdinalIgnoreCase));
    }
}

public sealed class KyrolusFeatureManager : IKyrolusFeatureManager
{
    private readonly Func<KyrolusFeatureOptions> _optionsAccessor;
    private readonly Dictionary<string, IKyrolusFeatureFilter> _filters;
    private readonly IKyrolusFeatureStore? _featureStore;

    public KyrolusFeatureManager(
        IOptions<KyrolusFeatureOptions> options,
        IEnumerable<IKyrolusFeatureFilter> filters,
        IKyrolusFeatureStore? featureStore = null)
        : this(() => options?.Value ?? new KyrolusFeatureOptions(), filters, featureStore)
    {
    }

    [ActivatorUtilitiesConstructor]
    public KyrolusFeatureManager(
        IOptionsMonitor<KyrolusFeatureOptions> optionsMonitor,
        IEnumerable<IKyrolusFeatureFilter> filters,
        IKyrolusFeatureStore? featureStore = null)
        : this(() => optionsMonitor?.CurrentValue ?? new KyrolusFeatureOptions(), filters, featureStore)
    {
    }

    private KyrolusFeatureManager(
        Func<KyrolusFeatureOptions> optionsAccessor,
        IEnumerable<IKyrolusFeatureFilter> filters,
        IKyrolusFeatureStore? featureStore)
    {
        _optionsAccessor = optionsAccessor;
        _filters = BuildFilterMap(filters);
        _featureStore = featureStore;
    }

    private static Dictionary<string, IKyrolusFeatureFilter> BuildFilterMap(IEnumerable<IKyrolusFeatureFilter> filters)
    {
        var map = new Dictionary<string, IKyrolusFeatureFilter>(StringComparer.OrdinalIgnoreCase);
        foreach (var filter in filters)
        {
            if (filter is not null && !string.IsNullOrWhiteSpace(filter.Name))
            {
                map[filter.Name] = filter;
            }
        }
        return map;
    }

    public ValueTask<bool> IsEnabledAsync(string featureName, CancellationToken cancellationToken = default)
        => IsEnabledAsync(featureName, new KyrolusFeatureContext(), cancellationToken);

    public async ValueTask<bool> IsEnabledAsync(string featureName, KyrolusFeatureContext context, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(featureName);

        if (_featureStore is not null)
        {
            var dynamicState = await _featureStore.GetFeatureStateAsync(featureName, cancellationToken).ConfigureAwait(false);
            if (dynamicState.HasValue)
            {
                return dynamicState.Value;
            }
        }

        var options = _optionsAccessor();
        if (!options.Features.TryGetValue(featureName, out var definition) || !definition.Enabled)
        {
            return false;
        }

        var configuredFilters = new List<(string Name, IDictionary<string, string> Parameters)>();
        if (!string.IsNullOrWhiteSpace(definition.FilterName))
        {
            configuredFilters.Add((definition.FilterName, definition.Parameters));
        }

        if (definition.Filters is { Count: > 0 })
        {
            foreach (var filterConfig in definition.Filters)
            {
                if (!string.IsNullOrWhiteSpace(filterConfig.Name))
                {
                    configuredFilters.Add((filterConfig.Name, filterConfig.Parameters));
                }
            }
        }

        if (configuredFilters.Count == 0)
        {
            return true;
        }

        var requireAll = definition.RequirementType == KyrolusFeatureRequirementType.All;
        foreach (var (name, parameters) in configuredFilters)
        {
            var matched = false;
            if (_filters.TryGetValue(name, out var filter))
            {
                matched = await filter.EvaluateAsync(featureName, context, parameters, cancellationToken).ConfigureAwait(false);
            }

            if (requireAll && !matched)
            {
                return false;
            }

            if (!requireAll && matched)
            {
                return true;
            }
        }

        return requireAll;
    }

    public async IAsyncEnumerable<string> GetFeatureNamesAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = _optionsAccessor();

        foreach (var key in options.Features.Keys)
        {
            if (seen.Add(key))
            {
                yield return key;
            }
        }

        if (_featureStore is not null)
        {
            var dynamicStates = await _featureStore.GetAllStatesAsync(cancellationToken).ConfigureAwait(false);
            foreach (var key in dynamicStates.Keys)
            {
                if (seen.Add(key))
                {
                    yield return key;
                }
            }
        }
    }
}

internal static class KyrolusHttpFeatureContextBuilder
{
    public const string AppVersionHeaderName = "X-App-Version";

    public static KyrolusFeatureContext FromHttpContext(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var user = httpContext.User;
        var userId = user?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                     ?? user?.FindFirst("sub")?.Value;
        var tenantId = user?.FindFirst("tenant_id")?.Value
                       ?? user?.FindFirst("tenant")?.Value;
        var roles = user?.Claims
            .Where(c => c.Type == ClaimTypes.Role || string.Equals(c.Type, "role", StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var allowClientAppVersion = httpContext.RequestServices?
            .GetService<IOptionsMonitor<KyrolusFeatureOptions>>()?.CurrentValue.AllowClientAppVersionHeader == true;
        var properties = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (allowClientAppVersion && httpContext.Request.Headers.TryGetValue(AppVersionHeaderName, out var appVersionValues))
        {
            var appVersion = appVersionValues.ToString();
            if (!string.IsNullOrWhiteSpace(appVersion))
            {
                properties["AppVersion"] = appVersion.Trim();
            }
        }

        return new KyrolusFeatureContext
        {
            UserId = string.IsNullOrWhiteSpace(userId) ? null : userId,
            TenantId = string.IsNullOrWhiteSpace(tenantId) ? null : tenantId,
            IpAddress = httpContext.Connection.RemoteIpAddress?.ToString(),
            Roles = roles is { Length: > 0 } ? roles : null,
            Properties = properties
        };
    }
}

public sealed class KyrolusFeatureGateEndpointFilter(string featureName, int requirementStatusCode = 404) : Microsoft.AspNetCore.Http.IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(Microsoft.AspNetCore.Http.EndpointFilterInvocationContext context, Microsoft.AspNetCore.Http.EndpointFilterDelegate next)
    {
        var manager = context.HttpContext.RequestServices.GetRequiredService<IKyrolusFeatureManager>();
        var featureContext = KyrolusHttpFeatureContextBuilder.FromHttpContext(context.HttpContext);
        var isEnabled = await manager.IsEnabledAsync(featureName, featureContext, context.HttpContext.RequestAborted).ConfigureAwait(false);

        if (!isEnabled)
        {
            return Microsoft.AspNetCore.Http.Results.StatusCode(requirementStatusCode);
        }

        return await next(context).ConfigureAwait(false);
    }
}

public sealed class KyrolusFeatureGateMiddleware(RequestDelegate next)
{
    private readonly RequestDelegate _next = next ?? throw new ArgumentNullException(nameof(next));

    public async Task InvokeAsync(HttpContext context, IKyrolusFeatureManager manager)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(manager);

        var gates = context.GetEndpoint()?.Metadata.GetOrderedMetadata<KyrolusFeatureGateAttribute>();
        if (gates is { Count: > 0 })
        {
            var featureContext = KyrolusHttpFeatureContextBuilder.FromHttpContext(context);
            foreach (var gate in gates)
            {
                var isEnabled = await manager.IsEnabledAsync(gate.FeatureName, featureContext, context.RequestAborted).ConfigureAwait(false);
                if (!isEnabled)
                {
                    context.Response.StatusCode = gate.RequirementStatusCode;
                    return;
                }
            }
        }

        await _next(context).ConfigureAwait(false);
    }
}

public static class ApplicationBuilderExtensions
{
    public static IApplicationBuilder UseKyrolusFeatureGates(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<KyrolusFeatureGateMiddleware>();
    }
}

public static class RouteHandlerBuilderExtensions
{
    public static Microsoft.AspNetCore.Builder.RouteHandlerBuilder RequireFeature(
        this Microsoft.AspNetCore.Builder.RouteHandlerBuilder builder,
        string featureName,
        int requirementStatusCode = 404)
    {
        return builder.AddEndpointFilter(new KyrolusFeatureGateEndpointFilter(featureName, requirementStatusCode));
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKyrolusFeatureManagement(this IServiceCollection services, Action<KyrolusFeatureOptions>? configure = null)
    {
        if (configure != null)
        {
            services.Configure(configure);
        }

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKyrolusFeatureFilter, KyrolusPercentageFeatureFilter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKyrolusFeatureFilter, KyrolusTenantFeatureFilter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKyrolusFeatureFilter, KyrolusTimeWindowFeatureFilter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKyrolusFeatureFilter, KyrolusRoleFeatureFilter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKyrolusFeatureFilter, KyrolusAppVersionFeatureFilter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKyrolusFeatureFilter, KyrolusIpAddressFeatureFilter>());
        services.TryAddSingleton<IKyrolusFeatureStore, KyrolusInMemoryFeatureStore>();
        services.TryAddSingleton<IKyrolusFeatureManager>(sp => new KyrolusFeatureManager(
            sp.GetRequiredService<IOptionsMonitor<KyrolusFeatureOptions>>(),
            sp.GetServices<IKyrolusFeatureFilter>(),
            sp.GetService<IKyrolusFeatureStore>()));
        return services;
    }
}
