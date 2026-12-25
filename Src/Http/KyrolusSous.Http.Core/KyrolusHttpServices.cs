using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using KyrolusSous.Http.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KyrolusSous.Http.Core;

internal static class KyrolusHttpSecurityHelper
{
    internal const int MinSecretKeyLength = 32;
    internal const int DefaultMaxBodyBytes = 1_048_576;

    internal static void ValidateSecretKey(string secretKey, string paramName = "secretKey")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secretKey, paramName);
        if (secretKey.Trim().Length < MinSecretKeyLength || Encoding.UTF8.GetByteCount(secretKey) < MinSecretKeyLength)
        {
            throw new ArgumentException($"HMAC secret key must be at least {MinSecretKeyLength} non-whitespace characters (256 bits).", paramName);
        }
    }

    internal static bool IsHttps(Uri? uri)
        => uri is not null && uri.IsAbsoluteUri && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    internal static bool IsOriginAllowed(Uri targetUri, string? baseAddress, string[]? allowedOrigins)
    {
        if (!targetUri.IsAbsoluteUri)
        {
            return false;
        }

        if (allowedOrigins is { Length: > 0 })
        {
            foreach (var allowed in allowedOrigins)
            {
                if (Uri.TryCreate(allowed, UriKind.Absolute, out var allowedUri) && SameOrigin(targetUri, allowedUri))
                {
                    return true;
                }
            }

            return false;
        }

        if (!string.IsNullOrWhiteSpace(baseAddress))
        {
            return Uri.TryCreate(baseAddress, UriKind.Absolute, out var baseUri) && SameOrigin(targetUri, baseUri);
        }

        return true;
    }

    internal static bool SameOrigin(Uri left, Uri right)
        => string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase)
           && string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase)
           && left.Port == right.Port;

    internal static string SanitizeUriForLogging(Uri? uri)
    {
        if (uri is null)
        {
            return string.Empty;
        }

        if (!uri.IsAbsoluteUri)
        {
            var raw = uri.OriginalString;
            var cut = raw.IndexOfAny(['?', '#']);
            return cut >= 0 ? raw[..cut] : raw;
        }

        var builder = new UriBuilder(uri)
        {
            UserName = string.Empty,
            Password = string.Empty,
            Query = string.Empty,
            Fragment = string.Empty
        };
        return builder.Uri.AbsoluteUri;
    }

    internal static async Task<byte[]?> ReadBoundedBytesAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "Max body bytes must be positive.");
        }

        if (content.Headers.ContentLength is { } declaredLength && declaredLength > maxBytes)
        {
            return null;
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var ms = new MemoryStream(capacity: (int)Math.Min(content.Headers.ContentLength ?? 4096, Math.Min(maxBytes, 65_536)));
        var buffer = new byte[Math.Min(8192, maxBytes)];
        long total = 0;

        while (true)
        {
            var remaining = maxBytes - total;
            var toRead = (int)Math.Min(buffer.Length, remaining + 1);
            var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                return null;
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    internal static bool IsAsciiDigits(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsValidHttpMethod(string method)
    {
        if (string.IsNullOrWhiteSpace(method))
        {
            return false;
        }

        foreach (var ch in method)
        {
            if (ch <= 0x20 || ch >= 0x7F || ch == ':')
            {
                return false;
            }
        }

        return true;
    }
}

public sealed class KyrolusAuthDelegatingHandler(
    IKyrolusTokenPropagator? tokenPropagator = null,
    KyrolusHttpClientOptions? options = null) : DelegatingHandler
{
    private readonly IKyrolusTokenPropagator? _tokenPropagator = tokenPropagator;
    private readonly KyrolusHttpClientOptions _options = options ?? new KyrolusHttpClientOptions();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (_tokenPropagator is not null && request.Headers.Authorization is null)
        {
            var uri = request.RequestUri;
            var schemeAllowed = uri is not null && (_options.AllowInsecureHttp || KyrolusHttpSecurityHelper.IsHttps(uri));
            var originAllowed = uri is not null && KyrolusHttpSecurityHelper.IsOriginAllowed(uri, _options.BaseAddress, _options.AllowedAuthOrigins);

            if (schemeAllowed && originAllowed)
            {
                var token = await _tokenPropagator.GetTokenAsync(cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(token))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                }
            }
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}

public sealed class KyrolusCorrelationDelegatingHandler(IKyrolusCorrelationPropagator? correlationPropagator = null) : DelegatingHandler
{
    private const string CorrelationHeader = "X-Correlation-ID";
    private readonly IKyrolusCorrelationPropagator? _correlationPropagator = correlationPropagator;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var correlationId = _correlationPropagator?.GetCorrelationId() ?? Guid.NewGuid().ToString("N");
        if (!request.Headers.Contains(CorrelationHeader))
        {
            request.Headers.Add(CorrelationHeader, correlationId);
        }

        return base.SendAsync(request, cancellationToken);
    }
}

public sealed class KyrolusLoggingDelegatingHandler(ILogger<KyrolusLoggingDelegatingHandler>? logger = null) : DelegatingHandler
{
    private readonly ILogger<KyrolusLoggingDelegatingHandler>? _logger = logger;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var method = request.Method;
        var sanitizedUri = KyrolusHttpSecurityHelper.SanitizeUriForLogging(request.RequestUri);

        _logger?.LogDebug("Sending HTTP request: {Method} {Uri}", method, sanitizedUri);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();

            _logger?.LogInformation("Received HTTP response: {StatusCode} from {Method} {Uri} in {ElapsedMs}ms",
                (int)response.StatusCode, method, sanitizedUri, stopwatch.ElapsedMilliseconds);

            return response;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger?.LogError(ex, "HTTP request failed: {Method} {Uri} after {ElapsedMs}ms", method, sanitizedUri, stopwatch.ElapsedMilliseconds);
            throw;
        }
    }
}

public sealed class KyrolusHmacSigner : IKyrolusHmacSigner
{
    public static readonly TimeSpan DefaultMaxAllowedClockSkew = TimeSpan.FromMinutes(5);

    public string ComputeSignature(string secretKey, string timestamp, string httpMethod, string pathAndQuery, byte[]? body)
    {
        KyrolusHttpSecurityHelper.ValidateSecretKey(secretKey);
        if (!KyrolusHttpSecurityHelper.IsAsciiDigits(timestamp))
        {
            throw new ArgumentException("Timestamp must be strictly ASCII digits (Unix seconds).", nameof(timestamp));
        }

        if (!KyrolusHttpSecurityHelper.IsValidHttpMethod(httpMethod))
        {
            throw new ArgumentException("HTTP method contains invalid characters.", nameof(httpMethod));
        }

        ArgumentNullException.ThrowIfNull(pathAndQuery);

        var method = httpMethod.ToUpperInvariant();
        var bodyHash = body is { Length: > 0 } ? Convert.ToHexStringLower(SHA256.HashData(body)) : string.Empty;
        var payload = $"{timestamp.Length}:{timestamp}|{method.Length}:{method}|{pathAndQuery.Length}:{pathAndQuery}|{bodyHash}";

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secretKey));
        var signatureBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexStringLower(signatureBytes);
    }

    public bool VerifySignature(string secretKey, string signature, string timestamp, string httpMethod, string pathAndQuery, byte[]? body)
        => VerifySignature(secretKey, signature, timestamp, httpMethod, pathAndQuery, body, DefaultMaxAllowedClockSkew, TimeProvider.System);

    public bool VerifySignature(
        string secretKey,
        string signature,
        string timestamp,
        string httpMethod,
        string pathAndQuery,
        byte[]? body,
        TimeSpan maxAllowedClockSkew,
        TimeProvider? timeProvider = null)
    {
        if (string.IsNullOrEmpty(signature)
            || !KyrolusHttpSecurityHelper.IsAsciiDigits(timestamp)
            || !KyrolusHttpSecurityHelper.IsValidHttpMethod(httpMethod)
            || pathAndQuery is null)
        {
            return false;
        }

        if (maxAllowedClockSkew <= TimeSpan.Zero)
        {
            return false;
        }

        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var unixSeconds))
        {
            return false;
        }

        DateTimeOffset requestTime;
        try
        {
            requestTime = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow();
        if ((now - requestTime).Duration() > maxAllowedClockSkew)
        {
            return false;
        }

        var expectedSignature = ComputeSignature(secretKey, timestamp, httpMethod, pathAndQuery, body);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(signature),
            Encoding.UTF8.GetBytes(expectedSignature));
    }
}

public sealed class KyrolusHmacDelegatingHandler : DelegatingHandler
{
    private readonly IKyrolusHmacSigner _signer;
    private readonly KyrolusHmacOptions _options;

    public KyrolusHmacDelegatingHandler(IKyrolusHmacSigner signer, KyrolusHmacOptions options)
    {
        _signer = signer ?? throw new ArgumentNullException(nameof(signer));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        KyrolusHttpSecurityHelper.ValidateSecretKey(_options.SecretKey, nameof(options));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!_options.AllowInsecureHttp && !KyrolusHttpSecurityHelper.IsHttps(request.RequestUri))
        {
            throw new InvalidOperationException("Refusing to attach HMAC signature headers over a non-HTTPS URI. Set AllowInsecureHttp = true to opt out explicitly.");
        }

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var method = request.Method.Method;
        var pathAndQuery = request.RequestUri?.PathAndQuery ?? "/";

        byte[]? bodyBytes = null;
        if (request.Content is not null)
        {
            var maxBytes = _options.MaxBodyBytes > 0 ? _options.MaxBodyBytes : KyrolusHttpSecurityHelper.DefaultMaxBodyBytes;
            bodyBytes = await KyrolusHttpSecurityHelper.ReadBoundedBytesAsync(request.Content, maxBytes, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Request body exceeds the maximum allowed HMAC signing size of {maxBytes} bytes.");
        }

        var signature = _signer.ComputeSignature(_options.SecretKey, timestamp, method, pathAndQuery, bodyBytes);

        request.Headers.Remove(_options.HeaderName);
        request.Headers.Remove(_options.TimestampHeaderName);
        request.Headers.Add(_options.HeaderName, signature);
        request.Headers.Add(_options.TimestampHeaderName, timestamp);

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}

public sealed class KyrolusCacheDelegatingHandler(
    IMemoryCache cache,
    TimeSpan? defaultTtl = null,
    int maxResponseBytes = KyrolusHttpSecurityHelper.DefaultMaxBodyBytes) : DelegatingHandler
{
    private sealed record CachedResponse(
        System.Net.HttpStatusCode StatusCode,
        byte[] ContentBytes,
        KeyValuePair<string, string[]>[] ResponseHeaders,
        KeyValuePair<string, string[]>[] ContentHeaders);

    private static readonly string[] CredentialOrTenantHeaders =
    [
        "Authorization",
        "Cookie",
        "Proxy-Authorization",
        "X-Tenant-ID",
        "X-Tenant"
    ];

    private readonly IMemoryCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    private readonly TimeSpan _defaultTtl = defaultTtl ?? TimeSpan.FromMinutes(5);
    private readonly int _maxResponseBytes = maxResponseBytes > 0 ? maxResponseBytes : KyrolusHttpSecurityHelper.DefaultMaxBodyBytes;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get
            || _defaultTtl <= TimeSpan.Zero
            || request.RequestUri is null
            || HasCredentialOrTenantHeaders(request))
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var keyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(request.RequestUri.AbsoluteUri)));
        var cacheKey = $"http_cache:{keyHash}";
        if (_cache.TryGetValue(cacheKey, out var rawObj) && rawObj is CachedResponse cached)
        {
            var cachedResponse = BuildResponse(cached);
            cachedResponse.Headers.Add("X-Kyrolus-Cache", "HIT");
            return cachedResponse;
        }

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || response.Content is null || !IsResponseCacheable(response))
        {
            return response;
        }

        var contentBytes = await KyrolusHttpSecurityHelper.ReadBoundedBytesAsync(response.Content, _maxResponseBytes, cancellationToken).ConfigureAwait(false);
        if (contentBytes is null)
        {
            return response;
        }

        var entry = new CachedResponse(
            response.StatusCode,
            contentBytes,
            CopyHeaders(response.Headers),
            CopyHeaders(response.Content.Headers));

        _cache.Set(cacheKey, entry, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = _defaultTtl,
            Size = Math.Max(1, contentBytes.Length)
        });

        var clonedResponse = BuildResponse(entry);
        clonedResponse.Headers.Add("X-Kyrolus-Cache", "MISS");
        response.Dispose();
        return clonedResponse;
    }

    private static bool HasCredentialOrTenantHeaders(HttpRequestMessage request)
    {
        if (request.Headers.Authorization is not null)
        {
            return true;
        }

        foreach (var headerName in CredentialOrTenantHeaders)
        {
            if (request.Headers.Contains(headerName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsResponseCacheable(HttpResponseMessage response)
    {
        if (response.Headers.Contains("Set-Cookie") || response.Headers.Vary.Count > 0)
        {
            return false;
        }

        var cacheControl = response.Headers.CacheControl;
        if (cacheControl is not null)
        {
            if (cacheControl.NoStore
                || cacheControl.NoCache
                || cacheControl.Private
                || cacheControl.MaxAge == TimeSpan.Zero
                || cacheControl.SharedMaxAge == TimeSpan.Zero)
            {
                return false;
            }
        }

        return true;
    }

    private static KeyValuePair<string, string[]>[] CopyHeaders(HttpHeaders headers)
        => headers
            .Where(static h => !string.Equals(h.Key, "X-Kyrolus-Cache", StringComparison.OrdinalIgnoreCase)
                               && !string.Equals(h.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
            .Select(static h => new KeyValuePair<string, string[]>(h.Key, h.Value.ToArray()))
            .ToArray();

    private static HttpResponseMessage BuildResponse(CachedResponse entry)
    {
        var response = new HttpResponseMessage(entry.StatusCode)
        {
            Content = new ByteArrayContent(entry.ContentBytes)
        };

        foreach (var header in entry.ResponseHeaders)
        {
            response.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        foreach (var header in entry.ContentHeaders)
        {
            response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return response;
    }
}

public static class ServiceCollectionExtensions
{
    public static IHttpClientBuilder AddKyrolusHttpClient<TClient, TImplementation>(this IServiceCollection services, Action<KyrolusHttpClientOptions>? configure = null)
        where TClient : class
        where TImplementation : class, TClient
    {
        var options = new KyrolusHttpClientOptions();
        configure?.Invoke(options);

        services.AddSingleton<IKyrolusHmacSigner, KyrolusHmacSigner>();
        services.AddTransient(sp => new KyrolusAuthDelegatingHandler(sp.GetService<IKyrolusTokenPropagator>(), options));
        services.AddTransient<KyrolusCorrelationDelegatingHandler>();
        services.AddTransient<KyrolusLoggingDelegatingHandler>();
        services.AddTransient<KyrolusCacheDelegatingHandler>();

        var builder = services.AddHttpClient<TClient, TImplementation>((sp, client) =>
        {
            if (!string.IsNullOrEmpty(options.BaseAddress))
            {
                client.BaseAddress = new Uri(options.BaseAddress);
            }
            client.Timeout = options.Timeout;
        });

        if (options.PropagateCorrelationId)
        {
            builder.AddHttpMessageHandler<KyrolusCorrelationDelegatingHandler>();
        }

        if (options.PropagateAuthToken)
        {
            builder.AddHttpMessageHandler<KyrolusAuthDelegatingHandler>();
        }

        builder.AddHttpMessageHandler<KyrolusLoggingDelegatingHandler>();
        return builder;
    }
}
