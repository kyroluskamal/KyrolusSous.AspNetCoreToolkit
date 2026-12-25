using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using KyrolusSous.Caching.Abstractions;
using KyrolusSous.EndpointKit.Core.BaseKyrolusModule.Interfaces;
using Microsoft.Extensions.Logging;
using System.Reflection;

namespace KyrolusSous.EndpointKit.Core.BaseKyrolusModule;

internal sealed class KyrolusOutputCacheEndpointFilter<TResponse>(
    IKyrolusApiConfig<TResponse> config,
    EndpointNames endpoint)
    : IEndpointFilter
    where TResponse : class
{
    private readonly IKyrolusApiConfig<TResponse> config = config;
    private readonly EndpointNames endpoint = endpoint;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        if (!HttpMethods.IsGet(request.Method))
        {
            return await next(context).ConfigureAwait(false);
        }

        var cache = context.HttpContext.RequestServices.GetService<IKyrolusCacheProvider>();
        var logger = context.HttpContext.RequestServices.GetService<ILogger<KyrolusOutputCacheEndpointFilter<TResponse>>>();
        if (cache is null || cache is KyrolusNullCacheProvider)
        {
            return await next(context).ConfigureAwait(false);
        }

        var policy = await ResolvePolicyAsync(context).ConfigureAwait(false);
        if (!IsCacheEnabled(policy))
        {
            ApplyCacheControl(context.HttpContext.Response, policy);
            return await next(context).ConfigureAwait(false);
        }

        // Do not serve or populate shared output cache for credentialed requests unless explicitly safe.
        var hasCredentials = request.Headers.ContainsKey("Authorization")
            || request.Headers.ContainsKey("Cookie")
            || context.HttpContext.User?.Identity is { IsAuthenticated: true };
        var cacheKey = BuildCacheKey(context, policy.KeySuffix, includePrincipal: hasCredentials);
        var cached = await cache.GetAsync<KyrolusOutputCacheEntry>(cacheKey, context.HttpContext.RequestAborted).ConfigureAwait(false);
        if (cached is not null)
        {
            ApplyCacheControl(context.HttpContext.Response, policy);
            logger?.LogInformation("Output cache hit {Path}", request.Path);
            return Results.Json(
                cached.Value,
                statusCode: cached.StatusCode,
                contentType: string.IsNullOrWhiteSpace(cached.ContentType) ? "application/json" : cached.ContentType);
        }

        logger?.LogInformation("Output cache miss {Path}", request.Path);
        var result = await next(context).ConfigureAwait(false);
        if (ResponsePreventsCaching(context.HttpContext.Response))
        {
            return result;
        }

        ApplyCacheControl(context.HttpContext.Response, policy);
        if (result is IValueHttpResult valueResult)
        {
            var statusCode = (result as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
            if (statusCode is >= 200 and < 300)
            {
                var entry = new KyrolusOutputCacheEntry(
                    valueResult.Value,
                    statusCode,
                    (result as IContentTypeHttpResult)?.ContentType);
                var options = BuildEntryOptions(context, policy);
                await cache.SetAsync(cacheKey, entry, options, context.HttpContext.RequestAborted).ConfigureAwait(false);
            }
        }

        return result;
    }

    private async ValueTask<KyrolusCachePolicy> ResolvePolicyAsync(EndpointFilterInvocationContext context)
    {
        var endpointConfig = config.EndpointConfig?.FirstOrDefault(e => e.Name == endpoint);
        var enabled = endpointConfig?.OutputCacheEnabled ?? config.EnableOutputCaching;
        var effective = new KyrolusCachePolicy(Enabled: enabled);

        effective = MergePolicy(effective, config.OutputCachePolicy);
        effective = MergePolicy(effective, ResolveAttributePolicy(endpointConfig));
        effective = MergePolicy(effective, endpointConfig?.OutputCachePolicy);

        var provider = context.HttpContext.RequestServices.GetService<IKyrolusEndpointCachePolicyProvider>();
        if (provider is not null)
        {
            var keyContext = context.HttpContext.RequestServices.GetService<IKyrolusCacheKeyContext>();
            var policyContext = new KyrolusEndpointCachePolicyContext(
                typeof(TResponse),
                typeof(TResponse).Name,
                endpoint,
                context.HttpContext.Request.Method,
                context.HttpContext.Request.Path,
                keyContext?.TenantId,
                keyContext?.ScopeKey);
            var dynamicPolicy = await provider.GetPolicyAsync(policyContext, context.HttpContext.RequestAborted).ConfigureAwait(false);
            effective = MergePolicy(effective, dynamicPolicy);
        }

        return effective;
    }

    private KyrolusCachePolicy? ResolveAttributePolicy(IEndpointConfig? endpointConfig)
    {
        var viewModelType = endpointConfig?.ViewModelType ?? config.ViewModelType ?? typeof(TResponse);
        var attribute = viewModelType.GetCustomAttribute<KyrolusOutputCacheAttribute>();
        return attribute?.ToPolicy();
    }

    private static bool IsCacheEnabled(KyrolusCachePolicy policy)
    {
        if (!policy.Enabled.GetValueOrDefault()) return false;
        var ttl = policy.AbsoluteExpirationRelativeToNow ?? policy.SlidingExpiration;
        return ttl is not null && ttl.Value > TimeSpan.Zero;
    }

    private static bool ResponsePreventsCaching(HttpResponse response)
    {
        if (response.Headers.ContainsKey("Set-Cookie"))
        {
            return true;
        }

        var cc = response.Headers.CacheControl.ToString();
        if (!string.IsNullOrWhiteSpace(cc) &&
            (cc.Contains("no-store", StringComparison.OrdinalIgnoreCase) ||
             cc.Contains("no-cache", StringComparison.OrdinalIgnoreCase) ||
             cc.Contains("private", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static KyrolusCachePolicy MergePolicy(KyrolusCachePolicy basePolicy, KyrolusCachePolicy? overridePolicy)
    {
        if (overridePolicy is null) return basePolicy;
        return new KyrolusCachePolicy(
            AbsoluteExpirationRelativeToNow: overridePolicy.AbsoluteExpirationRelativeToNow ?? basePolicy.AbsoluteExpirationRelativeToNow,
            SlidingExpiration: overridePolicy.SlidingExpiration ?? basePolicy.SlidingExpiration,
            Jitter: overridePolicy.Jitter ?? basePolicy.Jitter,
            NegativeCacheTtl: overridePolicy.NegativeCacheTtl ?? basePolicy.NegativeCacheTtl,
            Enabled: overridePolicy.Enabled ?? basePolicy.Enabled,
            KeySuffix: overridePolicy.KeySuffix ?? basePolicy.KeySuffix,
            ExtraInvalidationKeys: basePolicy.ExtraInvalidationKeys,
            ExtraInvalidationKeyPatterns: basePolicy.ExtraInvalidationKeyPatterns);
    }

    private static KyrolusCacheEntryOptions BuildEntryOptions(EndpointFilterInvocationContext context, KyrolusCachePolicy policy)
    {
        var keyContext = context.HttpContext.RequestServices.GetService<IKyrolusCacheKeyContext>();
        return new KyrolusCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = policy.AbsoluteExpirationRelativeToNow,
            SlidingExpiration = policy.SlidingExpiration,
            Jitter = policy.Jitter,
            NegativeExpirationRelativeToNow = policy.NegativeCacheTtl,
            Region = keyContext?.Region,
            TenantId = keyContext?.TenantId
        };
    }

    private static void ApplyCacheControl(HttpResponse response, KyrolusCachePolicy policy)
    {
        var ttl = policy.AbsoluteExpirationRelativeToNow ?? policy.SlidingExpiration;
        if (!IsCacheEnabled(policy) || ttl is null || ttl.Value <= TimeSpan.Zero)
        {
            response.Headers.CacheControl = "no-store";
            return;
        }

        var seconds = Math.Max(0, (int)ttl.Value.TotalSeconds);
        response.Headers.CacheControl = $"private,max-age={seconds}";
    }

    private static string BuildCacheKey(EndpointFilterInvocationContext context, string? suffix, bool includePrincipal)
    {
        var request = context.HttpContext.Request;
        var keyContext = context.HttpContext.RequestServices.GetService<IKyrolusCacheKeyContext>();

        const int maxSegmentLength = 1024;
        static string Clamp(string? value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Length > maxSegmentLength ? value[..maxSegmentLength] : value;
        }

        var method = Clamp(request.Method);
        var host = Clamp(request.Host.Value);
        var path = Clamp(request.Path.Value);
        var query = Clamp(request.QueryString.Value);
        var accept = Clamp(request.Headers.Accept.ToString());
        var scope = Clamp(keyContext?.ScopeKey);
        var tenant = Clamp(keyContext?.TenantId);
        var policySuffix = Clamp(suffix);

        var principal = string.Empty;
        if (includePrincipal)
        {
            var user = context.HttpContext.User;
            if (user?.Identity is { IsAuthenticated: true })
            {
                var userId = user.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? user.FindFirst("sub")?.Value
                    ?? user.Identity.Name
                    ?? string.Empty;
                principal = $"user:{Clamp(userId)}";
            }
            else
            {
                var rawCred = request.Headers.Authorization.ToString() + "|" + request.Headers.Cookie.ToString();
                var credHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawCred)));
                principal = $"cred:{credHash}";
            }
        }

        var canonical =
            $"{method.Length}:{method}|" +
            $"{host.Length}:{host}|" +
            $"{path.Length}:{path}|" +
            $"{query.Length}:{query}|" +
            $"{accept.Length}:{accept}|" +
            $"{scope.Length}:{scope}|" +
            $"{tenant.Length}:{tenant}|" +
            $"{policySuffix.Length}:{policySuffix}|" +
            $"{principal.Length}:{principal}";

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return $"out:{Convert.ToHexStringLower(digest)}";
    }
}
