using System.Diagnostics;
using System.Text.RegularExpressions;

namespace KyrolusSous.RabbitMQ.Runtime.Diagnostics;

/// <summary>
/// OpenTelemetry and ActivitySource instrumentation for Kyrolus RabbitMQ messaging.
/// </summary>
public static class KyrolusRabbitMQInstrumentation
{
    public const string ActivitySourceName = "KyrolusSous.RabbitMQ";
    public static readonly ActivitySource ActivitySource = new(ActivitySourceName, "1.0.0");

    public const string TraceParentHeader = "traceparent";
    public const string TraceStateHeader = "tracestate";

    public static void InjectTraceContext(IDictionary<string, object?> headers, Activity? activity)
    {
        if (activity is null) return;

        headers[TraceParentHeader] = activity.Id;
        if (!string.IsNullOrEmpty(activity.TraceStateString))
        {
            headers[TraceStateHeader] = activity.TraceStateString;
        }
    }

    public static ActivityContext ExtractTraceContext(IDictionary<string, object?>? headers)
    {
        if (headers is null) return default;

        string? traceparent = null;
        string? tracestate = null;

        if (headers.TryGetValue(TraceParentHeader, out var tpObj))
        {
            traceparent = tpObj switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                string str => str,
                _ => tpObj?.ToString()
            };
        }

        if (headers.TryGetValue(TraceStateHeader, out var tsObj))
        {
            tracestate = tsObj switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                string str => str,
                _ => tsObj?.ToString()
            };
        }

        if (!string.IsNullOrWhiteSpace(traceparent) && ActivityContext.TryParse(traceparent, tracestate, out var context))
        {
            return context;
        }

        return default;
    }

    public static void SetActivityError(Activity? activity, Exception ex)
    {
        if (activity is null || ex is null) return;

        var safeMessage = SanitizeErrorText(ex.Message);
        activity.SetStatus(ActivityStatusCode.Error, safeMessage);
        activity.SetTag("error.type", ex.GetType().FullName);
        activity.SetTag("error.message", safeMessage);
    }

    private static readonly Regex SecretPattern = new(
        @"(?i)(password|passwd|pwd|secret|token|apikey|api[_-]?key|authorization|bearer|credential|connection\s*string)\s*[:=]\s*[^\s;,&""']+",
        RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(200));

    internal static string SanitizeErrorText(string? message, int maxLength = 512)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return string.Empty;
        }

        var len = Math.Min(message.Length, maxLength);
        var chars = new char[len];
        for (var i = 0; i < len; i++)
        {
            var ch = message[i];
            chars[i] = (ch < 0x20 || ch == 0x7F) ? ' ' : ch;
        }

        var sanitized = new string(chars);
        try
        {
            sanitized = SecretPattern.Replace(sanitized, "$1=[REDACTED]");
        }
        catch (RegexMatchTimeoutException)
        {
            sanitized = "[REDACTED]";
        }

        return message.Length > maxLength ? sanitized + "... [Truncated]" : sanitized;
    }
}
