using Amazon.S3;
using Amazon.S3.Model;
using KyrolusSous.Storage.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Storage.S3;

public sealed class KyrolusS3Options
{
    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public string? ServiceUrl { get; set; } // MinIO / custom endpoint
    public bool AllowInsecureHttp { get; set; }
    public string Region { get; set; } = "us-east-1";
    public bool ForcePathStyle { get; set; } = true; // Required for MinIO
    public string? DefaultBucket { get; set; }
    public IReadOnlyCollection<string>? AllowedBuckets { get; set; }
    public long MaxRangeBytes { get; set; } = 64L * 1024 * 1024;
    public int MaxListResults { get; set; } = 10_000;
    public TimeSpan MaxPresignedExpiry { get; set; } = TimeSpan.FromDays(7);
}

public sealed class KyrolusS3StorageProvider : IKyrolusStorageProvider, IKyrolusMultipartStorageProvider
{
    private readonly IAmazonS3 _s3Client;
    private readonly KyrolusS3Options _options;

    public KyrolusS3StorageProvider(IAmazonS3 s3Client, IOptions<KyrolusS3Options> options)
    {
        _s3Client = s3Client ?? throw new ArgumentNullException(nameof(s3Client));
        _options = options?.Value ?? new KyrolusS3Options();
    }

    public async Task<KyrolusBlobProperties> UploadAsync(
        string containerName,
        string blobName,
        Stream contentStream,
        KyrolusBlobDescriptor? descriptor = null,
        CancellationToken cancellationToken = default)
    {
        var bucket = ValidateBucket(containerName);
        ValidateKey(blobName);
        ArgumentNullException.ThrowIfNull(contentStream);

        var putRequest = new PutObjectRequest
        {
            BucketName = bucket,
            Key = blobName,
            InputStream = contentStream,
            ContentType = descriptor?.ContentType ?? "application/octet-stream"
        };

        if (descriptor?.Metadata != null)
        {
            foreach (var kvp in descriptor.Metadata)
            {
                putRequest.Metadata.Add(kvp.Key, kvp.Value);
            }
        }

        var response = await _s3Client.PutObjectAsync(putRequest, cancellationToken).ConfigureAwait(false);

        return new KyrolusBlobProperties
        {
            ContainerName = bucket,
            BlobName = blobName,
            ContentLength = contentStream.CanSeek ? contentStream.Length : 0,
            ContentType = putRequest.ContentType,
            ETag = response.ETag,
            LastModified = DateTimeOffset.UtcNow,
            Metadata = descriptor?.Metadata ?? new Dictionary<string, string>()
        };
    }

    public async Task<Stream> DownloadAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
    {
        var bucket = ValidateBucket(containerName);
        ValidateKey(blobName);

        var getRequest = new GetObjectRequest
        {
            BucketName = bucket,
            Key = blobName
        };

        var response = await _s3Client.GetObjectAsync(getRequest, cancellationToken).ConfigureAwait(false);
        return new DisposingResponseStream(response);
    }

    public async Task<Stream> DownloadRangeAsync(string containerName, string blobName, long offset, long length, CancellationToken cancellationToken = default)
    {
        var bucket = ValidateBucket(containerName);
        ValidateKey(blobName);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);

        var maxRange = _options.MaxRangeBytes > 0 ? _options.MaxRangeBytes : 64L * 1024 * 1024;
        if (length > maxRange)
        {
            throw new ArgumentOutOfRangeException(nameof(length), $"Requested range exceeds maximum allowed size of {maxRange} bytes.");
        }

        long end = checked(offset + length - 1);
        var getRequest = new GetObjectRequest
        {
            BucketName = bucket,
            Key = blobName,
            ByteRange = new ByteRange(offset, end)
        };

        var response = await _s3Client.GetObjectAsync(getRequest, cancellationToken).ConfigureAwait(false);
        return new DisposingResponseStream(response);
    }

    public async Task<bool> DeleteAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
    {
        var bucket = ValidateBucket(containerName);
        ValidateKey(blobName);

        try
        {
            await _s3Client.DeleteObjectAsync(bucket, blobName, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public async Task<bool> ExistsAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
    {
        var bucket = ValidateBucket(containerName);
        ValidateKey(blobName);

        try
        {
            var meta = await _s3Client.GetObjectMetadataAsync(bucket, blobName, cancellationToken).ConfigureAwait(false);
            return meta != null;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public async Task<KyrolusBlobProperties?> GetPropertiesAsync(string containerName, string blobName, CancellationToken cancellationToken = default)
    {
        var bucket = ValidateBucket(containerName);
        ValidateKey(blobName);

        try
        {
            var meta = await _s3Client.GetObjectMetadataAsync(bucket, blobName, cancellationToken).ConfigureAwait(false);
            var metadataDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in meta.Metadata.Keys)
            {
                metadataDict[key] = meta.Metadata[key];
            }

            return new KyrolusBlobProperties
            {
                ContainerName = bucket,
                BlobName = blobName,
                ContentLength = meta.ContentLength,
                ContentType = meta.Headers.ContentType,
                ETag = meta.ETag,
                LastModified = meta.LastModified,
                Metadata = metadataDict
            };
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task<string> GetPresignedUrlAsync(string containerName, string blobName, TimeSpan expiry, bool isWrite = false, CancellationToken cancellationToken = default)
    {
        var bucket = ValidateBucket(containerName);
        ValidateKey(blobName);

        var maxExpiry = _options.MaxPresignedExpiry > TimeSpan.Zero ? _options.MaxPresignedExpiry : TimeSpan.FromDays(7);
        if (expiry <= TimeSpan.Zero || expiry > maxExpiry)
        {
            throw new ArgumentOutOfRangeException(nameof(expiry), $"Presigned URL expiry must be between 1 tick and {maxExpiry}.");
        }

        var request = new GetPreSignedUrlRequest
        {
            BucketName = bucket,
            Key = blobName,
            Verb = isWrite ? HttpVerb.PUT : HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(expiry)
        };

        var url = _s3Client.GetPreSignedURL(request);
        return Task.FromResult(url);
    }

    public async Task<IReadOnlyList<KyrolusBlobProperties>> ListBlobsAsync(string containerName, string? prefix = null, CancellationToken cancellationToken = default)
    {
        var bucket = ValidateBucket(containerName);
        var maxResults = _options.MaxListResults > 0 ? _options.MaxListResults : 10_000;
        var result = new List<KyrolusBlobProperties>();
        string? continuationToken = null;

        do
        {
            var request = new ListObjectsV2Request
            {
                BucketName = bucket,
                Prefix = prefix,
                ContinuationToken = continuationToken
            };

            var response = await _s3Client.ListObjectsV2Async(request, cancellationToken).ConfigureAwait(false);
            foreach (var obj in response.S3Objects)
            {
                result.Add(new KyrolusBlobProperties
                {
                    ContainerName = bucket,
                    BlobName = obj.Key,
                    ContentLength = obj.Size,
                    ETag = obj.ETag,
                    LastModified = obj.LastModified
                });

                if (result.Count >= maxResults)
                {
                    return result;
                }
            }

            continuationToken = response.IsTruncated ? response.NextContinuationToken : null;
        }
        while (!string.IsNullOrEmpty(continuationToken));

        return result;
    }

    public async Task<KyrolusBlobProperties> CopyBlobAsync(string sourceContainer, string sourceBlob, string destinationContainer, string destinationBlob, CancellationToken cancellationToken = default)
    {
        var srcBucket = ValidateBucket(sourceContainer);
        ValidateKey(sourceBlob);
        var dstBucket = ValidateBucket(destinationContainer);
        ValidateKey(destinationBlob);

        var copyRequest = new CopyObjectRequest
        {
            SourceBucket = srcBucket,
            SourceKey = sourceBlob,
            DestinationBucket = dstBucket,
            DestinationKey = destinationBlob
        };

        var response = await _s3Client.CopyObjectAsync(copyRequest, cancellationToken).ConfigureAwait(false);
        return new KyrolusBlobProperties
        {
            ContainerName = dstBucket,
            BlobName = destinationBlob,
            ETag = response.ETag,
            LastModified = DateTimeOffset.UtcNow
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
        var bucket = ValidateBucket(containerName);
        ValidateKey(blobName);

        var request = new InitiateMultipartUploadRequest
        {
            BucketName = bucket,
            Key = blobName,
            ContentType = descriptor?.ContentType ?? "application/octet-stream"
        };

        var response = await _s3Client.InitiateMultipartUploadAsync(request, cancellationToken).ConfigureAwait(false);
        return new KyrolusMultipartUploadSession
        {
            UploadId = response.UploadId,
            ContainerName = bucket,
            BlobName = blobName
        };
    }

    private const int MaxMultipartParts = 10_000;

    public async Task<KyrolusMultipartPartInfo> UploadPartAsync(KyrolusMultipartUploadSession session, int partNumber, Stream partStream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.UploadId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(partNumber);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(partNumber, MaxMultipartParts);
        ArgumentNullException.ThrowIfNull(partStream);
        var bucket = ValidateBucket(session.ContainerName);
        ValidateKey(session.BlobName);

        var request = new UploadPartRequest
        {
            BucketName = bucket,
            Key = session.BlobName,
            UploadId = session.UploadId,
            PartNumber = partNumber,
            InputStream = partStream
        };

        var response = await _s3Client.UploadPartAsync(request, cancellationToken).ConfigureAwait(false);
        return new KyrolusMultipartPartInfo
        {
            PartNumber = partNumber,
            ETag = response.ETag,
            Size = partStream.CanSeek ? partStream.Length : 0
        };
    }

    public async Task<KyrolusBlobProperties> CompleteMultipartUploadAsync(KyrolusMultipartUploadSession session, IEnumerable<KyrolusMultipartPartInfo> parts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.UploadId);
        ArgumentNullException.ThrowIfNull(parts);
        var bucket = ValidateBucket(session.ContainerName);
        ValidateKey(session.BlobName);

        var partETags = new List<PartETag>();
        var seenPartNumbers = new HashSet<int>();
        foreach (var part in parts)
        {
            if (part is null)
            {
                throw new ArgumentException("Multipart part entry cannot be null.", nameof(parts));
            }

            if (partETags.Count >= MaxMultipartParts)
            {
                throw new ArgumentException($"Multipart upload exceeds maximum part count of {MaxMultipartParts}.", nameof(parts));
            }

            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(part.PartNumber);
            ArgumentException.ThrowIfNullOrWhiteSpace(part.ETag);
            if (!seenPartNumbers.Add(part.PartNumber))
            {
                throw new ArgumentException($"Duplicate multipart part number '{part.PartNumber}'.", nameof(parts));
            }

            partETags.Add(new PartETag(part.PartNumber, part.ETag));
        }

        if (partETags.Count == 0)
        {
            throw new ArgumentException("At least one multipart part is required.", nameof(parts));
        }

        partETags.Sort(static (a, b) => a.PartNumber.CompareTo(b.PartNumber));

        var request = new CompleteMultipartUploadRequest
        {
            BucketName = bucket,
            Key = session.BlobName,
            UploadId = session.UploadId,
            PartETags = partETags
        };

        var response = await _s3Client.CompleteMultipartUploadAsync(request, cancellationToken).ConfigureAwait(false);
        return new KyrolusBlobProperties
        {
            ContainerName = bucket,
            BlobName = session.BlobName,
            ETag = response.ETag,
            LastModified = DateTimeOffset.UtcNow
        };
    }

    public async Task<bool> AbortMultipartUploadAsync(KyrolusMultipartUploadSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.UploadId);
        var bucket = ValidateBucket(session.ContainerName);
        ValidateKey(session.BlobName);

        var request = new AbortMultipartUploadRequest
        {
            BucketName = bucket,
            Key = session.BlobName,
            UploadId = session.UploadId
        };

        await _s3Client.AbortMultipartUploadAsync(request, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private string ValidateBucket(string containerName)
    {
        var bucket = string.IsNullOrWhiteSpace(containerName) ? _options.DefaultBucket : containerName;
        if (string.IsNullOrWhiteSpace(bucket))
        {
            throw new ArgumentException("Container/bucket name is required.", nameof(containerName));
        }

        if (bucket.Contains('\0') || bucket.Contains('/') || bucket.Contains('\\'))
        {
            throw new ArgumentException($"Invalid bucket name '{bucket}'.", nameof(containerName));
        }

        if (_options.AllowedBuckets is { Count: > 0 })
        {
            if (!_options.AllowedBuckets.Contains(bucket, StringComparer.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException($"Bucket '{bucket}' is not in AllowedBuckets.");
            }
        }
        else if (!string.IsNullOrWhiteSpace(_options.DefaultBucket) &&
                 !string.Equals(bucket, _options.DefaultBucket, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException($"Bucket '{bucket}' does not match configured DefaultBucket.");
        }

        return bucket;
    }

    private static void ValidateKey(string blobName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blobName);
        if (blobName.Contains('\0') || blobName.StartsWith('/') || blobName.StartsWith('\\'))
        {
            throw new ArgumentException($"Invalid blob name '{blobName}'.", nameof(blobName));
        }

        var segments = blobName.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(static s => s is "." or ".."))
        {
            throw new ArgumentException($"Blob name '{blobName}' contains invalid traversal segments.", nameof(blobName));
        }
    }

    private sealed class DisposingResponseStream(GetObjectResponse response) : Stream
    {
        private readonly Stream _inner = response.ResponseStream;

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                response.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKyrolusS3Storage(this IServiceCollection services, Action<KyrolusS3Options>? configure = null)
    {
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.AddOptions<KyrolusS3Options>();

        services.AddSingleton<IAmazonS3>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<KyrolusS3Options>>().Value;
            var config = new AmazonS3Config
            {
                ForcePathStyle = options.ForcePathStyle
            };

            if (!string.IsNullOrEmpty(options.ServiceUrl))
            {
                if (!Uri.TryCreate(options.ServiceUrl, UriKind.Absolute, out var serviceUri) ||
                    (!options.AllowInsecureHttp && !string.Equals(serviceUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException("S3 ServiceUrl must use HTTPS unless AllowInsecureHttp is explicitly enabled.");
                }

                config.ServiceURL = options.ServiceUrl;
            }
            else
            {
                config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(options.Region);
            }

            if (!string.IsNullOrWhiteSpace(options.AccessKey) && !string.IsNullOrWhiteSpace(options.SecretKey))
            {
                return new AmazonS3Client(options.AccessKey, options.SecretKey, config);
            }

            return new AmazonS3Client(config);
        });

        services.AddSingleton<IKyrolusStorageProvider, KyrolusS3StorageProvider>();
        services.AddSingleton<IKyrolusMultipartStorageProvider>(sp => (KyrolusS3StorageProvider)sp.GetRequiredService<IKyrolusStorageProvider>());
        return services;
    }
}
