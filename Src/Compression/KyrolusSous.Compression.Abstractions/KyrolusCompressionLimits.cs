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
}
