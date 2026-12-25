using System.Buffers;

namespace KyrolusSous.Compression;

/// <summary>
/// Shared safety limits and bounded stream copy helpers to protect against decompression bombs.
/// </summary>
public static class KyrolusCompressionLimits
{
    /// <summary>
    /// Default maximum decompressed payload size (32 MiB).
    /// </summary>
    public const int DefaultMaxDecompressedBytes = 32 * 1024 * 1024;

    /// <summary>
    /// Default maximum Base64-encoded compressed string length accepted by string decompression helpers (48 MiB).
    /// </summary>
    public const int DefaultMaxBase64InputLength = 48 * 1024 * 1024;

    private const int CopyBufferSize = 81920;

    /// <summary>
    /// Validates that a configured decompression limit is strictly positive.
    /// </summary>
    public static int ValidateMaxDecompressedBytes(int maxDecompressedBytes)
    {
        if (maxDecompressedBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxDecompressedBytes),
                maxDecompressedBytes,
                "Maximum decompressed size must be greater than zero.");
        }

        return maxDecompressedBytes;
    }

    /// <summary>
    /// Reads all bytes from <paramref name="source"/> into a byte array while enforcing <paramref name="maxDecompressedBytes"/>.
    /// </summary>
    public static byte[] ReadAllBytesBounded(Stream source, int maxDecompressedBytes)
    {
        ArgumentNullException.ThrowIfNull(source);
        ValidateMaxDecompressedBytes(maxDecompressedBytes);

        using var output = new MemoryStream();
        CopyToBounded(source, output, maxDecompressedBytes);
        return output.ToArray();
    }

    /// <summary>
    /// Copies <paramref name="source"/> into <paramref name="destination"/> while enforcing <paramref name="maxDecompressedBytes"/>.
    /// </summary>
    public static void CopyToBounded(Stream source, Stream destination, long maxDecompressedBytes)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        if (maxDecompressedBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxDecompressedBytes),
                maxDecompressedBytes,
                "Maximum decompressed size must be greater than zero.");
        }

        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            long totalRead = 0;
            int bytesRead;
            while ((bytesRead = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > maxDecompressedBytes)
                {
                    throw new InvalidDataException(
                        $"Decompressed payload exceeds the maximum allowed size of {maxDecompressedBytes} bytes.");
                }

                destination.Write(buffer, 0, bytesRead);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>
    /// Asynchronously copies <paramref name="source"/> into <paramref name="destination"/> while enforcing <paramref name="maxDecompressedBytes"/>.
    /// </summary>
    public static async Task CopyToBoundedAsync(
        Stream source,
        Stream destination,
        long maxDecompressedBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        if (maxDecompressedBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxDecompressedBytes),
                maxDecompressedBytes,
                "Maximum decompressed size must be greater than zero.");
        }

        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            long totalRead = 0;
            int bytesRead;
            while ((bytesRead = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > maxDecompressedBytes)
                {
                    throw new InvalidDataException(
                        $"Decompressed payload exceeds the maximum allowed size of {maxDecompressedBytes} bytes.");
                }

                await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>
    /// Wraps a readable decompression stream so that cumulative bytes read never exceed <paramref name="maxDecompressedBytes"/>.
    /// </summary>
    public static Stream WrapBoundedReadStream(Stream inner, long maxDecompressedBytes)
    {
        ArgumentNullException.ThrowIfNull(inner);

        if (maxDecompressedBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxDecompressedBytes),
                maxDecompressedBytes,
                "Maximum decompressed size must be greater than zero.");
        }

        return new BoundedDecompressionReadStream(inner, maxDecompressedBytes);
    }

    private sealed class BoundedDecompressionReadStream(Stream inner, long maxBytes) : Stream
    {
        private long _totalRead;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            AccountRead(read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            AccountRead(read);
            return read;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            var read = await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            AccountRead(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            AccountRead(read);
            return read;
        }

        private void AccountRead(int bytesRead)
        {
            if (bytesRead <= 0)
            {
                return;
            }

            if (bytesRead > maxBytes - _totalRead)
            {
                throw new InvalidDataException(
                    $"Decompressed payload exceeds the maximum allowed size of {maxBytes} bytes.");
            }

            _totalRead += bytesRead;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
