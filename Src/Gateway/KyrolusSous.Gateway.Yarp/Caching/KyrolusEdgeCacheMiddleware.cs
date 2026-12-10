namespace KyrolusSous.Gateway.Yarp.Caching;

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using KyrolusSous.Gateway.Abstractions;

/// <summary>
/// High-performance edge response caching middleware for idempotent HTTP GET and HEAD requests.
/// Serves cached responses directly with <c>X-Kyrolus-Cache: HIT</c> or caches successful upstream responses (<c>X-Kyrolus-Cache: MISS</c>).
/// </summary>
public sealed class KyrolusEdgeCacheMiddleware : IDisposable
{
    private const string CacheHitHeaderValue = "HIT";
    private const string CacheMissHeaderValue = "MISS";
    private const string CacheHeaderName = "X-Kyrolus-Cache";
    private const int MaxCacheableBodyBytes = 1024 * 1024; // 1 MB maximum cached response size

    private readonly RequestDelegate _next;
    private readonly IMemoryCache _memoryCache;
    private readonly bool _ownsMemoryCache;

    private sealed record CachedResponseEntry(
        int StatusCode,
        string? ContentType,
        byte[] Body,
        Dictionary<string, string[]> Headers);

    /// <summary>
    /// Initializes a new instance of the <see cref="KyrolusEdgeCacheMiddleware"/> class.
    /// </summary>
    public KyrolusEdgeCacheMiddleware(RequestDelegate next, IServiceProvider serviceProvider)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(serviceProvider);
        _next = next;
        var resolvedCache = serviceProvider.GetService<IMemoryCache>();
        if (resolvedCache is not null)
        {
            _memoryCache = resolvedCache;
        }
        else
        {
            _memoryCache = new MemoryCache(new MemoryCacheOptions());
            _ownsMemoryCache = true;
        }
    }

    /// <summary>
    /// Executes the edge response caching logic.
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var method = context.Request.Method;
        var isCacheableMethod = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);

        if (!isCacheableMethod)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Check if route has caching enabled in YARP Route metadata
        var proxyFeature = context.Features.Get<IReverseProxyFeature>();
        var metadata = proxyFeature?.Route?.Config.Metadata;

        if (metadata is null ||
            !metadata.TryGetValue(KyrolusGatewayMetadataKeys.Cache.Enabled, out var cacheEnabled) ||
            !string.Equals(cacheEnabled, "true", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Bypass edge response buffering if streaming, mock, or maintenance mode is active on the route
        if ((metadata.TryGetValue(KyrolusGatewayMetadataKeys.Streaming.Enabled, out var streamEnabled) && string.Equals(streamEnabled, "true", StringComparison.OrdinalIgnoreCase)) ||
            (metadata.TryGetValue(KyrolusGatewayMetadataKeys.Mock.Enabled, out var mockEnabled) && string.Equals(mockEnabled, "true", StringComparison.OrdinalIgnoreCase)) ||
            (metadata.TryGetValue(KyrolusGatewayMetadataKeys.Maintenance.Enabled, out var maintEnabled) && string.Equals(maintEnabled, "true", StringComparison.OrdinalIgnoreCase)))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Compute Cache Key
        var cacheKey = BuildCacheKey(context, metadata);

        // 1. Check for Cache HIT
        if (_memoryCache.TryGetValue(cacheKey, out CachedResponseEntry? entry) && entry != null)
        {
            context.Response.Headers[CacheHeaderName] = CacheHitHeaderValue;
            context.Response.StatusCode = entry.StatusCode;

            if (!string.IsNullOrWhiteSpace(entry.ContentType))
            {
                context.Response.ContentType = entry.ContentType;
            }

            foreach (var (headerKey, headerValues) in entry.Headers)
            {
                if (!string.Equals(headerKey, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.Headers[headerKey] = headerValues;
                }
            }

            if (!HttpMethods.IsHead(method))
            {
                await context.Response.Body.WriteAsync(entry.Body, context.RequestAborted).ConfigureAwait(false);
            }

            return;
        }

        // 2. Cache MISS: Capture upstream response
        context.Response.Headers[CacheHeaderName] = CacheMissHeaderValue;

        var originalBodyStream = context.Response.Body;
        using var memoryStream = new MemoryStream();
        context.Response.Body = memoryStream;

        try
        {
            await _next(context).ConfigureAwait(false);

            memoryStream.Position = 0;
            var responseBytes = memoryStream.ToArray();

            var cacheControl = context.Response.Headers.CacheControl.ToString();
            var isNonCacheableResponse =
                cacheControl.Contains("no-store", StringComparison.OrdinalIgnoreCase) ||
                cacheControl.Contains("private", StringComparison.OrdinalIgnoreCase) ||
                context.Response.Headers.ContainsKey("Set-Cookie");

            // Only cache successful, bounded 200 OK responses that do not carry private/session headers
            if (!isNonCacheableResponse &&
                context.Response.StatusCode == StatusCodes.Status200OK &&
                responseBytes.Length > 0 &&
                responseBytes.Length <= MaxCacheableBodyBytes)
            {
                var durationSeconds = 60;
                if (metadata.TryGetValue(KyrolusGatewayMetadataKeys.Cache.DurationSeconds, out var durStr) &&
                    int.TryParse(durStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDur) &&
                    parsedDur > 0)
                {
                    durationSeconds = parsedDur;
                }

                var capturedHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                foreach (var (hKey, hVal) in context.Response.Headers)
                {
                    if (!string.Equals(hKey, CacheHeaderName, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(hKey, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                    {
                        capturedHeaders[hKey] = hVal.ToArray()!;
                    }
                }

                var cachedEntry = new CachedResponseEntry(
                    context.Response.StatusCode,
                    context.Response.ContentType,
                    responseBytes,
                    capturedHeaders);

                _memoryCache.Set(cacheKey, cachedEntry, TimeSpan.FromSeconds(durationSeconds));
            }

            memoryStream.Position = 0;
            await memoryStream.CopyToAsync(originalBodyStream, context.RequestAborted).ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = originalBodyStream;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsMemoryCache)
        {
            _memoryCache.Dispose();
        }
    }

    private static string BuildCacheKey(HttpContext context, IReadOnlyDictionary<string, string> metadata)
    {
        var proxyFeature = context.Features.Get<IReverseProxyFeature>();
        var routeId = proxyFeature?.Route?.Config.RouteId ?? string.Empty;

        var sb = new StringBuilder();
        sb.Append(context.Request.Method).Append(':')
          .Append(routeId).Append(':')
          .Append(context.Request.Scheme).Append("://")
          .Append(context.Request.Host.Value)
          .Append(context.Request.Path.Value);

        // Query string filtering
        if (metadata.TryGetValue(KyrolusGatewayMetadataKeys.Cache.VaryByQueryKeys, out var queryKeysStr) &&
            !string.IsNullOrWhiteSpace(queryKeysStr))
        {
            var queryKeys = queryKeysStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var qk in queryKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                if (context.Request.Query.TryGetValue(qk, out var qv))
                {
                    sb.Append("&Q:").Append(Uri.EscapeDataString(qk)).Append('=').Append(Uri.EscapeDataString(qv.ToString()));
                }
            }
        }
        else if (context.Request.QueryString.HasValue)
        {
            sb.Append(context.Request.QueryString.Value);
        }

        // Vary by headers
        if (metadata.TryGetValue(KyrolusGatewayMetadataKeys.Cache.VaryByHeaders, out var varyHeadersStr) &&
            !string.IsNullOrWhiteSpace(varyHeadersStr))
        {
            var varyHeaders = varyHeadersStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var vh in varyHeaders.OrderBy(h => h, StringComparer.OrdinalIgnoreCase))
            {
                if (context.Request.Headers.TryGetValue(vh, out var hv))
                {
                    sb.Append(";H:").Append(Uri.EscapeDataString(vh)).Append('=').Append(Uri.EscapeDataString(hv.ToString()));
                }
            }
        }

        return sb.ToString();
    }
}

/// <summary>
/// Pipeline extension methods for registering <see cref="KyrolusEdgeCacheMiddleware"/>.
/// </summary>
public static class KyrolusEdgeCacheMiddlewareExtensions
{
    /// <summary>
    /// Adds edge response caching to the gateway HTTP request pipeline.
    /// </summary>
    /// <param name="app">The application pipeline builder.</param>
    /// <returns>The application builder for chaining.</returns>
    public static IApplicationBuilder UseKyrolusEdgeCache(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<KyrolusEdgeCacheMiddleware>();
    }
}
