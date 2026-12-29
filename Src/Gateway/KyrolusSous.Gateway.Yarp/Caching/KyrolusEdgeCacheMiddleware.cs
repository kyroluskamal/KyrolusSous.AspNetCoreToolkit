namespace KyrolusSous.Gateway.Yarp.Caching;

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using KyrolusSous.Gateway.Abstractions;

/// <summary>
/// High-performance edge response caching middleware for idempotent, public HTTP GET and HEAD requests.
/// Serves cached responses directly with <c>X-Kyrolus-Cache: HIT</c> or caches successful upstream responses (<c>X-Kyrolus-Cache: MISS</c>).
/// </summary>
public sealed class KyrolusEdgeCacheMiddleware : IDisposable
{
    private const string CacheHitHeaderValue = "HIT";
    private const string CacheMissHeaderValue = "MISS";
    private const string CacheHeaderName = "X-Kyrolus-Cache";
    private const int MaxCacheableBodyBytes = 1024 * 1024; // 1 MB maximum cached response size
    private const long DefaultCacheSizeLimitBytes = 64L * 1024 * 1024; // 64 MB bounded fallback cache
    private const int EstimatedEntryOverheadBytes = 1024;

    private static readonly string[] MethodOverrideHeaderNames =
    [
        "X-HTTP-Method-Override",
        "X-HTTP-Method",
        "X-Method-Override"
    ];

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
            _memoryCache = new MemoryCache(new MemoryCacheOptions
            {
                SizeLimit = DefaultCacheSizeLimitBytes
            });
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
            !IsMetadataTrue(metadata, KyrolusGatewayMetadataKeys.Cache.Enabled))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Bypass edge caching when request is authenticated/credentialed or route has transform-enforced security gates
        if (ShouldBypassCache(context, metadata, out var configuredVaryHeaders))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Compute unambiguous framed & hashed Cache Key
        var cacheKey = BuildCacheKey(context, metadata, configuredVaryHeaders);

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

        // 2. Cache MISS: Capture upstream response with bounded memory buffering
        context.Response.Headers[CacheHeaderName] = CacheMissHeaderValue;

        var originalBodyStream = context.Response.Body;
        using var bufferingStream = new BoundedBufferingStream(originalBodyStream, MaxCacheableBodyBytes);
        context.Response.Body = bufferingStream;

        try
        {
            await _next(context).ConfigureAwait(false);

            if (!bufferingStream.PassedThrough)
            {
                var bufferedLength = bufferingStream.BufferedLength;
                var isCacheableResponse =
                    context.Response.StatusCode == StatusCodes.Status200OK &&
                    bufferedLength > 0 &&
                    bufferedLength <= MaxCacheableBodyBytes &&
                    IsResponseCacheable(context.Response.Headers, configuredVaryHeaders);

                if (isCacheableResponse)
                {
                    var responseBytes = bufferingStream.ExtractBufferedBytes();
                    var durationSeconds = 60;
                    if (metadata.TryGetValue(KyrolusGatewayMetadataKeys.Cache.DurationSeconds, out var durStr) &&
                        int.TryParse(durStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDur) &&
                        parsedDur > 0)
                    {
                        durationSeconds = parsedDur;
                    }

                    var capturedHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                    long headerBytes = 0;
                    foreach (var (hKey, hVal) in context.Response.Headers)
                    {
                        if (!string.Equals(hKey, CacheHeaderName, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(hKey, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                        {
                            var arr = hVal.Select(static v => v ?? string.Empty).ToArray();
                            capturedHeaders[hKey] = arr;
                            headerBytes += hKey.Length * 2L;
                            for (var i = 0; i < arr.Length; i++)
                            {
                                headerBytes += (arr[i]?.Length ?? 0) * 2L;
                            }
                        }
                    }

                    var cachedEntry = new CachedResponseEntry(
                        context.Response.StatusCode,
                        context.Response.ContentType,
                        responseBytes,
                        capturedHeaders);

                    var entryOptions = new MemoryCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(durationSeconds),
                        Size = responseBytes.Length + headerBytes + EstimatedEntryOverheadBytes
                    };
                    _memoryCache.Set(cacheKey, cachedEntry, entryOptions);

                    await originalBodyStream.WriteAsync(responseBytes, context.RequestAborted).ConfigureAwait(false);
                }
                else
                {
                    await bufferingStream.FlushBufferToInnerAsync(context.RequestAborted).ConfigureAwait(false);
                }
            }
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

    private static bool ShouldBypassCache(
        HttpContext context,
        IReadOnlyDictionary<string, string> metadata,
        out string[] configuredVaryHeaders)
    {
        configuredVaryHeaders = [];

        // Bypass if streaming, mock, maintenance, or YARP transform-enforced security controls are active
        if (IsMetadataTrue(metadata, KyrolusGatewayMetadataKeys.Streaming.Enabled) ||
            IsMetadataTrue(metadata, KyrolusGatewayMetadataKeys.Mock.Enabled) ||
            IsMetadataTrue(metadata, KyrolusGatewayMetadataKeys.Maintenance.Enabled) ||
            IsMetadataTrue(metadata, KyrolusGatewayMetadataKeys.ApiKey.Required) ||
            IsMetadataTrue(metadata, KyrolusGatewayMetadataKeys.Tenant.Required) ||
            IsMetadataTrue(metadata, KyrolusGatewayMetadataKeys.ClientCert.Forward) ||
            HasNonEmptyMetadata(metadata, KyrolusGatewayMetadataKeys.IpFilter.Allowed) ||
            HasNonEmptyMetadata(metadata, KyrolusGatewayMetadataKeys.IpFilter.Blocked))
        {
            return true;
        }

        // Bypass authenticated or credentialed requests to prevent cross-user / cross-tenant data leakage
        if (context.User?.Identity is { IsAuthenticated: true } ||
            context.Request.Headers.ContainsKey("Authorization") ||
            context.Request.Headers.ContainsKey("Proxy-Authorization") ||
            context.Request.Headers.ContainsKey("X-Api-Key") ||
            context.Request.Headers.ContainsKey("Cookie") ||
            (metadata.TryGetValue(KyrolusGatewayMetadataKeys.ApiKey.HeaderName, out var apiKeyHeader) &&
             !string.IsNullOrWhiteSpace(apiKeyHeader) &&
             context.Request.Headers.ContainsKey(apiKeyHeader)))
        {
            return true;
        }

        // Bypass when method override is enabled and an override header is present
        if (IsMetadataTrue(metadata, KyrolusGatewayMetadataKeys.MethodOverride.Allowed))
        {
            for (var i = 0; i < MethodOverrideHeaderNames.Length; i++)
            {
                if (context.Request.Headers.ContainsKey(MethodOverrideHeaderNames[i]))
                {
                    return true;
                }
            }
        }

        // Bypass when canary destination header routing is active on this request
        if (metadata.TryGetValue(KyrolusGatewayMetadataKeys.Weighted.CanaryHeader, out var canaryHeader) &&
            !string.IsNullOrWhiteSpace(canaryHeader) &&
            context.Request.Headers.ContainsKey(canaryHeader))
        {
            return true;
        }

        if (metadata.TryGetValue(KyrolusGatewayMetadataKeys.Cache.VaryByHeaders, out var varyHeadersStr) &&
            !string.IsNullOrWhiteSpace(varyHeadersStr))
        {
            configuredVaryHeaders = varyHeadersStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            // Refuse caching keyed on spoofable client tenant headers
            for (var i = 0; i < configuredVaryHeaders.Length; i++)
            {
                if (string.Equals(configuredVaryHeaders[i], "X-Tenant-ID", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsResponseCacheable(IHeaderDictionary responseHeaders, string[] configuredVaryHeaders)
    {
        if (responseHeaders.ContainsKey("Set-Cookie"))
        {
            return false;
        }

        var cacheControl = responseHeaders.CacheControl.ToString();
        if (!string.IsNullOrWhiteSpace(cacheControl))
        {
            var directives = cacheControl.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = 0; i < directives.Length; i++)
            {
                var directive = directives[i];
                if (string.Equals(directive, "no-store", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(directive, "private", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(directive, "no-cache", StringComparison.OrdinalIgnoreCase) ||
                    directive.StartsWith("no-cache=", StringComparison.OrdinalIgnoreCase) ||
                    directive.StartsWith("private=", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(directive, "max-age=0", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(directive, "s-maxage=0", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        if (responseHeaders.TryGetValue("Vary", out var varyValues) && varyValues.Count > 0)
        {
            var varyRaw = varyValues.ToString();
            var varyTokens = varyRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = 0; i < varyTokens.Length; i++)
            {
                var token = varyTokens[i];
                if (token == "*" || !configuredVaryHeaders.Contains(token, StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsMetadataTrue(IReadOnlyDictionary<string, string> metadata, string key) =>
        metadata.TryGetValue(key, out var val) && string.Equals(val, "true", StringComparison.OrdinalIgnoreCase);

    private static bool HasNonEmptyMetadata(IReadOnlyDictionary<string, string> metadata, string key) =>
        metadata.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val);

    private static string BuildCacheKey(
        HttpContext context,
        IReadOnlyDictionary<string, string> metadata,
        string[] configuredVaryHeaders)
    {
        var proxyFeature = context.Features.Get<IReverseProxyFeature>();
        var routeId = proxyFeature?.Route?.Config.RouteId ?? string.Empty;

        var sb = new StringBuilder(256);
        AppendFramed(sb, "M", context.Request.Method);
        AppendFramed(sb, "R", routeId);
        AppendFramed(sb, "S", context.Request.Scheme);
        AppendFramed(sb, "H", context.Request.Host.Value ?? string.Empty);
        AppendFramed(sb, "P", context.Request.Path.Value ?? string.Empty);

        // Query string filtering
        if (metadata.TryGetValue(KyrolusGatewayMetadataKeys.Cache.VaryByQueryKeys, out var queryKeysStr) &&
            !string.IsNullOrWhiteSpace(queryKeysStr))
        {
            var queryKeys = queryKeysStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var qk in queryKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                if (context.Request.Query.TryGetValue(qk, out var qv))
                {
                    AppendFramed(sb, "QK", qk.ToLowerInvariant());
                    AppendFramed(sb, "QV", qv.ToString());
                }
            }
        }
        else if (context.Request.QueryString.HasValue)
        {
            AppendFramed(sb, "QS", context.Request.QueryString.Value ?? string.Empty);
        }

        // Vary by headers
        if (configuredVaryHeaders.Length > 0)
        {
            foreach (var vh in configuredVaryHeaders.OrderBy(h => h, StringComparer.OrdinalIgnoreCase))
            {
                if (context.Request.Headers.TryGetValue(vh, out var hv))
                {
                    AppendFramed(sb, "HK", vh.ToLowerInvariant());
                    AppendFramed(sb, "HV", hv.ToString());
                }
            }
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return $"edgecache:{Convert.ToHexStringLower(hash)}";
    }

    private static void AppendFramed(StringBuilder sb, string tag, string value)
    {
        sb.Append(tag).Append(':').Append(value.Length).Append(':').Append(value).Append('|');
    }

    private sealed class BoundedBufferingStream(Stream inner, int maxBufferBytes) : Stream
    {
        private MemoryStream? _buffer = new();

        public bool PassedThrough => _buffer is null;
        public long BufferedLength => _buffer?.Length ?? 0;

        public byte[] ExtractBufferedBytes()
        {
            if (_buffer is null) return [];
            return _buffer.ToArray();
        }

        public async Task FlushBufferToInnerAsync(CancellationToken cancellationToken)
        {
            if (_buffer is null || _buffer.Length == 0) return;
            _buffer.Position = 0;
            await _buffer.CopyToAsync(inner, cancellationToken).ConfigureAwait(false);
            _buffer.SetLength(0);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _buffer?.Length ?? inner.Length;
        public override long Position
        {
            get => _buffer?.Position ?? inner.Position;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            if (_buffer is null) inner.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
            => _buffer is null ? inner.FlushAsync(cancellationToken) : Task.CompletedTask;

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (_buffer is not null)
            {
                if (_buffer.Length + count <= maxBufferBytes)
                {
                    _buffer.Write(buffer, offset, count);
                    return;
                }

                SwitchToPassThrough();
            }

            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_buffer is not null)
            {
                if (_buffer.Length + buffer.Length <= maxBufferBytes)
                {
                    _buffer.Write(buffer);
                    return;
                }

                SwitchToPassThrough();
            }

            inner.Write(buffer);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_buffer is not null)
            {
                if (_buffer.Length + buffer.Length <= maxBufferBytes)
                {
                    await _buffer.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
                    return;
                }

                await SwitchToPassThroughAsync(cancellationToken).ConfigureAwait(false);
            }

            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void SwitchToPassThrough()
        {
            if (_buffer is null) return;
            if (_buffer.Length > 0)
            {
                _buffer.Position = 0;
                _buffer.CopyTo(inner);
            }

            _buffer.Dispose();
            _buffer = null;
        }

        private async Task SwitchToPassThroughAsync(CancellationToken cancellationToken)
        {
            if (_buffer is null) return;
            if (_buffer.Length > 0)
            {
                _buffer.Position = 0;
                await _buffer.CopyToAsync(inner, cancellationToken).ConfigureAwait(false);
            }

            await _buffer.DisposeAsync().ConfigureAwait(false);
            _buffer = null;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _buffer?.Dispose();
                _buffer = null;
            }
            base.Dispose(disposing);
        }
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
