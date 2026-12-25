using System.Buffers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace KyrolusSous.DataProtection.Runtime;

/// <summary>
/// Streaming encryption and decryption extensions for <see cref="IDataProtector"/>.
/// </summary>
public static class KyrolusDataProtectionStreamExtensions
{
    private static readonly byte[] StreamMagic = "KSDP"u8.ToArray();
    private const byte StreamVersion = 0x02;
    private const string StreamPurpose = "Kyrolus.Stream.v2";
    private const int StreamIdSize = 16;
    private const int ChunkHeaderSize = StreamIdSize + sizeof(long) + 1; // streamId + index + isFinal
    private const int DefaultChunkSize = 64 * 1024; // 64 KB
    private const int MaxAllowedChunkSize = 16 * 1024 * 1024; // 16 MB max safety limit
    private const int MaxCipherChunkOverhead = 1024;

    /// <summary>
    /// Encrypts the input stream and writes framed ciphertext chunks to the output stream.
    /// </summary>
    /// <param name="protector">The data protector instance.</param>
    /// <param name="inputStream">The plaintext stream to read from.</param>
    /// <param name="outputStream">The encrypted stream to write to.</param>
    /// <param name="chunkSize">The buffer chunk size (default 64KB).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task ProtectStreamAsync(
        this IDataProtector protector,
        Stream inputStream,
        Stream outputStream,
        int chunkSize = DefaultChunkSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(inputStream);
        ArgumentNullException.ThrowIfNull(outputStream);

        if (chunkSize <= 0 || chunkSize > MaxAllowedChunkSize)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize), "Chunk size must be between 1 byte and 16 MB.");
        }

        var streamProtector = protector.CreateProtector(StreamPurpose);
        var streamId = RandomNumberGenerator.GetBytes(StreamIdSize);

        // 1. Write magic, format version, and random stream ID
        await outputStream.WriteAsync(StreamMagic, cancellationToken).ConfigureAwait(false);
        outputStream.WriteByte(StreamVersion);
        await outputStream.WriteAsync(streamId, cancellationToken).ConfigureAwait(false);

        var buffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        var lengthBuffer = new byte[4];
        long chunkIndex = 0;

        try
        {
            int bytesRead;
            while ((bytesRead = await inputStream.ReadAsync(buffer.AsMemory(0, chunkSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                await WriteAuthenticatedChunkAsync(
                    streamProtector,
                    outputStream,
                    streamId,
                    chunkIndex++,
                    isFinal: false,
                    buffer,
                    bytesRead,
                    lengthBuffer,
                    cancellationToken).ConfigureAwait(false);
            }

            // Write authenticated final marker chunk
            await WriteAuthenticatedChunkAsync(
                streamProtector,
                outputStream,
                streamId,
                chunkIndex,
                isFinal: true,
                [],
                0,
                lengthBuffer,
                cancellationToken).ConfigureAwait(false);

            await outputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>
    /// Decrypts a framed ciphertext stream and writes the plaintext chunks to the output stream.
    /// </summary>
    /// <param name="protector">The data protector instance.</param>
    /// <param name="inputStream">The encrypted stream to read from.</param>
    /// <param name="outputStream">The plaintext stream to write to.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task UnprotectStreamAsync(
        this IDataProtector protector,
        Stream inputStream,
        Stream outputStream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(inputStream);
        ArgumentNullException.ThrowIfNull(outputStream);

        // 1. Validate stream magic
        var magicBuffer = new byte[StreamMagic.Length];
        await ReadExactAsync(inputStream, magicBuffer, cancellationToken).ConfigureAwait(false);

        if (!magicBuffer.AsSpan().SequenceEqual(StreamMagic))
        {
            throw new CryptographicException("The stream does not begin with valid Kyrolus DataProtection magic bytes.");
        }

        // 2. Validate format version
        var versionBuffer = new byte[1];
        await ReadExactAsync(inputStream, versionBuffer, cancellationToken).ConfigureAwait(false);
        if (versionBuffer[0] != StreamVersion)
        {
            throw new CryptographicException($"Unsupported Kyrolus DataProtection stream format version '{versionBuffer[0]}'.");
        }

        var streamId = new byte[StreamIdSize];
        await ReadExactAsync(inputStream, streamId, cancellationToken).ConfigureAwait(false);

        var streamProtector = protector.CreateProtector(StreamPurpose);
        var lengthBuffer = new byte[4];
        long expectedIndex = 0;

        while (true)
        {
            await ReadExactAsync(inputStream, lengthBuffer, cancellationToken).ConfigureAwait(false);
            var chunkLength = BitConverter.ToInt32(lengthBuffer, 0);

            if (chunkLength <= 0 || chunkLength > MaxAllowedChunkSize + ChunkHeaderSize + MaxCipherChunkOverhead)
            {
                throw new CryptographicException($"Invalid chunk size '{chunkLength}' encountered in DataProtection stream.");
            }

            var chunkCipher = new byte[chunkLength];
            await ReadExactAsync(inputStream, chunkCipher, cancellationToken).ConfigureAwait(false);

            var plainFrame = streamProtector.Unprotect(chunkCipher);
            try
            {
                if (plainFrame.Length < ChunkHeaderSize)
                {
                    throw new CryptographicException("Invalid authenticated chunk header in DataProtection stream.");
                }

                if (!plainFrame.AsSpan(0, StreamIdSize).SequenceEqual(streamId))
                {
                    throw new CryptographicException("Stream identifier mismatch detected in DataProtection stream.");
                }

                var chunkIndex = BitConverter.ToInt64(plainFrame, StreamIdSize);
                if (chunkIndex != expectedIndex)
                {
                    throw new CryptographicException("Chunk sequence mismatch detected in DataProtection stream.");
                }

                var isFinal = plainFrame[StreamIdSize + sizeof(long)] != 0;
                expectedIndex++;

                var payloadLength = plainFrame.Length - ChunkHeaderSize;
                if (payloadLength > 0)
                {
                    await outputStream.WriteAsync(plainFrame.AsMemory(ChunkHeaderSize, payloadLength), cancellationToken).ConfigureAwait(false);
                }

                if (isFinal)
                {
                    break;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainFrame);
            }
        }

        await outputStream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteAuthenticatedChunkAsync(
        IDataProtector streamProtector,
        Stream outputStream,
        byte[] streamId,
        long chunkIndex,
        bool isFinal,
        byte[] source,
        int count,
        byte[] lengthBuffer,
        CancellationToken cancellationToken)
    {
        var frame = new byte[ChunkHeaderSize + count];
        try
        {
            Buffer.BlockCopy(streamId, 0, frame, 0, StreamIdSize);
            BitConverter.TryWriteBytes(frame.AsSpan(StreamIdSize, sizeof(long)), chunkIndex);
            frame[StreamIdSize + sizeof(long)] = isFinal ? (byte)1 : (byte)0;
            if (count > 0)
            {
                Buffer.BlockCopy(source, 0, frame, ChunkHeaderSize, count);
            }

            var encryptedBytes = streamProtector.Protect(frame);
            BitConverter.TryWriteBytes(lengthBuffer, encryptedBytes.Length);
            await outputStream.WriteAsync(lengthBuffer, cancellationToken).ConfigureAwait(false);
            await outputStream.WriteAsync(encryptedBytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(frame);
        }
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new CryptographicException("Unexpected end of DataProtection stream reached while reading framed chunk.");
            }
            totalRead += read;
        }
    }
}
