using KyrolusSous.Compression;
using Microsoft.AspNetCore.DataProtection;

namespace KyrolusSous.Storage.Abstractions;

/// <summary>
/// Transparently compresses uploaded blobs and decompresses downloaded blobs using unified <see cref="IKyrolusCompressor"/>.
/// </summary>
public class KyrolusCompressedStorageDecorator(
    IKyrolusStorageProvider inner,
    IKyrolusCompressor compressor,
    long maxBytes = 64L * 1024 * 1024) : IKyrolusStorageProvider
{
    private readonly IKyrolusStorageProvider _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly IKyrolusCompressor _compressor = compressor ?? throw new ArgumentNullException(nameof(compressor));
    private readonly long _maxBytes = maxBytes > 0 ? maxBytes : throw new ArgumentOutOfRangeException(nameof(maxBytes));

    public async Task<KyrolusBlobProperties> UploadAsync(string containerName, string blobName, Stream contentStream, KyrolusBlobDescriptor? descriptor = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentStream);
        var rawBytes = await KyrolusStorageDecoratorHelpers.ReadBoundedBytesAsync(contentStream, _maxBytes, cancellationToken).ConfigureAwait(false);
        var compressedBytes = _compressor.Compress(rawBytes);

        using var compressedStream = new MemoryStream(compressedBytes);
        var baseDescriptor = descriptor ?? new KyrolusBlobDescriptor();
        var modifiedDescriptor = baseDescriptor with
        {
            Metadata = new Dictionary<string, string>(baseDescriptor.Metadata ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase)
            {
                ["kyrolus-compression"] = _compressor.Algorithm.ToString().ToLowerInvariant()
            }
        };

        return await _inner.UploadAsync(containerName, blobName, compressedStream, modifiedDescriptor, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Stream> DownloadAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
    {
        await using var compressedStream = await _inner.DownloadAsync(containerName, blobName, cancellationToken).ConfigureAwait(false);
        var compressedBytes = await KyrolusStorageDecoratorHelpers.ReadBoundedBytesAsync(compressedStream, _maxBytes, cancellationToken).ConfigureAwait(false);
        var decompressedBytes = _compressor.Decompress(compressedBytes);
        if (decompressedBytes.LongLength > _maxBytes)
        {
            throw new InvalidDataException($"Decompressed blob exceeds maximum allowed size of {_maxBytes} bytes.");
        }

        return new MemoryStream(decompressedBytes, writable: false);
    }

    public Task<Stream> DownloadRangeAsync(string containerName, string blobName, long offset, long length, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Range downloads are not supported on compressed storage blobs.");

    public Task<bool> DeleteAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
        => _inner.DeleteAsync(containerName, blobName, cancellationToken);

    public Task<bool> ExistsAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
        => _inner.ExistsAsync(containerName, blobName, cancellationToken);

    public Task<KyrolusBlobProperties?> GetPropertiesAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
        => _inner.GetPropertiesAsync(containerName, blobName, cancellationToken);

    public Task<string> GetPresignedUrlAsync(string containerName, string blobName, TimeSpan expiry, bool isWrite = false, CancellationToken cancellationToken = default)
        => _inner.GetPresignedUrlAsync(containerName, blobName, expiry, isWrite, cancellationToken);

    public Task<IReadOnlyList<KyrolusBlobProperties>> ListBlobsAsync(string containerName, string? prefix = null, CancellationToken cancellationToken = default)
        => _inner.ListBlobsAsync(containerName, prefix, cancellationToken);

    public Task<KyrolusBlobProperties> CopyBlobAsync(string sourceContainer, string sourceBlob, string destinationContainer, string destinationBlob, CancellationToken cancellationToken = default)
        => _inner.CopyBlobAsync(sourceContainer, sourceBlob, destinationContainer, destinationBlob, cancellationToken);

    public Task<KyrolusBlobProperties> MoveBlobAsync(string sourceContainer, string sourceBlob, string destinationContainer, string destinationBlob, CancellationToken cancellationToken = default)
        => _inner.MoveBlobAsync(sourceContainer, sourceBlob, destinationContainer, destinationBlob, cancellationToken);
}

/// <summary>
/// Transparently encrypts uploaded blobs and decrypts downloaded blobs using ASP.NET Core Data Protection.
/// </summary>
public class KyrolusProtectedStorageDecorator(
    IKyrolusStorageProvider inner,
    IDataProtectionProvider dataProtectionProvider,
    string purpose = "KyrolusSous.Storage.Protection",
    long maxBytes = 64L * 1024 * 1024) : IKyrolusStorageProvider
{
    private readonly IKyrolusStorageProvider _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly IDataProtector _baseProtector = (dataProtectionProvider ?? throw new ArgumentNullException(nameof(dataProtectionProvider))).CreateProtector(purpose);
    private readonly long _maxBytes = maxBytes > 0 ? maxBytes : throw new ArgumentOutOfRangeException(nameof(maxBytes));

    public async Task<KyrolusBlobProperties> UploadAsync(string containerName, string blobName, Stream contentStream, KyrolusBlobDescriptor? descriptor = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentStream);
        var rawBytes = await KyrolusStorageDecoratorHelpers.ReadBoundedBytesAsync(contentStream, _maxBytes, cancellationToken).ConfigureAwait(false);
        var encryptedBytes = CreateBlobProtector(containerName, blobName).Protect(rawBytes);

        using var encryptedStream = new MemoryStream(encryptedBytes);
        var baseDescriptor = descriptor ?? new KyrolusBlobDescriptor();
        var modifiedDescriptor = baseDescriptor with
        {
            Metadata = new Dictionary<string, string>(baseDescriptor.Metadata ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase)
            {
                ["kyrolus-encrypted"] = "true"
            }
        };

        return await _inner.UploadAsync(containerName, blobName, encryptedStream, modifiedDescriptor, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Stream> DownloadAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
    {
        await using var encryptedStream = await _inner.DownloadAsync(containerName, blobName, cancellationToken).ConfigureAwait(false);
        var encryptedBytes = await KyrolusStorageDecoratorHelpers.ReadBoundedBytesAsync(encryptedStream, _maxBytes, cancellationToken).ConfigureAwait(false);
        var decryptedBytes = CreateBlobProtector(containerName, blobName).Unprotect(encryptedBytes);
        return new MemoryStream(decryptedBytes, writable: false);
    }

    public Task<Stream> DownloadRangeAsync(string containerName, string blobName, long offset, long length, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Range downloads are not supported on encrypted storage blobs.");

    public Task<bool> DeleteAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
        => _inner.DeleteAsync(containerName, blobName, cancellationToken);

    public Task<bool> ExistsAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
        => _inner.ExistsAsync(containerName, blobName, cancellationToken);

    public Task<KyrolusBlobProperties?> GetPropertiesAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
        => _inner.GetPropertiesAsync(containerName, blobName, cancellationToken);

    public Task<string> GetPresignedUrlAsync(string containerName, string blobName, TimeSpan expiry, bool isWrite = false, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Presigned URLs are not supported on encrypted storage blobs because they bypass encryption.");

    public Task<IReadOnlyList<KyrolusBlobProperties>> ListBlobsAsync(string containerName, string? prefix = null, CancellationToken cancellationToken = default)
        => _inner.ListBlobsAsync(containerName, prefix, cancellationToken);

    public async Task<KyrolusBlobProperties> CopyBlobAsync(string sourceContainer, string sourceBlob, string destinationContainer, string destinationBlob, CancellationToken cancellationToken = default)
    {
        await using var sourceStream = await DownloadAsync(sourceContainer, sourceBlob, cancellationToken).ConfigureAwait(false);
        var sourceProps = await _inner.GetPropertiesAsync(sourceContainer, sourceBlob, cancellationToken).ConfigureAwait(false);
        var descriptor = sourceProps is null
            ? null
            : new KyrolusBlobDescriptor { ContentType = sourceProps.ContentType, Metadata = sourceProps.Metadata };
        return await UploadAsync(destinationContainer, destinationBlob, sourceStream, descriptor, cancellationToken).ConfigureAwait(false);
    }

    public async Task<KyrolusBlobProperties> MoveBlobAsync(string sourceContainer, string sourceBlob, string destinationContainer, string destinationBlob, CancellationToken cancellationToken = default)
    {
        var copied = await CopyBlobAsync(sourceContainer, sourceBlob, destinationContainer, destinationBlob, cancellationToken).ConfigureAwait(false);
        await DeleteAsync(sourceContainer, sourceBlob, cancellationToken).ConfigureAwait(false);
        return copied;
    }

    private IDataProtector CreateBlobProtector(string containerName, string blobName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(blobName);
        return _baseProtector.CreateProtector(containerName).CreateProtector(blobName);
    }
}

internal static class KyrolusStorageDecoratorHelpers
{
    public static async Task<byte[]> ReadBoundedBytesAsync(Stream stream, long maxBytes, CancellationToken cancellationToken)
    {
        using var memoryStream = new MemoryStream();
        var buffer = new byte[81920];
        long total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"Storage payload exceeds maximum allowed size of {maxBytes} bytes.");
            }

            memoryStream.Write(buffer, 0, read);
        }

        return memoryStream.ToArray();
    }
}
