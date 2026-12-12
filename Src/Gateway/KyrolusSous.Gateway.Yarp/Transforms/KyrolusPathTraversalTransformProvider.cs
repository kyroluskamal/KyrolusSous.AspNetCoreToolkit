namespace KyrolusSous.Gateway.Yarp.Transforms;

/// <summary>
/// YARP transform provider that defends against Path Traversal and Null-Byte Injection attacks (CWE-22 / CWE-20)
/// by validating inbound request paths before routing to backend services.
/// </summary>
public sealed class KyrolusPathTraversalTransformProvider : ITransformProvider
{
    private static readonly byte[] BadRequestBytes =
        """{"type":"https://httpstatuses.com/400","title":"Bad Request","status":400,"detail":"Path traversal or invalid characters detected in the request path or query."}"""u8.ToArray();

    /// <inheritdoc />
    public void ValidateRoute(TransformRouteValidationContext context) { }

    /// <inheritdoc />
    public void ValidateCluster(TransformClusterValidationContext context) { }

    /// <summary>
    /// Attaches the path traversal security transform to the YARP transform pipeline.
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
            var rawPath = request.Path.Value;
            var queryString = request.QueryString.Value;

            var isTraversal = ContainsPathTraversal(rawPath) || ContainsPathTraversal(queryString);
            if (!isTraversal && request.QueryString.HasValue)
            {
                foreach (var (qKey, qValues) in request.Query)
                {
                    if (ContainsPathTraversal(qKey))
                    {
                        isTraversal = true;
                        break;
                    }

                    for (var i = 0; i < qValues.Count; i++)
                    {
                        if (ContainsPathTraversal(qValues[i]))
                        {
                            isTraversal = true;
                            break;
                        }
                    }

                    if (isTraversal) break;
                }
            }

            if (isTraversal)
            {
                KyrolusCorrelationTransformProvider.MarkShortCircuited(transformContext.HttpContext);
                transformContext.HttpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
                transformContext.HttpContext.Response.ContentType = "application/problem+json";
                await transformContext.HttpContext.Response.Body.WriteAsync(BadRequestBytes, transformContext.HttpContext.RequestAborted).ConfigureAwait(false);
            }
        });
    }

    internal static bool ContainsPathTraversal(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        const int maxDecodeIterations = 5;
        var current = path;

        for (var iteration = 0; iteration < maxDecodeIterations; iteration++)
        {
            if (MatchesTraversalPatterns(current))
            {
                return true;
            }

            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(current);
            }
            catch (UriFormatException)
            {
                return true;
            }

            if (string.Equals(decoded, current, StringComparison.Ordinal))
            {
                return false;
            }

            current = decoded;
        }

        // Reject if traversal pattern exists at final layer OR if excessive nested percent-encoding continues changing
        if (MatchesTraversalPatterns(current))
        {
            return true;
        }

        try
        {
            return !string.Equals(Uri.UnescapeDataString(current), current, StringComparison.Ordinal);
        }
        catch (UriFormatException)
        {
            return true;
        }
    }

    private static bool MatchesTraversalPatterns(string value)
    {
        // 1. Defend against Null-Byte Injection (%00, \0)
        if (value.Contains('\0') || value.Contains("%00", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 2. Defend against raw unnormalized dot-segment traversals (path and query boundaries)
        if (value.Contains("/../", StringComparison.Ordinal) ||
            value.EndsWith("/..", StringComparison.Ordinal) ||
            value.StartsWith("../", StringComparison.Ordinal) ||
            string.Equals(value, "..", StringComparison.Ordinal) ||
            value.Contains("=../", StringComparison.Ordinal) ||
            value.Contains("?../", StringComparison.Ordinal) ||
            value.Contains("&../", StringComparison.Ordinal) ||
            value.Contains("/..&", StringComparison.Ordinal) ||
            value.Contains("=..&", StringComparison.Ordinal) ||
            value.EndsWith("=..", StringComparison.Ordinal) ||
            value.EndsWith("?..", StringComparison.Ordinal))
        {
            return true;
        }

        // 3. Defend against encoded dot segments and mixed slash encodings (..%2f, %2e%2e, ..%5c)
        if (value.Contains("..%2f", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("..%5c", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("%2f..", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("%5c..", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("%2e%2e", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("%2e.", StringComparison.OrdinalIgnoreCase) ||
            value.Contains(".%2e", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 4. Defend against Windows/IIS backslash traversal bypasses
        if (value.Contains(@"\..\") || value.EndsWith(@"\..") || value.Contains(@"\"))
        {
            return true;
        }

        // 5. Defend against Semicolon / Matrix Parameter Traversal bypasses (CVE-2020-5410 / CVE-2018-1271)
        if (value.Contains("..;", StringComparison.OrdinalIgnoreCase) ||
            value.Contains(";..", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("/..;/", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("/;../", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("/.;/", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("..%3b", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("%3b..", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }
}
