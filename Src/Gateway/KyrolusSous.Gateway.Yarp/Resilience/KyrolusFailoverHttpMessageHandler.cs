namespace KyrolusSous.Gateway.Yarp.Resilience;

using System.Net;
using System.Net.Http;

/// <summary>
/// HTTP delegating handler that provides transparent retry and failover capabilities for requests handled by the gateway.
/// Defends against transient backend connectivity errors and temporary 502/503/504 server failures by retrying idempotent requests with exponential backoff.
/// </summary>
public sealed class KyrolusFailoverHttpMessageHandler : DelegatingHandler
{
    private static readonly HashSet<string> IdempotentMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET", "HEAD", "OPTIONS", "PUT", "DELETE", "TRACE"
    };

    internal static readonly HttpRequestOptionsKey<int> MaxRetriesOptionKey = new(KyrolusGatewayMetadataKeys.Retry.MaxRetries);
    internal static readonly HttpRequestOptionsKey<int> BackoffMsOptionKey = new(KyrolusGatewayMetadataKeys.Retry.BackoffMs);
    internal static readonly HttpRequestOptionsKey<bool> IdempotentOnlyOptionKey = new(KyrolusGatewayMetadataKeys.Retry.IdempotentOnly);
    internal static readonly HttpRequestOptionsKey<HashSet<int>> RetryableStatusCodesOptionKey = new(KyrolusGatewayMetadataKeys.Retry.RetryableStatusCodes);

    /// <summary>
    /// Gets or sets the maximum number of retry attempts for failed requests. Defaults to <c>2</c>.
    /// </summary>
    public int MaxRetries { get; set; } = 2;

    /// <summary>
    /// Gets or sets the initial backoff delay in milliseconds between retry attempts. Defaults to <c>100</c>.
    /// </summary>
    public int BackoffMs { get; set; } = 100;

    /// <summary>
    /// Gets the collection of HTTP status codes eligible for automatic retry. Defaults to 502, 503, and 504.
    /// </summary>
    public HashSet<int> RetryableStatusCodes { get; } = [
        StatusCodes.Status502BadGateway,
        StatusCodes.Status503ServiceUnavailable,
        StatusCodes.Status504GatewayTimeout
    ];

    /// <summary>
    /// Gets or sets a value indicating whether retries are strictly restricted to idempotent HTTP methods (GET, HEAD, OPTIONS, PUT, DELETE).
    /// Defaults to <c>true</c> to prevent unsafe duplicate mutations (e.g. double POST payments).
    /// </summary>
    public bool IdempotentOnly { get; set; } = true;

    /// <summary>
    /// Initializes a new instance of the <see cref="KyrolusFailoverHttpMessageHandler"/> class with default settings.
    /// </summary>
    public KyrolusFailoverHttpMessageHandler()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="KyrolusFailoverHttpMessageHandler"/> class with an inner handler.
    /// </summary>
    /// <param name="innerHandler">The inner HTTP handler delegate.</param>
    public KyrolusFailoverHttpMessageHandler(HttpMessageHandler innerHandler) : base(innerHandler)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="KyrolusFailoverHttpMessageHandler"/> class with custom resilience parameters.
    /// </summary>
    /// <param name="maxRetries">The maximum number of retries.</param>
    /// <param name="backoffMs">The backoff delay in milliseconds.</param>
    /// <param name="retryableStatusCodes">Optional status codes eligible for retry.</param>
    /// <param name="idempotentOnly">Whether to restrict retries to idempotent verbs.</param>
    public KyrolusFailoverHttpMessageHandler(
        int maxRetries,
        int backoffMs = 100,
        IEnumerable<int>? retryableStatusCodes = null,
        bool idempotentOnly = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetries);
        ArgumentOutOfRangeException.ThrowIfNegative(backoffMs);

        MaxRetries = maxRetries;
        BackoffMs = backoffMs;
        IdempotentOnly = idempotentOnly;

        if (retryableStatusCodes != null)
        {
            RetryableStatusCodes = [.. retryableStatusCodes];
        }
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var effectiveMaxRetries = request.Options.TryGetValue(MaxRetriesOptionKey, out var rMax) ? rMax : MaxRetries;
        var effectiveBackoffMs = request.Options.TryGetValue(BackoffMsOptionKey, out var rBackoff) ? rBackoff : BackoffMs;
        var effectiveIdempotentOnly = request.Options.TryGetValue(IdempotentOnlyOptionKey, out var rIdem) ? rIdem : IdempotentOnly;
        var effectiveRetryableCodes = request.Options.TryGetValue(RetryableStatusCodesOptionKey, out var rCodes) && rCodes is { Count: > 0 }
            ? rCodes
            : RetryableStatusCodes;

        var isIdempotent = IdempotentMethods.Contains(request.Method.Method);
        if (effectiveMaxRetries <= 0 || (effectiveIdempotentOnly && !isIdempotent) || request.Content is not null)
        {
            // Unsafe methods (POST, PATCH) or requests with unbuffered body streams bypass retry policy
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var attempts = 0;
        while (true)
        {
            attempts++;
            using var attemptRequest = attempts == 1 ? null : CloneRequestWithoutContent(request);
            var activeRequest = attemptRequest ?? request;

            try
            {
                var response = await base.SendAsync(activeRequest, cancellationToken).ConfigureAwait(false);

                if (attempts <= effectiveMaxRetries && effectiveRetryableCodes.Contains((int)response.StatusCode))
                {
                    response.Dispose();

                    if (effectiveBackoffMs > 0)
                    {
                        var delayMs = ComputeExponentialBackoffMs(effectiveBackoffMs, attempts);
                        await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                    }

                    continue;
                }

                return response;
            }
            catch (HttpRequestException) when (attempts <= effectiveMaxRetries)
            {
                if (effectiveBackoffMs > 0)
                {
                    var delayMs = ComputeExponentialBackoffMs(effectiveBackoffMs, attempts);
                    await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    private static int ComputeExponentialBackoffMs(int baseBackoffMs, int attempt)
    {
        var shift = Math.Clamp(attempt - 1, 0, 10);
        var delay = (long)baseBackoffMs * (1L << shift);
        return (int)Math.Min(delay, 30_000L);
    }

    private static HttpRequestMessage CloneRequestWithoutContent(HttpRequestMessage request)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy
        };

        foreach (var header in request.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        foreach (var option in request.Options)
        {
            clone.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
        }

        return clone;
    }
}
