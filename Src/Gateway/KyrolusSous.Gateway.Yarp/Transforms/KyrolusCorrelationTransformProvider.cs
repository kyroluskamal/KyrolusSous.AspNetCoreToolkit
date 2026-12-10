namespace KyrolusSous.Gateway.Yarp.Transforms;

/// <summary>
/// YARP transform provider that enforces distributed tracing by propagating or generating an <c>X-Correlation-ID</c> header on upstream proxy requests.
/// </summary>
/// <remarks>
/// <para>
/// <b>Distributed Tracing Role:</b><br/>
/// Every HTTP request passing through the API Gateway requires a unique correlation identifier to track the request
/// across multiple downstream microservices and log aggregation systems (Seq, OpenTelemetry, Serilog).
/// If the inbound request already contains an <c>X-Correlation-ID</c>, it is preserved; otherwise, a new unique 32-character GUID is generated.
/// </para>
/// </remarks>
public sealed class KyrolusCorrelationTransformProvider : ITransformProvider
{
    private const string HeaderName = "X-Correlation-ID";
    internal const string CorrelationContextItemKey = "KyrolusCorrelationId";
    internal const string ShortCircuitItemKey = "Kyrolus:ShortCircuited";

    internal static bool IsShortCircuited(HttpContext httpContext) =>
        httpContext.Response.HasStarted || httpContext.Items.ContainsKey(ShortCircuitItemKey);

    internal static void MarkShortCircuited(HttpContext httpContext) =>
        httpContext.Items[ShortCircuitItemKey] = true;

    /// <inheritdoc />
    public void ValidateRoute(TransformRouteValidationContext context) { }

    /// <inheritdoc />
    public void ValidateCluster(TransformClusterValidationContext context) { }

    /// <summary>
    /// Attaches the correlation ID request and response transforms to the YARP transform pipeline.
    /// </summary>
    /// <param name="context">The transform builder context.</param>
    public void Apply(TransformBuilderContext context)
    {
        var metadata = context.Route?.Metadata;
        int? routeMaxRetries = metadata != null &&
                              metadata.TryGetValue(KyrolusGatewayMetadataKeys.Retry.MaxRetries, out var maxRStr) &&
                              int.TryParse(maxRStr, System.Globalization.CultureInfo.InvariantCulture, out var parsedMaxR) &&
                              parsedMaxR >= 0
            ? parsedMaxR
            : null;

        int? routeBackoffMs = metadata != null &&
                              metadata.TryGetValue(KyrolusGatewayMetadataKeys.Retry.BackoffMs, out var backoffStr) &&
                              int.TryParse(backoffStr, System.Globalization.CultureInfo.InvariantCulture, out var parsedBackoff) &&
                              parsedBackoff >= 0
            ? parsedBackoff
            : null;

        bool? routeIdempotentOnly = metadata != null &&
                                    metadata.TryGetValue(KyrolusGatewayMetadataKeys.Retry.IdempotentOnly, out var idemStr) &&
                                    bool.TryParse(idemStr, out var parsedIdem)
            ? parsedIdem
            : null;

        HashSet<int>? routeRetryableCodes = null;
        if (metadata != null &&
            metadata.TryGetValue(KyrolusGatewayMetadataKeys.Retry.RetryableStatusCodes, out var codesStr) &&
            !string.IsNullOrWhiteSpace(codesStr))
        {
            var parsedCodes = new HashSet<int>();
            foreach (var part in codesStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, System.Globalization.CultureInfo.InvariantCulture, out var code))
                {
                    parsedCodes.Add(code);
                }
            }
            if (parsedCodes.Count > 0)
            {
                routeRetryableCodes = parsedCodes;
            }
        }

        context.AddRequestTransform(transformContext =>
        {
            if (IsShortCircuited(transformContext.HttpContext))
            {
                return ValueTask.CompletedTask;
            }

            if (routeMaxRetries.HasValue)
            {
                transformContext.ProxyRequest.Options.Set(Resilience.KyrolusFailoverHttpMessageHandler.MaxRetriesOptionKey, routeMaxRetries.Value);
            }
            if (routeBackoffMs.HasValue)
            {
                transformContext.ProxyRequest.Options.Set(Resilience.KyrolusFailoverHttpMessageHandler.BackoffMsOptionKey, routeBackoffMs.Value);
            }
            if (routeIdempotentOnly.HasValue)
            {
                transformContext.ProxyRequest.Options.Set(Resilience.KyrolusFailoverHttpMessageHandler.IdempotentOnlyOptionKey, routeIdempotentOnly.Value);
            }
            if (routeRetryableCodes != null)
            {
                transformContext.ProxyRequest.Options.Set(Resilience.KyrolusFailoverHttpMessageHandler.RetryableStatusCodesOptionKey, routeRetryableCodes);
            }

            var rawHeader = transformContext.HttpContext.Request.Headers[HeaderName].ToString();
            if (!IsValidCorrelationId(rawHeader))
            {
                var requestId = transformContext.HttpContext.Request.Headers["X-Request-ID"].ToString();
                rawHeader = IsValidCorrelationId(requestId) ? requestId : null;
            }

            var correlationId = rawHeader
                ?? System.Diagnostics.Activity.Current?.TraceId.ToString()
                ?? Guid.NewGuid().ToString("N");

            transformContext.HttpContext.Items[CorrelationContextItemKey] = correlationId;

            transformContext.ProxyRequest.Headers.Remove(HeaderName);
            transformContext.ProxyRequest.Headers.Add(HeaderName, correlationId);
            return ValueTask.CompletedTask;
        });

        context.AddResponseTransform(transformContext =>
        {
            if (transformContext.HttpContext.Response.HasStarted)
            {
                return ValueTask.CompletedTask;
            }

            if (transformContext.HttpContext.Items.TryGetValue(CorrelationContextItemKey, out var val) && val is string correlationId)
            {
                transformContext.HttpContext.Response.Headers[HeaderName] = correlationId;
            }
            return ValueTask.CompletedTask;
        });
    }

    internal static bool IsValidCorrelationId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64)
        {
            return false;
        }

        return value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');
    }
}
