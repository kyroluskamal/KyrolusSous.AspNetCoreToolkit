namespace KyrolusSous.Compression;

/// <summary>
/// Middleware that automatically compresses HTTP response bodies based on MIME types, routes, and client Accept-Encoding.
/// Decoupled from specific compressor implementations via <see cref="IKyrolusCompressionProvider"/>.
/// </summary>
public sealed class KyrolusResponseCompressionMiddleware(
    RequestDelegate next,
    IOptions<KyrolusResponseCompressionOptions> options,
    IKyrolusCompressionProvider? provider = null)
{
    private readonly KyrolusResponseCompressionOptions _options = options?.Value ?? new KyrolusResponseCompressionOptions();
    private readonly IKyrolusCompressionProvider _provider = provider ?? KyrolusCompressionProvider.Instance;

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!ShouldProcessRequest(context))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var algorithm = DetermineAlgorithm(context);
        if (algorithm is null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (!_provider.TryGetCompressor(algorithm.Value, out var compressor) || compressor is null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var originalBody = context.Response.Body;
        await using var compressionWrapper = new ResponseCompressionStreamWrapper(
            context,
            originalBody,
            compressor,
            _options);

        context.Response.Body = compressionWrapper;

        try
        {
            await next(context).ConfigureAwait(false);
            await compressionWrapper.FinishAsync().ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = originalBody;
        }
    }

    private bool ShouldProcessRequest(HttpContext context)
    {
        if (context.Request.IsHttps && !_options.EnableForHttps)
            return false;

        var method = context.Request.Method;

        if (HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method))
            return false;

        var path = context.Request.Path.Value;
        if (!string.IsNullOrEmpty(path))
        {
            foreach (var excludedPath in _options.ExcludedPaths)
            {
                if (IsPathExcluded(path, excludedPath))
                    return false;
            }
        }

        return true;
    }

    private static bool IsPathExcluded(string path, string excludedPath)
    {
        if (string.IsNullOrEmpty(excludedPath))
            return false;

        var normalized = excludedPath.Length > 1 ? excludedPath.TrimEnd('/') : excludedPath;
        if (string.Equals(normalized, "/", StringComparison.Ordinal))
            return path.StartsWith('/');

        if (!path.StartsWith(normalized, StringComparison.OrdinalIgnoreCase))
            return false;

        return path.Length == normalized.Length || path[normalized.Length] == '/';
    }

    private KyrolusCompressionAlgorithm? DetermineAlgorithm(HttpContext context)
    {
        var acceptEncoding = context.Request.Headers.AcceptEncoding.ToString();
        if (string.IsNullOrWhiteSpace(acceptEncoding)) return null;

        var parsed = ParseAcceptEncoding(acceptEncoding);
        if (parsed.Count == 0) return null;

        // Check explicit rejection for wildcard when no explicit positive match exists
        var wildcardQuality = parsed.TryGetValue("*", out var wq) ? wq : (double?)null;

        double GetQuality(string token)
        {
            if (parsed.TryGetValue(token, out var q))
                return q;
            return wildcardQuality ?? 0d;
        }

        // Priority order: PreferredAlgorithm (if accepted with q > 0) -> Brotli > Zstd > Gzip > Deflate
        if (IsAlgorithmAccepted(_options.PreferredAlgorithm, GetQuality))
            return _options.PreferredAlgorithm;

        KyrolusCompressionAlgorithm[] priority =
        [
            KyrolusCompressionAlgorithm.Brotli,
            KyrolusCompressionAlgorithm.Zstd,
            KyrolusCompressionAlgorithm.Gzip,
            KyrolusCompressionAlgorithm.Deflate
        ];

        KyrolusCompressionAlgorithm? best = null;
        var bestQuality = 0d;

        foreach (var candidate in priority)
        {
            var token = GetEncodingToken(candidate);
            if (token is null) continue;

            var q = GetQuality(token);
            if (q > bestQuality)
            {
                bestQuality = q;
                best = candidate;
            }
        }

        return best;
    }

    private static bool IsAlgorithmAccepted(KyrolusCompressionAlgorithm algorithm, Func<string, double> getQuality)
    {
        var token = GetEncodingToken(algorithm);
        return token is not null && getQuality(token) > 0d;
    }

    private static string? GetEncodingToken(KyrolusCompressionAlgorithm algorithm) => algorithm switch
    {
        KyrolusCompressionAlgorithm.Brotli => "br",
        KyrolusCompressionAlgorithm.Zstd => "zstd",
        KyrolusCompressionAlgorithm.Gzip => "gzip",
        KyrolusCompressionAlgorithm.Deflate => "deflate",
        _ => null
    };

    private static Dictionary<string, double> ParseAcceptEncoding(string headerValue)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var segment in headerValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = segment.Split(';', StringSplitOptions.TrimEntries);
            var token = parts[0];
            if (string.IsNullOrEmpty(token)) continue;

            var quality = 1.0d;
            var valid = true;

            for (var i = 1; i < parts.Length; i++)
            {
                var param = parts[i];
                if (param.StartsWith("q=", StringComparison.OrdinalIgnoreCase))
                {
                    if (!double.TryParse(
                            param.AsSpan(2),
                            System.Globalization.NumberStyles.AllowDecimalPoint,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out var parsedQ) ||
                        parsedQ < 0d || parsedQ > 1d || double.IsNaN(parsedQ))
                    {
                        valid = false;
                        break;
                    }

                    quality = parsedQ;
                }
            }

            if (valid)
            {
                result[token] = quality;
            }
        }

        return result;
    }

    private sealed class ResponseCompressionStreamWrapper(
        HttpContext context,
        Stream originalStream,
        IKyrolusCompressor compressor,
        KyrolusResponseCompressionOptions options) : Stream
    {
        private readonly HttpContext _context = context;
        private readonly Stream _originalStream = originalStream;
        private readonly IKyrolusCompressor _compressor = compressor;
        private readonly KyrolusResponseCompressionOptions _options = options;
        private Stream? _compressorStream;
        private bool _headersEvaluated;
        private bool _compressionEnabled;
        private bool _isDisposed;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
            if (_compressionEnabled && _compressorStream is not null)
                _compressorStream.Flush();
            _originalStream.Flush();
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            if (_compressionEnabled && _compressorStream is not null)
                await _compressorStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            await _originalStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            EnsureHeadersEvaluated(count);

            if (_compressionEnabled && _compressorStream is not null)
                _compressorStream.Write(buffer, offset, count);
            else
                _originalStream.Write(buffer, offset, count);
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            EnsureHeadersEvaluated(count);

            if (_compressionEnabled && _compressorStream is not null)
                await _compressorStream.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            else
                await _originalStream.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureHeadersEvaluated(buffer.Length);

            if (_compressionEnabled && _compressorStream is not null)
                await _compressorStream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            else
                await _originalStream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public async Task FinishAsync()
        {
            if (!_isDisposed && _compressionEnabled && _compressorStream is not null)
            {
                await _compressorStream.FlushAsync().ConfigureAwait(false);
                await _compressorStream.DisposeAsync().ConfigureAwait(false);
                _compressorStream = null;
            }
        }

        private void EnsureHeadersEvaluated(int firstChunkSize)
        {
            if (_headersEvaluated) return;

            _headersEvaluated = true;

            if (_context.Response.StatusCode == StatusCodes.Status204NoContent ||
                _context.Response.StatusCode == StatusCodes.Status304NotModified)
            {
                _compressionEnabled = false;
                return;
            }

            if (firstChunkSize < _options.MinSizeBytes && _context.Response.ContentLength.HasValue &&
                _context.Response.ContentLength.Value < _options.MinSizeBytes)
            {
                _compressionEnabled = false;
                return;
            }

            var contentType = _context.Response.ContentType;
            if (string.IsNullOrWhiteSpace(contentType) || !IsMimeTypeCompressible(contentType))
            {
                _compressionEnabled = false;
                return;
            }

            if (_context.Response.Headers.ContentEncoding.Count > 0)
            {
                _compressionEnabled = false;
                return;
            }

            var cacheControl = _context.Response.Headers.CacheControl.ToString();
            if (!string.IsNullOrEmpty(cacheControl) &&
                cacheControl.Contains("no-transform", StringComparison.OrdinalIgnoreCase))
            {
                _compressionEnabled = false;
                return;
            }

            // Enable compression
            _compressionEnabled = true;
            _context.Response.Headers.ContentEncoding = GetEncodingHeaderValue(_compressor.Algorithm);
            _context.Response.Headers.Remove("Content-Length");

            var hasVaryAcceptEncoding = false;
            foreach (var vary in _context.Response.Headers.Vary)
            {
                if (vary is not null && vary.Split(',', StringSplitOptions.TrimEntries)
                        .Any(v => string.Equals(v, "Accept-Encoding", StringComparison.OrdinalIgnoreCase)))
                {
                    hasVaryAcceptEncoding = true;
                    break;
                }
            }

            if (!hasVaryAcceptEncoding)
            {
                _context.Response.Headers.Append("Vary", "Accept-Encoding");
            }

            _compressorStream = _compressor.CreateCompressionStream(_originalStream, _options.CompressionLevel, leaveOpen: true);
        }

        private bool IsMimeTypeCompressible(string rawContentType)
        {
            var mimeType = rawContentType.Split(';')[0].Trim().ToLowerInvariant();

            if (_options.ExcludedMimeTypes.Contains(mimeType)) return false;

            return _options.IncludedMimeTypes.Contains(mimeType);
        }

        private static string GetEncodingHeaderValue(KyrolusCompressionAlgorithm algorithm) => algorithm switch
        {
            KyrolusCompressionAlgorithm.Zstd => "zstd",
            KyrolusCompressionAlgorithm.Gzip => "gzip",
            KyrolusCompressionAlgorithm.Deflate => "deflate",
            _ => "br"
        };

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_isDisposed)
            {
                _isDisposed = true;
                if (disposing)
                {
                    _compressorStream?.Flush();
                    _compressorStream?.Dispose();
                    _compressorStream = null;
                }
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_isDisposed)
            {
                _isDisposed = true;
                if (_compressorStream is not null)
                {
                    await _compressorStream.FlushAsync().ConfigureAwait(false);
                    await _compressorStream.DisposeAsync().ConfigureAwait(false);
                    _compressorStream = null;
                }
            }
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
