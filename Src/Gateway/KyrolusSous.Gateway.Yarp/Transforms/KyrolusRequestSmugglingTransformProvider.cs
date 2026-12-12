namespace KyrolusSous.Gateway.Yarp.Transforms;

/// <summary>
/// YARP transform provider that defends against HTTP Request Smuggling attacks (CWE-444 / RFC 7230 § 3.3.3 / RFC 9112 § 6.1)
/// by detecting conflicting or duplicate content length and transfer-encoding headers before proxying to backend services.
/// </summary>
public sealed class KyrolusRequestSmugglingTransformProvider : ITransformProvider
{
    private static readonly byte[] RequestSmugglingProblemBytes =
        """{"type":"https://httpstatuses.com/400","title":"Bad Request","status":400,"detail":"Conflicting or duplicate content transfer headers detected (HTTP Request Smuggling defense)."}"""u8.ToArray();

    /// <inheritdoc />
    public void ValidateRoute(TransformRouteValidationContext context) { }

    /// <inheritdoc />
    public void ValidateCluster(TransformClusterValidationContext context) { }

    /// <summary>
    /// Attaches the request smuggling detection transform to the YARP transform pipeline.
    /// </summary>
    /// <param name="context">The transform builder context.</param>
    public void Apply(TransformBuilderContext context)
    {
        context.AddRequestTransform(async transformContext =>
        {
            if (KyrolusCorrelationTransformProvider.IsShortCircuited(transformContext.HttpContext))
            {
                return;
            }

            var request = transformContext.HttpContext.Request;
            var headers = request.Headers;

            if (IsRequestSmugglingAttempt(headers))
            {
                KyrolusCorrelationTransformProvider.MarkShortCircuited(transformContext.HttpContext);
                transformContext.HttpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
                transformContext.HttpContext.Response.ContentType = "application/problem+json";
                await transformContext.HttpContext.Response.Body.WriteAsync(
                    RequestSmugglingProblemBytes,
                    transformContext.HttpContext.RequestAborted).ConfigureAwait(false);
            }
        });
    }

    /// <summary>
    /// Inspects the HTTP request headers for HTTP Request Smuggling anomalies.
    /// </summary>
    internal static bool IsRequestSmugglingAttempt(IHeaderDictionary headers)
    {
        // 1. Conflicting Transfer-Encoding AND Content-Length headers (CL.TE / TE.CL attack vector)
        var hasTransferEncoding = headers.TryGetValue("Transfer-Encoding", out var teValues) && teValues.Count > 0;
        var hasContentLength = headers.TryGetValue("Content-Length", out var clValues) && clValues.Count > 0;

        if (hasTransferEncoding && hasContentLength)
        {
            return true;
        }

        // 2. Multiple or comma-separated differing/invalid Content-Length headers (RFC 9112 § 6.3)
        if (hasContentLength)
        {
            long? canonicalLength = null;
            for (var i = 0; i < clValues.Count; i++)
            {
                var raw = clValues[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return true;
                }

                var parts = raw.Split(',', StringSplitOptions.TrimEntries);
                for (var j = 0; j < parts.Length; j++)
                {
                    var part = parts[j];
                    if (string.IsNullOrEmpty(part) ||
                        !long.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsedLength))
                    {
                        return true;
                    }

                    if (canonicalLength is null)
                    {
                        canonicalLength = parsedLength;
                    }
                    else if (canonicalLength.Value != parsedLength)
                    {
                        return true;
                    }
                }
            }
        }

        // 3. Obfuscated, duplicate, or non-chunked Transfer-Encoding headers (e.g. "chunked, chunked", "identity", "gzip, chunked")
        if (hasTransferEncoding)
        {
            if (teValues.Count != 1)
            {
                return true;
            }

            var val = teValues[0];
            if (string.IsNullOrWhiteSpace(val) ||
                val.Contains('\0') ||
                val.Contains('\r') ||
                val.Contains('\n') ||
                !string.Equals(val.Trim(), "chunked", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
