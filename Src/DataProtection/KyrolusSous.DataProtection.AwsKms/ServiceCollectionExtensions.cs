using System;
using System.Collections.Generic;
using Amazon.KeyManagementService;
using KyrolusSous.DataProtection.Abstractions;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KyrolusSous.DataProtection.AwsKms;

public static class ServiceCollectionExtensions
{
    public static KyrolusDataProtectionBuilder AddKyrolusDataProtectionAwsKms(
        this KyrolusDataProtectionBuilder builder,
        IAmazonKeyManagementService kmsClient,
        string keyId,
        IReadOnlyDictionary<string, string>? encryptionContext = null)
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        if (kmsClient is null) throw new ArgumentNullException(nameof(kmsClient));
        if (string.IsNullOrWhiteSpace(keyId))
        {
            throw new ArgumentException("KeyId is required.", nameof(keyId));
        }

        var options = new KyrolusAwsKmsOptions
        {
            KeyId = keyId,
            EncryptionContext = encryptionContext is null
                ? null
                : new Dictionary<string, string>(encryptionContext, StringComparer.Ordinal)
        };

        builder.Services.Replace(ServiceDescriptor.Singleton(kmsClient));
        builder.Services.Replace(ServiceDescriptor.Singleton(options));

        var encryptor = new KyrolusAwsKmsXmlEncryptor(kmsClient, options);
        builder.Services.Replace(ServiceDescriptor.Singleton<IXmlEncryptor>(encryptor));
        builder.Services.Configure<KeyManagementOptions>(opt => opt.XmlEncryptor = encryptor);

        return builder;
    }

    public static KyrolusDataProtectionBuilder AddKyrolusDataProtectionAwsKms(
        this KyrolusDataProtectionBuilder builder,
        string keyId,
        IReadOnlyDictionary<string, string>? encryptionContext = null)
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        if (string.IsNullOrWhiteSpace(keyId))
        {
            throw new ArgumentException("KeyId is required.", nameof(keyId));
        }

        var options = new KyrolusAwsKmsOptions
        {
            KeyId = keyId,
            EncryptionContext = encryptionContext is null
                ? null
                : new Dictionary<string, string>(encryptionContext, StringComparer.Ordinal)
        };

        builder.Services.Replace(ServiceDescriptor.Singleton<IAmazonKeyManagementService>(_ => new AmazonKeyManagementServiceClient()));
        builder.Services.Replace(ServiceDescriptor.Singleton(options));
        builder.Services.Replace(ServiceDescriptor.Singleton<IXmlEncryptor>(sp =>
            new KyrolusAwsKmsXmlEncryptor(sp.GetRequiredService<IAmazonKeyManagementService>(), options)));
        builder.Services.AddOptions<KeyManagementOptions>()
            .Configure<IXmlEncryptor>((opt, encryptor) => opt.XmlEncryptor = encryptor);

        return builder;
    }
}
