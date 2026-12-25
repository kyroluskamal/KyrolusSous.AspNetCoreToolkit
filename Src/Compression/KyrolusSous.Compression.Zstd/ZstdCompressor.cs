using System.Buffers;

namespace KyrolusSous.Compression;

/// <summary>
/// High-performance compressor utilizing .NET 11's built-in Zstandard (Zstd) implementation
/// (<see cref="ZstandardStream"/>, <see cref="ZstandardEncoder"/>, <see cref="ZstandardDecoder"/>,
/// and <see cref="ZstandardDictionary"/>).
/// </summary>
public sealed class ZstdCompressor : IKyrolusCompressor
{
    private const int DefaultQuality = 3;

    private readonly ZstandardDictionary? _dictionary;
    private readonly int _defaultQuality;
    private readonly bool _appendChecksum;
    private readonly int _maxDecompressedBytes;

    public static ZstdCompressor Instance { get; } = new();

    public ZstdCompressor(
        ZstandardDictionary? dictionary = null,
        int defaultQuality = DefaultQuality,
        bool appendChecksum = false,
        int maxDecompressedBytes = KyrolusCompressionLimits.DefaultMaxDecompressedBytes)
    {
        _dictionary = dictionary;
        _defaultQuality = defaultQuality;
        _appendChecksum = appendChecksum;
        _maxDecompressedBytes = KyrolusCompressionLimits.ValidateMaxDecompressedBytes(maxDecompressedBytes);
    }

    public ZstandardDictionary? Dictionary => _dictionary;

    public KyrolusCompressionAlgorithm Algorithm => KyrolusCompressionAlgorithm.Zstd;

    /// <summary>
    /// Trains a Zstandard dictionary from representative sample payloads using .NET 11's native
    /// <see cref="ZstandardDictionary.Train"/> API.
    /// </summary>
    public static byte[] TrainDictionary(IEnumerable<byte[]> samples, int maxDictionarySize = 110 * 1024)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (maxDictionarySize <= 0 || maxDictionarySize > KyrolusCompressionLimits.DefaultMaxDecompressedBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxDictionarySize),
                maxDictionarySize,
                $"Maximum dictionary size must be between 1 and {KyrolusCompressionLimits.DefaultMaxDecompressedBytes} bytes.");
        }

        var sampleList = samples as IReadOnlyList<byte[]> ?? samples.ToList();
        if (sampleList.Count == 0)
        {
            throw new ArgumentException("At least one sample is required to train a Zstandard dictionary.", nameof(samples));
        }

        var lengths = new int[sampleList.Count];
        var totalLength = 0;
        for (var i = 0; i < sampleList.Count; i++)
        {
            var sample = sampleList[i] ?? throw new ArgumentException("Sample entries cannot be null.", nameof(samples));
            lengths[i] = sample.Length;
            totalLength = checked(totalLength + sample.Length);
        }

        var combined = new byte[totalLength];
        var offset = 0;
        for (var i = 0; i < sampleList.Count; i++)
        {
            var sample = sampleList[i];
            sample.CopyTo(combined, offset);
            offset += sample.Length;
        }

        return ZstandardDictionary.Train(combined, lengths, maxDictionarySize);
    }

    /// <summary>
    /// Creates a <see cref="ZstdCompressor"/> backed by a pre-trained Zstandard dictionary buffer.
    /// </summary>
    public static ZstdCompressor CreateWithDictionary(
        ReadOnlySpan<byte> dictionaryBytes,
        int defaultQuality = DefaultQuality,
        bool appendChecksum = false)
    {
        var dictionary = ZstandardDictionary.Create(dictionaryBytes, defaultQuality);
        return new ZstdCompressor(dictionary, defaultQuality, appendChecksum);
    }

    public byte[] Compress(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return [];
        }

        if (!_appendChecksum)
        {
            var maxLength = checked((int)ZstandardEncoder.GetMaxCompressedLength(data.Length));
            var rented = ArrayPool<byte>.Shared.Rent(maxLength);
            try
            {
                var compressed = _dictionary is not null
                    ? ZstandardEncoder.TryCompress(data, rented, out var bytesWritten, _dictionary, windowLog2: 0)
                    : ZstandardEncoder.TryCompress(data, rented, out bytesWritten, _defaultQuality, windowLog2: 0);

                if (compressed)
                {
                    return rented.AsSpan(0, bytesWritten).ToArray();
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }

        using var output = new MemoryStream();
        using (var zstdStream = new ZstandardStream(output, CreateOptions(CompressionLevel.Optimal), leaveOpen: true))
        {
            zstdStream.Write(data);
        }

        return output.ToArray();
    }

    public byte[] Decompress(ReadOnlySpan<byte> compressedData)
    {
        if (compressedData.IsEmpty)
        {
            return [];
        }

        if (ZstandardDecoder.TryGetMaxDecompressedLength(compressedData, out var maxLength))
        {
            if (maxLength < 0 || maxLength > _maxDecompressedBytes)
            {
                throw new InvalidDataException(
                    $"Zstd decompressed payload size ({maxLength} bytes) exceeds the maximum allowed size of {_maxDecompressedBytes} bytes.");
            }

            if (maxLength == 0)
            {
                return [];
            }

            if (maxLength <= 1024 * 1024)
            {
                var rented = ArrayPool<byte>.Shared.Rent((int)maxLength);
                try
                {
                    var decompressed = _dictionary is not null
                        ? ZstandardDecoder.TryDecompress(compressedData, rented, out var bytesWritten, _dictionary)
                        : ZstandardDecoder.TryDecompress(compressedData, rented, out bytesWritten);

                    if (!decompressed)
                    {
                        throw new InvalidDataException("Zstd decompression failed for frame with embedded content size.");
                    }

                    return rented.AsSpan(0, bytesWritten).ToArray();
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                }
            }
        }

        // Bounded streaming decompression for frames without an embedded content size
        var inputBuffer = ArrayPool<byte>.Shared.Rent(compressedData.Length);
        try
        {
            compressedData.CopyTo(inputBuffer);
            using var inputStream = new ReadOnlyMemoryStream(inputBuffer.AsMemory(0, compressedData.Length));
            using var zstdStream = CreateDecompressionStreamCore(inputStream, leaveOpen: true);
            return KyrolusCompressionLimits.ReadAllBytesBounded(zstdStream, _maxDecompressedBytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(inputBuffer, clearArray: true);
        }
    }

    public async Task CompressAsync(
        Stream source,
        Stream destination,
        CompressionLevel level = CompressionLevel.Fastest,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        await using var zstdStream = new ZstandardStream(destination, CreateOptions(level), leaveOpen: true);
        await source.CopyToAsync(zstdStream, cancellationToken).ConfigureAwait(false);
        await zstdStream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DecompressAsync(
        Stream source,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        await using var zstdStream = CreateDecompressionStreamCore(source, leaveOpen: true);
        await KyrolusCompressionLimits.CopyToBoundedAsync(zstdStream, destination, _maxDecompressedBytes, cancellationToken).ConfigureAwait(false);
    }

    public Stream CreateCompressionStream(
        Stream outputStream,
        CompressionLevel level = CompressionLevel.Fastest,
        bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(outputStream);
        return new ZstandardStream(outputStream, CreateOptions(level), leaveOpen: leaveOpen);
    }

    public Stream CreateDecompressionStream(
        Stream inputStream,
        bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(inputStream);
        return KyrolusCompressionLimits.WrapBoundedReadStream(
            CreateDecompressionStreamCore(inputStream, leaveOpen),
            _maxDecompressedBytes);
    }

    private ZstandardStream CreateDecompressionStreamCore(Stream inputStream, bool leaveOpen) =>
        _dictionary is not null
            ? new ZstandardStream(inputStream, CompressionMode.Decompress, _dictionary, leaveOpen)
            : new ZstandardStream(inputStream, CompressionMode.Decompress, leaveOpen);

    private ZstandardCompressionOptions CreateOptions(CompressionLevel level)
    {
        var options = new ZstandardCompressionOptions
        {
            Quality = MapQuality(level),
            AppendChecksum = _appendChecksum
        };

        if (_dictionary is not null)
        {
            options.Dictionary = _dictionary;
        }

        return options;
    }

    private int MapQuality(CompressionLevel level) => level switch
    {
        CompressionLevel.NoCompression => 1,
        CompressionLevel.Fastest => 1,
        CompressionLevel.Optimal => _defaultQuality,
        CompressionLevel.SmallestSize => 19,
        _ => _defaultQuality
    };
}
