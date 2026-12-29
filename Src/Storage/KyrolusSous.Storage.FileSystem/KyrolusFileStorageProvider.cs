using System.Text.Json;
using KyrolusSous.Storage.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Storage.FileSystem;

public sealed class KyrolusFileStorageOptions
{
    public string RootPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "KyrolusStorage");
    public int MaxListResults { get; set; } = 10_000;
    public int MaxMultipartParts { get; set; } = 10_000;
}

public sealed class KyrolusFileStorageProvider : IKyrolusStorageProvider, IKyrolusMultipartStorageProvider
{
    private const string SessionManifestFileName = ".session.json";
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private readonly string _rootPath;
    private readonly string _rootPathWithSeparator;
    private readonly string _multipartRootPath;
    private readonly string _multipartRootWithSeparator;
    private readonly int _maxListResults;
    private readonly int _maxMultipartParts;

    public KyrolusFileStorageProvider(IOptions<KyrolusFileStorageOptions> options)
        : this(
            options?.Value?.RootPath ?? Path.Combine(AppContext.BaseDirectory, "KyrolusStorage"),
            options?.Value?.MaxListResults ?? 10_000,
            options?.Value?.MaxMultipartParts ?? 10_000)
    {
    }

    public KyrolusFileStorageProvider(string rootPath, int maxListResults = 10_000, int maxMultipartParts = 10_000)
    {
        var rawRoot = string.IsNullOrWhiteSpace(rootPath) ? Path.Combine(AppContext.BaseDirectory, "KyrolusStorage") : rootPath;
        _rootPath = Path.GetFullPath(rawRoot);
        _rootPathWithSeparator = EnsureTrailingSeparator(_rootPath);
        _multipartRootPath = Path.GetFullPath(Path.Combine(_rootPath, ".multipart"));
        _multipartRootWithSeparator = EnsureTrailingSeparator(_multipartRootPath);
        _maxListResults = maxListResults > 0 ? maxListResults : 10_000;
        _maxMultipartParts = maxMultipartParts > 0 ? maxMultipartParts : 10_000;
        Directory.CreateDirectory(_rootPath);
    }

    public async Task<KyrolusBlobProperties> UploadAsync(
        string containerName,
        string blobName,
        Stream contentStream,
        KyrolusBlobDescriptor? descriptor = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(blobName);
        ArgumentNullException.ThrowIfNull(contentStream);

        var filePath = GetFilePath(containerName, blobName);
        var dirName = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dirName))
        {
            Directory.CreateDirectory(dirName);
        }

        var tempPath = filePath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await contentStream.CopyToAsync(fileStream, cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }

        var fileInfo = new FileInfo(filePath);
        return new KyrolusBlobProperties
        {
            ContainerName = containerName,
            BlobName = blobName,
            ContentLength = fileInfo.Length,
            ContentType = descriptor?.ContentType ?? GetMimeType(blobName),
            LastModified = fileInfo.LastWriteTimeUtc,
            Metadata = descriptor?.Metadata ?? new Dictionary<string, string>()
        };
    }

    public Task<Stream> DownloadAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
    {
        var filePath = GetFilePath(containerName, blobName);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"Blob '{blobName}' does not exist in container '{containerName}'.");
        }

        var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Task.FromResult<Stream>(stream);
    }

    public Task<Stream> DownloadRangeAsync(string containerName, string blobName, long offset, long length, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        var filePath = GetFilePath(containerName, blobName);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"Blob '{blobName}' does not exist in container '{containerName}'.");
        }

        var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var effectiveLength = offset >= fileStream.Length ? 0L : Math.Min(length, fileStream.Length - offset);
        if (effectiveLength > 0)
        {
            fileStream.Seek(offset, SeekOrigin.Begin);
        }

        Stream bounded = new BoundedReadStream(fileStream, effectiveLength);
        return Task.FromResult(bounded);
    }

    public Task<bool> DeleteAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
    {
        var filePath = GetFilePath(containerName, blobName);
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
            return Task.FromResult(true);
        }

        return Task.FromResult(false);
    }

    public Task<bool> ExistsAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
    {
        var filePath = GetFilePath(containerName, blobName);
        return Task.FromResult(File.Exists(filePath));
    }

    public Task<KyrolusBlobProperties?> GetPropertiesAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
    {
        var filePath = GetFilePath(containerName, blobName);
        if (!File.Exists(filePath))
        {
            return Task.FromResult<KyrolusBlobProperties?>(null);
        }

        var fileInfo = new FileInfo(filePath);
        var props = new KyrolusBlobProperties
        {
            ContainerName = containerName,
            BlobName = blobName,
            ContentLength = fileInfo.Length,
            ContentType = GetMimeType(blobName),
            LastModified = fileInfo.LastWriteTimeUtc
        };

        return Task.FromResult<KyrolusBlobProperties?>(props);
    }

    public Task<string> GetPresignedUrlAsync(string containerName, string blobName, TimeSpan expiry, bool isWrite = false, CancellationToken cancellationToken = default)
    {
        _ = GetFilePath(containerName, blobName);
        throw new NotSupportedException("Presigned URLs are not supported by KyrolusFileStorageProvider.");
    }

    public Task<IReadOnlyList<KyrolusBlobProperties>> ListBlobsAsync(string containerName, string? prefix = null, CancellationToken cancellationToken = default)
    {
        var containerDir = GetContainerPath(containerName);
        if (!Directory.Exists(containerDir))
        {
            return Task.FromResult<IReadOnlyList<KyrolusBlobProperties>>([]);
        }

        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        var result = new List<KyrolusBlobProperties>();

        foreach (var file in Directory.EnumerateFiles(containerDir, "*", enumOptions))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file.Contains(".tmp.", StringComparison.Ordinal))
            {
                continue;
            }

            var relativePath = Path.GetRelativePath(containerDir, file).Replace('\\', '/');
            if (prefix is not null && !relativePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fileInfo = new FileInfo(file);
            result.Add(new KyrolusBlobProperties
            {
                ContainerName = containerName,
                BlobName = relativePath,
                ContentLength = fileInfo.Length,
                ContentType = GetMimeType(relativePath),
                LastModified = fileInfo.LastWriteTimeUtc
            });

            if (result.Count >= _maxListResults)
            {
                break;
            }
        }

        return Task.FromResult<IReadOnlyList<KyrolusBlobProperties>>(result);
    }

    public async Task<KyrolusBlobProperties> CopyBlobAsync(string sourceContainer, string sourceBlob, string destinationContainer, string destinationBlob, CancellationToken cancellationToken = default)
    {
        var srcPath = GetFilePath(sourceContainer, sourceBlob);
        var destPath = GetFilePath(destinationContainer, destinationBlob);

        if (!File.Exists(srcPath))
        {
            throw new FileNotFoundException($"Source blob '{sourceBlob}' in container '{sourceContainer}' was not found.");
        }

        var destDir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        File.Copy(srcPath, destPath, overwrite: true);

        var srcProps = await GetPropertiesAsync(sourceContainer, sourceBlob, cancellationToken).ConfigureAwait(false);
        return new KyrolusBlobProperties
        {
            ContainerName = destinationContainer,
            BlobName = destinationBlob,
            ContentLength = srcProps?.ContentLength ?? 0,
            ContentType = srcProps?.ContentType ?? GetMimeType(destinationBlob),
            LastModified = DateTimeOffset.UtcNow,
            Metadata = srcProps?.Metadata ?? new Dictionary<string, string>()
        };
    }

    public async Task<KyrolusBlobProperties> MoveBlobAsync(string sourceContainer, string sourceBlob, string destinationContainer, string destinationBlob, CancellationToken cancellationToken = default)
    {
        var result = await CopyBlobAsync(sourceContainer, sourceBlob, destinationContainer, destinationBlob, cancellationToken).ConfigureAwait(false);
        await DeleteAsync(sourceContainer, sourceBlob, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<KyrolusMultipartUploadSession> InitiateMultipartUploadAsync(string containerName, string blobName, KyrolusBlobDescriptor? descriptor = null, CancellationToken cancellationToken = default)
    {
        // Validate container and blob names up front to prevent traversal on completion.
        _ = GetFilePath(containerName, blobName);

        var uploadId = Guid.NewGuid().ToString("N");
        var partsDir = GetMultipartDirectoryPath(uploadId);
        Directory.CreateDirectory(partsDir);

        var manifest = new MultipartSessionManifest(containerName, blobName);
        var manifestPath = Path.Combine(partsDir, SessionManifestFileName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest), cancellationToken).ConfigureAwait(false);

        return new KyrolusMultipartUploadSession
        {
            UploadId = uploadId,
            ContainerName = containerName,
            BlobName = blobName
        };
    }

    public async Task<KyrolusMultipartPartInfo> UploadPartAsync(KyrolusMultipartUploadSession session, int partNumber, Stream partStream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(partNumber);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(partNumber, _maxMultipartParts);
        ArgumentNullException.ThrowIfNull(partStream);

        var partsDir = GetMultipartDirectoryPath(session.UploadId);
        await EnsureSessionMatchesAsync(partsDir, session, cancellationToken).ConfigureAwait(false);

        var partPath = Path.Combine(partsDir, $"part_{partNumber:D6}.dat");
        if (!File.Exists(partPath) && Directory.EnumerateFiles(partsDir, "part_*.dat").Count() >= _maxMultipartParts)
        {
            throw new ArgumentException($"Multipart upload exceeds maximum part count of {_maxMultipartParts}.", nameof(partNumber));
        }

        var tempPath = partPath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await partStream.CopyToAsync(fs, cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, partPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }

        var partInfo = new FileInfo(partPath);
        return new KyrolusMultipartPartInfo
        {
            PartNumber = partNumber,
            ETag = $"\"part-{partNumber}-{partInfo.Length}\"",
            Size = partInfo.Length
        };
    }

    public async Task<KyrolusBlobProperties> CompleteMultipartUploadAsync(KyrolusMultipartUploadSession session, IEnumerable<KyrolusMultipartPartInfo> parts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(parts);

        var partsDir = GetMultipartDirectoryPath(session.UploadId);
        await EnsureSessionMatchesAsync(partsDir, session, cancellationToken).ConfigureAwait(false);

        var boundedParts = new List<KyrolusMultipartPartInfo>();
        var seenPartNumbers = new HashSet<int>();
        foreach (var part in parts)
        {
            if (part is null)
            {
                throw new ArgumentException("Multipart part entry cannot be null.", nameof(parts));
            }

            if (boundedParts.Count >= _maxMultipartParts)
            {
                throw new ArgumentException($"Multipart upload exceeds maximum part count of {_maxMultipartParts}.", nameof(parts));
            }

            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(part.PartNumber);
            if (!seenPartNumbers.Add(part.PartNumber))
            {
                throw new ArgumentException($"Duplicate multipart part number '{part.PartNumber}'.", nameof(parts));
            }

            boundedParts.Add(part);
        }

        if (boundedParts.Count == 0)
        {
            throw new ArgumentException("At least one multipart part is required.", nameof(parts));
        }

        boundedParts.Sort(static (a, b) => a.PartNumber.CompareTo(b.PartNumber));
        var sortedParts = boundedParts;

        var finalPath = GetFilePath(session.ContainerName, session.BlobName);

        var dirName = Path.GetDirectoryName(finalPath);
        if (!string.IsNullOrEmpty(dirName))
        {
            Directory.CreateDirectory(dirName);
        }

        var tempPath = finalPath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            using (var finalFs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                foreach (var part in sortedParts)
                {
                    var partPath = Path.Combine(partsDir, $"part_{part.PartNumber:D6}.dat");
                    if (!File.Exists(partPath))
                    {
                        throw new FileNotFoundException($"Multipart part '{part.PartNumber}' was not found.");
                    }

                    var partInfo = new FileInfo(partPath);
                    if (part.Size > 0 && partInfo.Length != part.Size)
                    {
                        throw new InvalidDataException($"Multipart part '{part.PartNumber}' size mismatch.");
                    }

                    var expectedEtag = $"\"part-{part.PartNumber}-{partInfo.Length}\"";
                    if (!string.IsNullOrWhiteSpace(part.ETag) &&
                        !string.Equals(part.ETag, expectedEtag, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException($"Multipart part '{part.PartNumber}' ETag mismatch.");
                    }

                    using var partFs = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                    await partFs.CopyToAsync(finalFs, cancellationToken).ConfigureAwait(false);
                }
            }

            File.Move(tempPath, finalPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }

        if (Directory.Exists(partsDir))
        {
            Directory.Delete(partsDir, recursive: true);
        }

        var fileInfo = new FileInfo(finalPath);
        return new KyrolusBlobProperties
        {
            ContainerName = session.ContainerName,
            BlobName = session.BlobName,
            ContentLength = fileInfo.Length,
            ContentType = GetMimeType(session.BlobName),
            LastModified = fileInfo.LastWriteTimeUtc
        };
    }

    public async Task<bool> AbortMultipartUploadAsync(KyrolusMultipartUploadSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var partsDir = GetMultipartDirectoryPath(session.UploadId);
        if (!Directory.Exists(partsDir))
        {
            return false;
        }

        await EnsureSessionMatchesAsync(partsDir, session, cancellationToken).ConfigureAwait(false);
        Directory.Delete(partsDir, recursive: true);
        return true;
    }

    private static async Task EnsureSessionMatchesAsync(string partsDir, KyrolusMultipartUploadSession session, CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(partsDir, SessionManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new InvalidOperationException($"Multipart upload session '{session.UploadId}' does not exist.");
        }

        var json = await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false);
        var manifest = JsonSerializer.Deserialize<MultipartSessionManifest>(json);
        if (manifest is null ||
            !string.Equals(manifest.ContainerName, session.ContainerName, StringComparison.Ordinal) ||
            !string.Equals(manifest.BlobName, session.BlobName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Multipart upload session '{session.UploadId}' does not match the specified container and blob.");
        }
    }

    private sealed record MultipartSessionManifest(string ContainerName, string BlobName);

    private string GetContainerPath(string containerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        if (containerName.Contains('\0') ||
            containerName.Contains(':') ||
            containerName.Contains('/') ||
            containerName.Contains('\\') ||
            containerName is "." or ".." ||
            containerName.EndsWith('.') ||
            char.IsWhiteSpace(containerName[0]) ||
            char.IsWhiteSpace(containerName[^1]) ||
            string.Equals(containerName, ".multipart", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Invalid container name '{containerName}'.", nameof(containerName));
        }

        var fullContainerPath = Path.GetFullPath(Path.Combine(_rootPath, containerName));
        if (!fullContainerPath.StartsWith(_rootPathWithSeparator, PathComparison) ||
            string.Equals(fullContainerPath, _multipartRootPath, PathComparison) ||
            fullContainerPath.StartsWith(_multipartRootWithSeparator, PathComparison) ||
            string.Equals(Path.GetFileName(fullContainerPath), ".multipart", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Container name '{containerName}' resolves outside storage root.", nameof(containerName));
        }

        EnsureNoReparsePoints(fullContainerPath, _rootPath);
        return fullContainerPath;
    }

    private string GetFilePath(string containerName, string blobName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blobName);
        if (blobName.Contains('\0') || blobName.Contains(':') || Path.IsPathRooted(blobName))
        {
            throw new ArgumentException($"Invalid blob name '{blobName}'.", nameof(blobName));
        }

        var segments = blobName.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(static s =>
                s is "." or ".." ||
                s.Contains("..", StringComparison.Ordinal) ||
                s.EndsWith('.') ||
                char.IsWhiteSpace(s[^1])))
        {
            throw new ArgumentException($"Blob name '{blobName}' contains invalid path traversal segments.", nameof(blobName));
        }

        var containerDir = GetContainerPath(containerName);
        var containerDirWithSeparator = EnsureTrailingSeparator(containerDir);
        var relativePath = Path.Combine(segments);
        var fullPath = Path.GetFullPath(Path.Combine(containerDir, relativePath));

        if (!fullPath.StartsWith(containerDirWithSeparator, PathComparison))
        {
            throw new ArgumentException($"Blob name '{blobName}' resolves outside container root.", nameof(blobName));
        }

        EnsureNoReparsePoints(fullPath, containerDir);
        return fullPath;
    }

    private string GetMultipartDirectoryPath(string uploadId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uploadId);
        foreach (var ch in uploadId)
        {
            if (!char.IsLetterOrDigit(ch) && ch is not '-' and not '_')
            {
                throw new ArgumentException($"Invalid multipart upload ID '{uploadId}'.", nameof(uploadId));
            }
        }

        var fullPath = Path.GetFullPath(Path.Combine(_multipartRootPath, uploadId));
        if (!fullPath.StartsWith(_multipartRootWithSeparator, PathComparison))
        {
            throw new ArgumentException($"Upload ID '{uploadId}' resolves outside multipart directory.", nameof(uploadId));
        }

        EnsureNoReparsePoints(fullPath, _rootPath);
        return fullPath;
    }

    private static void EnsureNoReparsePoints(string targetPath, string rootPath)
    {
        var relative = Path.GetRelativePath(rootPath, targetPath);
        if (string.IsNullOrEmpty(relative) || relative == ".")
        {
            return;
        }

        var current = rootPath;
        foreach (var segment in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!Path.Exists(current))
            {
                break;
            }

            var attrs = File.GetAttributes(current);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException("Storage path traverses a symbolic link or reparse point.");
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        if (File.Exists(path))
        {
            try { File.Delete(path); } catch { }
        }
    }

    private sealed class BoundedReadStream(Stream inner, long maxBytes) : Stream
    {
        private readonly long _maxBytes = maxBytes;
        private long _remaining = maxBytes;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _maxBytes;
        public override long Position
        {
            get => _maxBytes - _remaining;
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining <= 0) return 0;
            var toRead = (int)Math.Min(count, _remaining);
            var read = inner.Read(buffer, offset, toRead);
            _remaining -= read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_remaining <= 0) return 0;
            var slice = buffer.Length > _remaining ? buffer[..(int)_remaining] : buffer;
            var read = await inner.ReadAsync(slice, cancellationToken).ConfigureAwait(false);
            _remaining -= read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string EnsureTrailingSeparator(string path)
        => Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

    private static string GetMimeType(string filename)
    {
        var ext = Path.GetExtension(filename).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".pdf" => "application/pdf",
            ".json" => "application/json",
            ".txt" => "text/plain",
            ".zip" => "application/zip",
            _ => "application/octet-stream"
        };
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKyrolusFileStorage(this IServiceCollection services, Action<KyrolusFileStorageOptions>? configure = null)
    {
        if (configure != null)
        {
            services.Configure(configure);
        }

        services.AddSingleton<IKyrolusStorageProvider, KyrolusFileStorageProvider>();
        services.AddSingleton<IKyrolusMultipartStorageProvider>(sp => (KyrolusFileStorageProvider)sp.GetRequiredService<IKyrolusStorageProvider>());
        return services;
    }
}
