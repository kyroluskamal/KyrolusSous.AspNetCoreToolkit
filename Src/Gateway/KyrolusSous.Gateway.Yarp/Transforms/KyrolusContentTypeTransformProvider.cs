using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace KyrolusSous.Gateway.Yarp.Transforms;

/// <summary>
/// YARP transform provider that enforces Content-Type whitelist filtering on gateway routes.
/// Defends against XXE, Deserialization, and unexpected payload attacks by rejecting unsupported media types with HTTP 415.
/// </summary>
public sealed class KyrolusContentTypeTransformProvider : ITransformProvider
{
    private static readonly byte[] UnsupportedMediaTypeBytes =
        """{"type":"https://httpstatuses.com/415","title":"Unsupported Media Type","status":415,"detail":"The request content type is not supported."}"""u8.ToArray();

    /// <inheritdoc />
    public void ValidateRoute(TransformRouteValidationContext context)
    {
        if (context.Route.Metadata?.TryGetValue(KyrolusGatewayMetadataKeys.ContentType.Allowed, out var raw) == true && !string.IsNullOrWhiteSpace(raw))
        {
            var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var part in parts)
            {
                var slashIndex = part.IndexOf('/');
                if (slashIndex <= 0 || slashIndex >= part.Length - 1)
                {
                    context.Errors.Add(new ArgumentException($"Route '{context.Route.RouteId}' has invalid MIME type in '{KyrolusGatewayMetadataKeys.ContentType.Allowed}': '{part}'. Expected format 'type/subtype'."));
                }
            }
        }
    }

    /// <inheritdoc />
    public void ValidateCluster(TransformClusterValidationContext context) { }

    /// <summary>
    /// Attaches the Content-Type validation transform to the YARP transform pipeline if allowed content types are configured in route metadata.
    /// </summary>
    /// <param name="context">The transform builder context.</param>
    public void Apply(TransformBuilderContext context)
    {
        var metadata = context.Route?.Metadata;
        if (metadata is null || !metadata.TryGetValue(KyrolusGatewayMetadataKeys.ContentType.Allowed, out var allowedRaw) || string.IsNullOrWhiteSpace(allowedRaw))
        {
            return;
        }

        var allowedTypes = allowedRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (allowedTypes.Length == 0)
        {
            return;
        }

        context.AddRequestTransform(async transformContext =>
        {
            if (KyrolusCorrelationTransformProvider.IsShortCircuited(transformContext.HttpContext))
            {
                return;
            }

            var request = transformContext.HttpContext.Request;
            var contentTypeHeaders = request.Headers.ContentType;
            var bodyDetection = transformContext.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>();

            // Check HTTP/1.1 framing indicators, HTTP/2 & HTTP/3 body detection, and explicit Content-Type headers
            var hasContent = (request.ContentLength is > 0) ||
                             request.Headers.ContainsKey("Transfer-Encoding") ||
                             bodyDetection?.CanHaveBody == true ||
                             contentTypeHeaders.Count > 0;

            if (!hasContent)
            {
                return;
            }

            // Reject duplicate Content-Type headers to prevent parser differentials
            if (contentTypeHeaders.Count != 1 || !IsAllowedContentType(contentTypeHeaders[0], allowedTypes))
            {
                KyrolusCorrelationTransformProvider.MarkShortCircuited(transformContext.HttpContext);
                transformContext.HttpContext.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                transformContext.HttpContext.Response.ContentType = "application/problem+json";
                await transformContext.HttpContext.Response.Body.WriteAsync(UnsupportedMediaTypeBytes, transformContext.HttpContext.RequestAborted).ConfigureAwait(false);
            }
        });
    }

    private static bool IsAllowedContentType(string? contentType, string[] allowedTypes)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        if (!MediaTypeHeaderValue.TryParse(contentType, out var parsed) || !parsed.MediaType.HasValue)
        {
            return false;
        }

        var mime = parsed.MediaType.Value;
        return allowedTypes.Any(allowed => string.Equals(mime, allowed, StringComparison.OrdinalIgnoreCase));
    }
}
