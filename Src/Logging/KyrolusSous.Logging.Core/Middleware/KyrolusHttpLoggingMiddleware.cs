using System.Diagnostics;
using System.Text;
using KyrolusSous.Logging.Core.Correlation;
using KyrolusSous.Logging.Core.Masking;
using KyrolusSous.Logging.Core.Redaction;

namespace KyrolusSous.Logging.Core.Middleware;

/// <summary>
/// Enterprise HTTP request and response logging middleware with correlation ID propagation and PII sanitization.
/// </summary>
public sealed class KyrolusHttpLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IKyrolusLogger<KyrolusHttpLoggingMiddleware> _logger;
    private readonly IKyrolusDataMasker _masker;
    private readonly IKyrolusStringRedactor _stringRedactor;
    private readonly KyrolusHttpLoggingOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="KyrolusHttpLoggingMiddleware"/> class.
    /// </summary>
    public KyrolusHttpLoggingMiddleware(
        RequestDelegate next,
        IKyrolusLogger<KyrolusHttpLoggingMiddleware> logger,
        IKyrolusDataMasker masker,
        IOptions<KyrolusHttpLoggingOptions> options,
        IKyrolusStringRedactor? stringRedactor = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _masker = masker ?? throw new ArgumentNullException(nameof(masker));
        _options = options?.Value ?? new KyrolusHttpLoggingOptions();
        _stringRedactor = stringRedactor ?? new KyrolusStringRedactor();
    }

    /// <summary>
    /// Invokes the middleware to log HTTP request execution and propagate correlation context.
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (IsPathExcluded(context.Request.Path))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var correlationId = ResolveOrGenerateCorrelationId(context);
        var tenantId = ResolveTenantId(context);
        var userName = SanitizeHeaderValue(context.User.Identity?.Name, maxLength: 128);

        context.Response.Headers.TryAdd(_options.CorrelationHeaderName, correlationId);

        using (KyrolusCorrelationContext.BeginScope(correlationId, tenantId, userName))
        {
            var startTimestamp = Stopwatch.GetTimestamp();
            string? requestBody = null;

            if (_options.IncludeRequestBody && context.Request.ContentLength > 0)
            {
                requestBody = await ReadRequestBodyAsync(context.Request).ConfigureAwait(false);
            }

            Stream? originalResponseBodyStream = null;
            BoundedCaptureStream? captureStream = null;

            if (_options.IncludeResponseBody)
            {
                originalResponseBodyStream = context.Response.Body;
                captureStream = new BoundedCaptureStream(originalResponseBodyStream, _options.MaxBodyLength);
                context.Response.Body = captureStream;
            }

            try
            {
                await _next(context).ConfigureAwait(false);
                var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

                string? responseBody = null;
                if (_options.IncludeResponseBody && captureStream is not null)
                {
                    responseBody = FormatCapturedResponseBody(captureStream);
                }

                LogCompletedRequest(context, elapsedMs, correlationId, tenantId, requestBody, responseBody);
            }
            catch (Exception ex)
            {
                var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
                LogFailedRequest(context, elapsedMs, correlationId, tenantId, ex);
                throw;
            }
            finally
            {
                if (originalResponseBodyStream is not null)
                {
                    context.Response.Body = originalResponseBodyStream;
                }
                captureStream?.Dispose();
            }
        }
    }

    private bool IsPathExcluded(PathString path)
    {
        var pathValue = path.Value;
        if (string.IsNullOrEmpty(pathValue))
        {
            return false;
        }

        return _options.ExcludedPaths.Any(excluded =>
        {
            if (string.IsNullOrEmpty(excluded))
            {
                return false;
            }

            var normalized = excluded.Length > 1 ? excluded.TrimEnd('/') : excluded;
            if (string.Equals(normalized, "/", StringComparison.Ordinal))
            {
                return pathValue.StartsWith('/');
            }

            return pathValue.StartsWith(normalized, StringComparison.OrdinalIgnoreCase) &&
                   (pathValue.Length == normalized.Length || pathValue[normalized.Length] == '/');
        });
    }

    private string ResolveOrGenerateCorrelationId(HttpContext context)
    {
        if (context.Items.TryGetValue("Kyrolus_CorrelationId", out var itemVal) && itemVal is string s && !string.IsNullOrWhiteSpace(s))
        {
            return SanitizeHeaderValue(s, maxLength: 128) ?? Guid.NewGuid().ToString("N");
        }

        if (context.Request.Headers.TryGetValue(_options.CorrelationHeaderName, out var headerVal) &&
            !string.IsNullOrWhiteSpace(headerVal))
        {
            return SanitizeHeaderValue(headerVal.ToString(), maxLength: 128) ?? Guid.NewGuid().ToString("N");
        }

        return Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
    }

    private string? ResolveTenantId(HttpContext context)
    {
        if (context.Items.TryGetValue("Kyrolus_TenantId", out var itemVal) && itemVal is string itemTenant && !string.IsNullOrWhiteSpace(itemTenant))
        {
            return SanitizeHeaderValue(itemTenant, maxLength: 128);
        }

        if (context.User.Identity?.IsAuthenticated == true)
        {
            var claimTenant = context.User.FindFirst("tenant_id")?.Value
                ?? context.User.FindFirst("tenant")?.Value
                ?? context.User.FindFirst("tid")?.Value;
            if (!string.IsNullOrWhiteSpace(claimTenant))
            {
                return SanitizeHeaderValue(claimTenant, maxLength: 128);
            }
        }

        if (context.Request.Headers.TryGetValue(_options.TenantHeaderName, out var headerVal) &&
            !string.IsNullOrWhiteSpace(headerVal))
        {
            return SanitizeHeaderValue(headerVal.ToString(), maxLength: 128);
        }

        return null;
    }

    private static string? SanitizeHeaderValue(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(value.Length, maxLength));
        foreach (var ch in value)
        {
            if (ch < 0x20 || ch == 0x7F)
            {
                continue;
            }

            builder.Append(ch);
            if (builder.Length >= maxLength)
            {
                break;
            }
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    private async Task<string?> ReadRequestBodyAsync(HttpRequest request)
    {
        request.EnableBuffering();
        var body = await ReadBoundedAsync(request.Body, _options.MaxBodyLength).ConfigureAwait(false);

        if (request.Body.CanSeek)
        {
            request.Body.Position = 0;
        }

        return _options.MaskSensitiveData ? SanitizeBody(body) : body;
    }

    private string? FormatCapturedResponseBody(BoundedCaptureStream captureStream)
    {
        var body = captureStream.GetCapturedText();
        return _options.MaskSensitiveData ? SanitizeBody(body) : body;
    }

    private sealed class BoundedCaptureStream(Stream inner, int maxBytes) : Stream
    {
        private readonly MemoryStream _captured = new(Math.Min(Math.Max(0, maxBytes), 4096));
        private readonly int _maxBytes = Math.Max(0, maxBytes);
        private bool _truncated;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            Capture(buffer.AsSpan(offset, count));
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Capture(buffer);
            inner.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Capture(buffer.AsSpan(offset, count));
            return inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Capture(buffer.Span);
            return inner.WriteAsync(buffer, cancellationToken);
        }

        private void Capture(ReadOnlySpan<byte> data)
        {
            if (_maxBytes == 0 || data.IsEmpty)
            {
                return;
            }

            var remaining = _maxBytes - (int)_captured.Length;
            if (remaining <= 0)
            {
                _truncated = true;
                return;
            }

            if (data.Length > remaining)
            {
                _captured.Write(data.Slice(0, remaining));
                _truncated = true;
            }
            else
            {
                _captured.Write(data);
            }
        }

        public string GetCapturedText()
        {
            if (_captured.Length == 0)
            {
                return string.Empty;
            }

            var text = Encoding.UTF8.GetString(_captured.GetBuffer(), 0, (int)_captured.Length);
            return _truncated ? text + "... [Truncated]" : text;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _captured.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private static async Task<string> ReadBoundedAsync(Stream stream, int maxChars)
    {
        if (maxChars <= 0)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        var buffer = new char[Math.Min(maxChars + 1, 4096)];
        var builder = new StringBuilder(Math.Min(maxChars, 4096));
        var truncated = false;

        while (builder.Length < maxChars)
        {
            var toRead = Math.Min(buffer.Length, maxChars - builder.Length + 1);
            var read = await reader.ReadAsync(buffer.AsMemory(0, toRead)).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            var remaining = maxChars - builder.Length;
            if (read > remaining)
            {
                builder.Append(buffer, 0, remaining);
                truncated = true;
                break;
            }

            builder.Append(buffer, 0, read);
        }

        if (truncated)
        {
            builder.Append("... [Truncated]");
        }

        return builder.ToString();
    }

    private string SanitizeBody(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return content;
        }

        return _stringRedactor.Redact(content);
    }

    private void LogCompletedRequest(
        HttpContext context,
        double elapsedMs,
        string correlationId,
        string? tenantId,
        string? requestBody,
        string? responseBody)
    {
        var statusCode = context.Response.StatusCode;
        var level = statusCode >= 500 ? LogLevel.Error : (statusCode >= 400 ? LogLevel.Warning : _options.LogLevel);

        var props = new Dictionary<string, object?>
        {
            ["HttpMethod"] = context.Request.Method,
            ["HttpPath"] = SanitizeHeaderValue(context.Request.Path.Value, maxLength: 512) ?? "/",
            ["HttpStatusCode"] = statusCode,
            ["ElapsedMilliseconds"] = elapsedMs,
            ["CorrelationId"] = correlationId,
            ["ClientIp"] = context.Connection.RemoteIpAddress?.ToString() ?? "unknown"
        };

        if (!string.IsNullOrEmpty(tenantId))
        {
            props["TenantId"] = tenantId;
        }

        if (!string.IsNullOrEmpty(requestBody))
        {
            props["RequestBody"] = requestBody;
        }

        if (!string.IsNullOrEmpty(responseBody))
        {
            props["ResponseBody"] = responseBody;
        }

        var message = "HTTP {HttpMethod} {HttpPath} responded {HttpStatusCode} in {ElapsedMilliseconds:F2}ms";
        _logger.Log(level, message, null, props);
    }

    private void LogFailedRequest(
        HttpContext context,
        double elapsedMs,
        string correlationId,
        string? tenantId,
        Exception ex)
    {
        var props = new Dictionary<string, object?>
        {
            ["HttpMethod"] = context.Request.Method,
            ["HttpPath"] = SanitizeHeaderValue(context.Request.Path.Value, maxLength: 512) ?? "/",
            ["HttpStatusCode"] = 500,
            ["ElapsedMilliseconds"] = elapsedMs,
            ["CorrelationId"] = correlationId,
            ["ClientIp"] = context.Connection.RemoteIpAddress?.ToString() ?? "unknown"
        };

        if (!string.IsNullOrEmpty(tenantId))
        {
            props["TenantId"] = tenantId;
        }

        var message = "HTTP {HttpMethod} {HttpPath} failed in {ElapsedMilliseconds:F2}ms with exception";
        _logger.Log(LogLevel.Error, message, ex, props);
    }
}
