namespace KyrolusSous.Gateway.Yarp.Diagnostics;

using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

/// <summary>
/// High-performance ASP.NET Core middleware that records structured access logs and OpenTelemetry metrics for requests traversing the API gateway.
/// Tracks real-time request counts (<c>gateway.requests.total</c>) and request duration histograms (<c>gateway.requests.duration_ms</c>).
/// </summary>
public sealed class KyrolusGatewayAccessLoggingMiddleware
{
    private static readonly Meter GatewayMeter = new("KyrolusSous.Gateway", "1.0.0");
    private static readonly Counter<long> RequestCounter = GatewayMeter.CreateCounter<long>(
        "gateway.requests.total",
        "requests",
        "Total number of HTTP requests processed by the API gateway.");
    private static readonly Histogram<double> DurationHistogram = GatewayMeter.CreateHistogram<double>(
        "gateway.requests.duration_ms",
        "ms",
        "Latency distribution of requests handled by the API gateway in milliseconds.");

    private readonly RequestDelegate _next;
    private readonly ILogger<KyrolusGatewayAccessLoggingMiddleware> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="KyrolusGatewayAccessLoggingMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next middleware in the pipeline.</param>
    /// <param name="logger">The logger instance.</param>
    public KyrolusGatewayAccessLoggingMiddleware(
        RequestDelegate next,
        ILogger<KyrolusGatewayAccessLoggingMiddleware> logger)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(logger);
        _next = next;
        _logger = logger;
    }

    /// <summary>
    /// Invokes the middleware to time and record access logging and OpenTelemetry metrics for the request.
    /// </summary>
    /// <param name="context">The incoming HTTP context.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var startTimestamp = Stopwatch.GetTimestamp();

        try
        {
            await _next(context).ConfigureAwait(false);
        }
        finally
        {
            var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            RecordAccessAndMetrics(context, elapsedMs);
        }
    }

    private void RecordAccessAndMetrics(HttpContext context, double elapsedMs)
    {
        var request = context.Request;
        var response = context.Response;

        var proxyFeature = context.Features.Get<IReverseProxyFeature>();
        var routeId = proxyFeature?.Route?.Config.RouteId ?? "unknown";
        var clusterId = proxyFeature?.Cluster?.Config.ClusterId ?? "unknown";
        var destinationAddress = proxyFeature?.ProxiedDestination?.Model.Config.Address ?? "edge";

        var method = SanitizeLogValue(request.Method);
        var metricMethod = NormalizeMetricHttpMethod(request.Method);
        var path = SanitizeLogValue(request.Path.Value ?? "/");
        var statusCode = response.StatusCode;
        var clientIp = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        string correlationId;
        if (context.Items.TryGetValue(KyrolusCorrelationTransformProvider.CorrelationContextItemKey, out var cleanItem) &&
            cleanItem is string sanitizedId &&
            !string.IsNullOrWhiteSpace(sanitizedId))
        {
            correlationId = sanitizedId;
        }
        else if (context.Request.Headers.TryGetValue("X-Correlation-Id", out var corrHeader) &&
                 corrHeader.Count > 0 &&
                 KyrolusCorrelationTransformProvider.IsValidCorrelationId(corrHeader[0]))
        {
            correlationId = corrHeader[0]!;
        }
        else
        {
            correlationId = context.TraceIdentifier;
        }

        // 1. Structured Access Log
        if (statusCode >= 500)
        {
            _logger.LogWarning(
                "Gateway {HttpMethod} {Path} -> Status: {StatusCode} | Duration: {DurationMs:F2}ms | Route: {RouteId} | Cluster: {ClusterId} | Destination: {DestinationAddress} | Client: {ClientIp} | Correlation: {CorrelationId}",
                method, path, statusCode, elapsedMs, routeId, clusterId, destinationAddress, clientIp, correlationId);
        }
        else
        {
            _logger.LogInformation(
                "Gateway {HttpMethod} {Path} -> Status: {StatusCode} | Duration: {DurationMs:F2}ms | Route: {RouteId} | Cluster: {ClusterId} | Destination: {DestinationAddress} | Client: {ClientIp} | Correlation: {CorrelationId}",
                method, path, statusCode, elapsedMs, routeId, clusterId, destinationAddress, clientIp, correlationId);
        }

        // 2. OpenTelemetry Metrics Recording
        var tags = new TagList
        {
            { "route_id", routeId },
            { "cluster_id", clusterId },
            { "http_status", statusCode },
            { "http_method", metricMethod }
        };

        RequestCounter.Add(1, tags);
        DurationHistogram.Record(elapsedMs, tags);
    }

    private static string NormalizeMetricHttpMethod(string? method)
    {
        if (string.IsNullOrWhiteSpace(method)) return "_OTHER";
        return method.ToUpperInvariant() switch
        {
            "GET" => "GET",
            "POST" => "POST",
            "PUT" => "PUT",
            "PATCH" => "PATCH",
            "DELETE" => "DELETE",
            "HEAD" => "HEAD",
            "OPTIONS" => "OPTIONS",
            "TRACE" => "TRACE",
            "CONNECT" => "CONNECT",
            _ => "_OTHER"
        };
    }

    private const int MaxLogFieldLength = 256;

    private static string SanitizeLogValue(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var length = Math.Min(value.Length, MaxLogFieldLength);
        var needsSanitization = length < value.Length;
        if (!needsSanitization)
        {
            for (var i = 0; i < length; i++)
            {
                if (char.IsControl(value[i]))
                {
                    needsSanitization = true;
                    break;
                }
            }
        }

        if (!needsSanitization) return value;

        return string.Create(length, value, static (span, src) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = char.IsControl(src[i]) ? '_' : src[i];
            }
        });
    }
}

/// <summary>
/// Pipeline extension methods for registering <see cref="KyrolusGatewayAccessLoggingMiddleware"/>.
/// </summary>
public static class KyrolusGatewayAccessLoggingMiddlewareExtensions
{
    /// <summary>
    /// Adds structured access logging and OpenTelemetry metrics to the gateway HTTP request pipeline.
    /// </summary>
    /// <param name="app">The application pipeline builder.</param>
    /// <returns>The application builder for chaining.</returns>
    public static IApplicationBuilder UseKyrolusGatewayAccessLogging(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<KyrolusGatewayAccessLoggingMiddleware>();
    }
}
