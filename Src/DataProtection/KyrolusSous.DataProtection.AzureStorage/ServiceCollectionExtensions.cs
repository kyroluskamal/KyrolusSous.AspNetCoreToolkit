using Azure.Storage.Blobs;
using KyrolusSous.DataProtection.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace KyrolusSous.DataProtection.AzureStorage;

public static class ServiceCollectionExtensions
{
    public static KyrolusDataProtectionBuilder AddKyrolusDataProtectionAzureBlobStorage(
        this KyrolusDataProtectionBuilder builder,
        string connectionString,
        string containerName,
        string? blobName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Connection string is required.", nameof(connectionString));
        }

        if (string.IsNullOrWhiteSpace(containerName))
        {
            throw new ArgumentException("Container name is required.", nameof(containerName));
        }

        var resolvedBlobName = ResolveBlobName(builder, blobName);
        var blobClient = new BlobClient(connectionString, containerName, resolvedBlobName);
        builder.DataProtection.PersistKeysToAzureBlobStorage(blobClient);
        return builder;
    }

    public static KyrolusDataProtectionBuilder AddKyrolusDataProtectionAzureBlobStorage(
        this KyrolusDataProtectionBuilder builder,
        BlobContainerClient containerClient,
        string? blobName = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(containerClient);
        var resolvedBlobName = ResolveBlobName(builder, blobName);

        var blobClient = containerClient.GetBlobClient(resolvedBlobName);
        builder.DataProtection.PersistKeysToAzureBlobStorage(blobClient);
        return builder;
    }

    private static string ResolveBlobName(KyrolusDataProtectionBuilder builder, string? blobName)
    {
        if (!string.IsNullOrWhiteSpace(blobName))
        {
            return blobName;
        }

        if (string.IsNullOrWhiteSpace(builder.Options.ApplicationName) ||
            string.Equals(builder.Options.ApplicationName, "default", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "A blob name is required when ApplicationName is not explicitly configured to a non-default value.",
                nameof(blobName));
        }

        var sanitized = new string(builder.Options.ApplicationName
            .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '-')
            .ToArray());
        return $"dataprotection-keys-{sanitized}.xml";
    }
}
