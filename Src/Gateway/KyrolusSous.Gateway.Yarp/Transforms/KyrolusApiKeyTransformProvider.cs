namespace KyrolusSous.Gateway.Yarp.Transforms;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using KyrolusSous.Gateway.Abstractions;

/// <summary>
/// YARP transform provider that enforces API key authentication at the edge perimeter.
/// Validates incoming API keys against a static allowlist or dynamic <see cref="IKyrolusApiKeyValidator"/>,
/// short-circuiting unauthorized requests with HTTP 401 ProblemDetails before reaching backend services.
/// </summary>
public sealed class KyrolusApiKeyTransformProvider : ITransformProvider
{
    private const string DefaultHeaderName = "X-Api-Key";

    private static readonly byte[] MissingKeyPayloadBytes = JsonSerializer.SerializeToUtf8Bytes(new
    {
        type = "https://httpstatuses.com/401",
        title = "Unauthorized",
        status = StatusCodes.Status401Unauthorized,
        detail = "Missing required API key header or query parameter."
    });

    private static readonly byte[] InvalidKeyPayloadBytes = JsonSerializer.SerializeToUtf8Bytes(new
    {
        type = "https://httpstatuses.com/401",
        title = "Unauthorized",
        status = StatusCodes.Status401Unauthorized,
        detail = "Invalid or revoked API key."
    });

    /// <inheritdoc />
    public void ValidateRoute(TransformRouteValidationContext context)
    {
        var metadata = context.Route?.Metadata;
        if (metadata is null)
        {
            return;
        }

        if (metadata.TryGetValue(KyrolusGatewayMetadataKeys.ApiKey.Required, out var req) &&
            string.Equals(req, "true", StringComparison.OrdinalIgnoreCase))
        {
            if (metadata.TryGetValue(KyrolusGatewayMetadataKeys.ApiKey.HeaderName, out var header) &&
                string.IsNullOrWhiteSpace(header))
            {
                context.Errors.Add(new ArgumentException($"Route '{context.Route?.RouteId}' specifies an empty API key header name."));
            }

            if (metadata.TryGetValue(KyrolusGatewayMetadataKeys.ApiKey.AllowQueryParameter, out var allowQuery) &&
                !string.IsNullOrWhiteSpace(allowQuery) &&
                !bool.TryParse(allowQuery, out _))
            {
                context.Errors.Add(new ArgumentException($"Route '{context.Route?.RouteId}' has invalid metadata '{KyrolusGatewayMetadataKeys.ApiKey.AllowQueryParameter}' value '{allowQuery}'. Expected 'true' or 'false'."));
            }
        }
    }

    /// <inheritdoc />
    public void ValidateCluster(TransformClusterValidationContext context) { }

    /// <summary>
    /// Attaches API key validation transform if configured in route metadata.
    /// </summary>
    /// <param name="context">The transform builder context.</param>
    public void Apply(TransformBuilderContext context)
    {
        var metadata = context.Route?.Metadata;
        if (metadata is null)
        {
            return;
        }

        if (!metadata.TryGetValue(KyrolusGatewayMetadataKeys.ApiKey.Required, out var required) ||
            !string.Equals(required, "true", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var headerName = metadata.TryGetValue(KyrolusGatewayMetadataKeys.ApiKey.HeaderName, out var customHeader) && !string.IsNullOrWhiteSpace(customHeader)
            ? customHeader
            : DefaultHeaderName;

        // Fail-closed by default: API keys in URL query strings are disabled unless explicitly opted in
        var allowQueryParameter = metadata.TryGetValue(KyrolusGatewayMetadataKeys.ApiKey.AllowQueryParameter, out var allowQueryRaw) &&
                                  bool.TryParse(allowQueryRaw, out var parsedAllowQuery) &&
                                  parsedAllowQuery;

        byte[][]? allowedKeyHashes = null;
        if (metadata.TryGetValue(KyrolusGatewayMetadataKeys.ApiKey.AllowedKeys, out var rawAllowed) && !string.IsNullOrWhiteSpace(rawAllowed))
        {
            var splitKeys = rawAllowed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (splitKeys.Length > 0)
            {
                allowedKeyHashes = splitKeys.Select(k => SHA256.HashData(Encoding.UTF8.GetBytes(k))).ToArray();
            }
        }

        context.AddRequestTransform(async transformContext =>
        {
            if (KyrolusCorrelationTransformProvider.IsShortCircuited(transformContext.HttpContext))
            {
                return;
            }

            var request = transformContext.HttpContext.Request;

            // 1. Extract API key from custom/default header (reject duplicate headers)
            string? providedKey = null;
            if (request.Headers.TryGetValue(headerName, out var headerValues) && headerValues.Count > 0)
            {
                if (headerValues.Count > 1)
                {
                    await RejectWithUnauthorizedAsync(transformContext.HttpContext, InvalidKeyPayloadBytes).ConfigureAwait(false);
                    return;
                }

                providedKey = headerValues[0];
            }

            // 2. Fallback to query parameter (only when explicitly allowed; reject duplicate parameters)
            if (allowQueryParameter && string.IsNullOrWhiteSpace(providedKey))
            {
                if (request.Query.TryGetValue(headerName, out var queryValues) && queryValues.Count > 0)
                {
                    if (queryValues.Count > 1)
                    {
                        await RejectWithUnauthorizedAsync(transformContext.HttpContext, InvalidKeyPayloadBytes).ConfigureAwait(false);
                        return;
                    }

                    providedKey = queryValues[0];
                }
                else if (request.Query.TryGetValue("apiKey", out var apiKeyValues) && apiKeyValues.Count > 0)
                {
                    if (apiKeyValues.Count > 1)
                    {
                        await RejectWithUnauthorizedAsync(transformContext.HttpContext, InvalidKeyPayloadBytes).ConfigureAwait(false);
                        return;
                    }

                    providedKey = apiKeyValues[0];
                }
                else if (request.Query.TryGetValue("api_key", out var apiKeySnakeValues) && apiKeySnakeValues.Count > 0)
                {
                    if (apiKeySnakeValues.Count > 1)
                    {
                        await RejectWithUnauthorizedAsync(transformContext.HttpContext, InvalidKeyPayloadBytes).ConfigureAwait(false);
                        return;
                    }

                    providedKey = apiKeySnakeValues[0];
                }
            }

            // If completely missing -> 401
            if (string.IsNullOrWhiteSpace(providedKey))
            {
                await RejectWithUnauthorizedAsync(transformContext.HttpContext, MissingKeyPayloadBytes).ConfigureAwait(false);
                return;
            }

            // 3. Check against static allowlist if configured (length-hiding constant-time SHA-256 comparison)
            if (allowedKeyHashes is { Length: > 0 })
            {
                Span<byte> providedHash = stackalloc byte[32];
                SHA256.HashData(Encoding.UTF8.GetBytes(providedKey), providedHash);
                var matched = false;

                for (var i = 0; i < allowedKeyHashes.Length; i++)
                {
                    if (CryptographicOperations.FixedTimeEquals(providedHash, allowedKeyHashes[i]))
                    {
                        matched = true;
                    }
                }

                if (matched)
                {
                    StripApiKeyCredentials(transformContext, headerName);
                    return; // Key is valid, allow request to proceed
                }
            }

            // 4. Check against dynamic validator if registered in DI
            var validator = transformContext.HttpContext.RequestServices?.GetService<IKyrolusApiKeyValidator>();
            if (validator != null)
            {
                var isValid = await validator.ValidateAsync(providedKey, transformContext.HttpContext, transformContext.HttpContext.RequestAborted).ConfigureAwait(false);
                if (isValid)
                {
                    StripApiKeyCredentials(transformContext, headerName);
                    return; // Dynamic validator accepted key, allow request to proceed
                }
            }

            // Neither static allowlist nor dynamic validator validated the key -> 401
            await RejectWithUnauthorizedAsync(transformContext.HttpContext, InvalidKeyPayloadBytes).ConfigureAwait(false);
        });
    }

    private static void StripApiKeyCredentials(RequestTransformContext transformContext, string headerName)
    {
        transformContext.ProxyRequest.Headers.Remove(headerName);
        if (transformContext.Query?.Collection is not null)
        {
            transformContext.Query.Collection.Remove(headerName);
            transformContext.Query.Collection.Remove("apiKey");
            transformContext.Query.Collection.Remove("api_key");
        }
    }

    private static async Task RejectWithUnauthorizedAsync(HttpContext httpContext, byte[] payload)
    {
        KyrolusCorrelationTransformProvider.MarkShortCircuited(httpContext);
        var response = httpContext.Response;
        response.StatusCode = StatusCodes.Status401Unauthorized;
        response.ContentType = "application/problem+json";
        await response.Body.WriteAsync(payload, httpContext.RequestAborted).ConfigureAwait(false);
    }
}
