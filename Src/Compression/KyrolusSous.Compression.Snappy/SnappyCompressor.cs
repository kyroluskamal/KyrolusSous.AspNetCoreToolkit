using Snappier;

namespace KyrolusSous.Compression;

/// <summary>
/// Fast compressor utilizing Google's Snappy algorithm.
/// </summary>
public sealed class SnappyCompressor(int maxDecompressedBytes = KyrolusCompressionLimits.DefaultMaxDecompressedBytes) : IKyrolusCompressor
{
    private readonly int _maxDecompressedBytes = KyrolusCompressionLimits.ValidateMaxDecompressedBytes(maxDecompressedBytes);

    public static SnappyCompressor Instance { get; } = new();

    public KyrolusCompressionAlgorithm Algorithm => KyrolusCompressionAlgorithm.Snappy;

    public byte[] Compress(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return [];
        }

        return Snappy.CompressToArray(data);
    }

    public byte[] Decompress(ReadOnlySpan<byte> compressedData)
    {
        if (compressedData.IsEmpty)
        {
            return [];
        }

        var uncompressedLength = Snappy.GetUncompressedLength(compressedData);
        if (uncompressedLength < 0 || uncompressedLength > _maxDecompressedBytes)
        {
            throw new InvalidDataException(
                $"Snappy decompressed payload size ({uncompressedLength} bytes) exceeds the maximum allowed size of {_maxDecompressedBytes} bytes.");
        }

        if (uncompressedLength == 0)
        {
            return [];
        }

        // Snappy raw format cannot encode more than 64 output bytes per copy operation byte;
        // reject implausible varint headers before allocating on the LOH.
        var minPossiblePayloadLength = Math.Max(2, uncompressedLength / 64);
        if (compressedData.Length < minPossiblePayloadLength)
        {
            throw new InvalidDataException("Snappy decompression failed: payload is too small for declared length.");
        }

        var output = new byte[uncompressedLength];
        var decoded = Snappy.Decompress(compressedData, output);
        return decoded == output.Length ? output : output.AsSpan(0, decoded).ToArray();
    }

    public async Task CompressAsync(
        Stream source,
        Stream destination,
        CompressionLevel level = CompressionLevel.Fastest,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        await using var snappyStream = new SnappyStream(destination, CompressionMode.Compress, leaveOpen: true);
        await source.CopyToAsync(snappyStream, cancellationToken).ConfigureAwait(false);
        await snappyStream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DecompressAsync(
        Stream source,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        await using var snappyStream = new SnappyStream(source, CompressionMode.Decompress, leaveOpen: true);
        await KyrolusCompressionLimits.CopyToBoundedAsync(snappyStream, destination, _maxDecompressedBytes, cancellationToken).ConfigureAwait(false);
    }

    public Stream CreateCompressionStream(
        Stream outputStream,
        CompressionLevel level = CompressionLevel.Fastest,
        bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(outputStream);
        return new SnappyStream(outputStream, CompressionMode.Compress, leaveOpen: leaveOpen);
    }

    public Stream CreateDecompressionStream(
        Stream inputStream,
        bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(inputStream);
        return KyrolusCompressionLimits.WrapBoundedReadStream(
            new SnappyStream(inputStream, CompressionMode.Decompress, leaveOpen: leaveOpen),
            _maxDecompressedBytes);
    }
}
