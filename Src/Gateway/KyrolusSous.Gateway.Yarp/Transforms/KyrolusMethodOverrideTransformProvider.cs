namespace KyrolusSous.Gateway.Yarp.Transforms;

/// <summary>
/// YARP transform provider that defends against HTTP Method Spoofing and Verb Tampering (CWE-287 / CWE-654)
/// by stripping untrusted method override headers or strictly validating them against declared route methods.
/// </summary>
public sealed class KyrolusMethodOverrideTransformProvider : ITransformProvider
{
    private static readonly byte[] MethodNotAllowedBytes =
        """{"type":"https://httpstatuses.com/405","title":"Method Not Allowed","status":405,"detail":"The specified HTTP method override is not allowed for this route."}"""u8.ToArray();

    private static readonly string[] OverrideHeaderNames =
    [
        "X-HTTP-Method-Override",
        "X-HTTP-Method",
        "X-Method-Override"
    ];

    /// <inheritdoc />
    public void ValidateRoute(TransformRouteValidationContext context)
    {
        if (context.Route.Metadata?.TryGetValue(KyrolusGatewayMetadataKeys.MethodOverride.Allowed, out var val) == true &&
            !string.IsNullOrWhiteSpace(val) &&
            !bool.TryParse(val, out _))
        {
            context.Errors.Add(new ArgumentException($"Route '{context.Route.RouteId}' has invalid metadata '{KyrolusGatewayMetadataKeys.MethodOverride.Allowed}' value '{val}'. Expected 'true' or 'false'."));
        }

        if (context.Route.Metadata?.TryGetValue(KyrolusGatewayMetadataKeys.Verbs.BlockDangerous, out var blockVal) == true &&
            !string.IsNullOrWhiteSpace(blockVal) &&
            !bool.TryParse(blockVal, out _))
        {
            context.Errors.Add(new ArgumentException($"Route '{context.Route.RouteId}' has invalid metadata '{KyrolusGatewayMetadataKeys.Verbs.BlockDangerous}' value '{blockVal}'. Expected 'true' or 'false'."));
        }
    }

    /// <inheritdoc />
    public void ValidateCluster(TransformClusterValidationContext context) { }

    /// <summary>
    /// Attaches the method override security transform to the YARP transform pipeline.
    /// </summary>
    /// <param name="context">The transform builder context.</param>
    public void Apply(TransformBuilderContext context)
    {
        var metadata = context.Route?.Metadata;
        var allowOverride = IsOverrideAllowed(metadata);
        var blockDangerous = IsBlockDangerousEnabled(metadata);
        var streamingEnabled = IsStreamingEnabled(metadata);
        var allowedMethods = context.Route?.Match.Methods;

        context.AddRequestTransform(async transformContext =>
        {
            if (KyrolusCorrelationTransformProvider.IsShortCircuited(transformContext.HttpContext))
            {
                return;
            }

            if (streamingEnabled)
            {
                transformContext.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
                transformContext.HttpContext.Response.Headers["X-Accel-Buffering"] = "no";
            }

            // Defend against Cross-Site Tracing (XST - CWE-693) and unauthorized proxy tunneling
            if (blockDangerous && IsDangerousVerb(transformContext.HttpContext.Request.Method))
            {
                await WriteMethodNotAllowedAsync(transformContext.HttpContext).ConfigureAwait(false);
                return;
            }

            await ProcessMethodOverrideAsync(transformContext, allowOverride, blockDangerous, allowedMethods).ConfigureAwait(false);
        });
    }

    private static bool IsOverrideAllowed(IReadOnlyDictionary<string, string>? metadata) =>
        metadata != null &&
        metadata.TryGetValue(KyrolusGatewayMetadataKeys.MethodOverride.Allowed, out var val) &&
        bool.TryParse(val, out var isAllowed) && isAllowed;

    private static bool IsBlockDangerousEnabled(IReadOnlyDictionary<string, string>? metadata) =>
        metadata is null ||
        !metadata.TryGetValue(KyrolusGatewayMetadataKeys.Verbs.BlockDangerous, out var val) ||
        !bool.TryParse(val, out var isBlocked) ||
        isBlocked;

    private static bool IsStreamingEnabled(IReadOnlyDictionary<string, string>? metadata) =>
        metadata != null &&
        metadata.TryGetValue(KyrolusGatewayMetadataKeys.Streaming.Enabled, out var val) &&
        bool.TryParse(val, out var isStreaming) && isStreaming;

    private static readonly string[] DefaultAllowedOverrideTargets =
    [
        "PUT",
        "PATCH",
        "DELETE"
    ];

    private static async ValueTask ProcessMethodOverrideAsync(
        RequestTransformContext transformContext,
        bool allowOverride,
        bool blockDangerous,
        IReadOnlyList<string>? allowedMethods)
    {
        var overrideMethod = ExtractAndStripOverrideHeaders(transformContext);
        if (string.IsNullOrWhiteSpace(overrideMethod))
        {
            return;
        }

        overrideMethod = overrideMethod.Trim().ToUpperInvariant();

        if (blockDangerous && IsDangerousVerb(overrideMethod))
        {
            await WriteMethodNotAllowedAsync(transformContext.HttpContext).ConfigureAwait(false);
            return;
        }

        if (!allowOverride)
        {
            return;
        }

        // Only POST requests may carry method override headers (prevents GET/HEAD mutation smuggling & cache poisoning)
        if (!HttpMethods.IsPost(transformContext.HttpContext.Request.Method) ||
            !IsValidHttpMethodToken(overrideMethod) ||
            !DefaultAllowedOverrideTargets.Contains(overrideMethod, StringComparer.OrdinalIgnoreCase) ||
            IsMethodDisallowed(overrideMethod, allowedMethods))
        {
            await WriteMethodNotAllowedAsync(transformContext.HttpContext).ConfigureAwait(false);
            return;
        }

        transformContext.ProxyRequest.Method = new HttpMethod(overrideMethod);
    }

    private static bool IsValidHttpMethodToken(string method)
    {
        if (string.IsNullOrEmpty(method) || method.Length > 16)
        {
            return false;
        }

        for (var i = 0; i < method.Length; i++)
        {
            var c = method[i];
            if (!char.IsAsciiLetter(c))
            {
                return false;
            }
        }

        return true;
    }

    private static string? ExtractAndStripOverrideHeaders(RequestTransformContext transformContext)
    {
        var request = transformContext.HttpContext.Request;
        string? overrideMethod = null;
        for (var i = 0; i < OverrideHeaderNames.Length; i++)
        {
            var hName = OverrideHeaderNames[i];
            if (request.Headers.TryGetValue(hName, out var values) && values.Count > 0)
            {
                overrideMethod ??= values[0];
                transformContext.ProxyRequest.Headers.Remove(hName);
            }
        }
        return overrideMethod;
    }

    private static bool IsMethodDisallowed(string method, IReadOnlyList<string>? allowedMethods) =>
        allowedMethods is { Count: > 0 } && !allowedMethods.Contains(method, StringComparer.OrdinalIgnoreCase);

    private static async Task WriteMethodNotAllowedAsync(HttpContext httpContext)
    {
        KyrolusCorrelationTransformProvider.MarkShortCircuited(httpContext);
        httpContext.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        httpContext.Response.ContentType = "application/problem+json";
        await httpContext.Response.Body.WriteAsync(MethodNotAllowedBytes, httpContext.RequestAborted).ConfigureAwait(false);
    }

    private static bool IsDangerousVerb(string method) =>
        string.Equals(method, "TRACE", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(method, "TRACK", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(method, "CONNECT", StringComparison.OrdinalIgnoreCase);
}
