using Microsoft.AspNetCore.Http;

namespace KyrolusSous.EndpointKit.Core.Filters;

/// <summary>
/// Minimal API endpoint filter that enforces maximum allowable request payload size early
/// via the <c>Content-Length</c> header, returning HTTP 413 Payload Too Large ProblemDetails.
/// </summary>
public sealed class KyrolusPayloadSizeEndpointFilter : IEndpointFilter
{
    private readonly long _maxSizeBytes;

    public KyrolusPayloadSizeEndpointFilter(long maxSizeBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSizeBytes);
        _maxSizeBytes = maxSizeBytes;
    }

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var httpContext = context.HttpContext;
        var maxBodySizeFeature = httpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if (maxBodySizeFeature is { IsReadOnly: false })
        {
            maxBodySizeFeature.MaxRequestBodySize = _maxSizeBytes;
        }

        var contentLength = httpContext.Request.ContentLength;
        if (contentLength.HasValue && contentLength.Value > _maxSizeBytes)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status413PayloadTooLarge,
                title: "Payload Too Large",
                detail: $"Request body exceeds maximum allowed size of {_maxSizeBytes} bytes.",
                type: "https://httpstatuses.com/413");
        }

        if (!contentLength.HasValue && httpContext.Request.Body is { CanRead: true } body)
        {
            httpContext.Request.Body = new BoundedRequestBodyStream(body, _maxSizeBytes);
        }

        return await next(context).ConfigureAwait(false);
    }

    private sealed class BoundedRequestBodyStream(Stream inner, long maxBytes) : Stream
    {
        private long _bytesRead;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            CheckLimit(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            CheckLimit(read);
            return read;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            var read = await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            CheckLimit(read);
            return read;
        }

        private void CheckLimit(int read)
        {
            _bytesRead += read;
            if (_bytesRead > maxBytes)
            {
                throw new BadHttpRequestException($"Request body exceeds maximum allowed size of {maxBytes} bytes.", StatusCodes.Status413PayloadTooLarge);
            }
        }
    }
}
