using System;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Google.Cloud.Kms.V1;
using Google.Protobuf;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;

namespace KyrolusSous.DataProtection.GoogleKms;

internal sealed class KyrolusGcpKmsXmlEncryptor : IXmlEncryptor
{
    private const int TagSize = 16;
    private const string RootElement = "encryptedKey";
    private const string ProviderElement = "gcpKms";
    private const string KeyNameElement = "keyName";
    private const string DataKeyElement = "dataKey";
    private const string NonceElement = "nonce";
    private const string TagElement = "tag";
    private const string CiphertextElement = "ciphertext";

    private readonly KeyManagementServiceClient kmsClient;
    private readonly KyrolusGcpKmsOptions options;

    public KyrolusGcpKmsXmlEncryptor(KeyManagementServiceClient kmsClient, KyrolusGcpKmsOptions options)
    {
        this.kmsClient = kmsClient ?? throw new ArgumentNullException(nameof(kmsClient));
        this.options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(this.options.CryptoKeyName))
        {
            throw new ArgumentException("CryptoKey name is required.", nameof(options));
        }
        if (string.IsNullOrWhiteSpace(this.options.CryptoKeyName))
        {
            throw new ArgumentException("CryptoKey name is required.", nameof(options));
        }
    }

    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        if (plaintextElement is null) throw new ArgumentNullException(nameof(plaintextElement));

        var plaintextBytes = Encoding.UTF8.GetBytes(plaintextElement.ToString(SaveOptions.DisableFormatting));
        var dataKeyPlain = new byte[32];
        byte[] encryptedKey;
        var nonce = new byte[12];
        var tag = new byte[TagSize];
        var ciphertext = new byte[plaintextBytes.Length];

        try
        {
            RandomNumberGenerator.Fill(dataKeyPlain);
            var kmsAad = BuildKmsAad(options.CryptoKeyName);

            var encryptResponse = kmsClient.Encrypt(new EncryptRequest
            {
                Name = options.CryptoKeyName,
                Plaintext = ByteString.CopyFrom(dataKeyPlain),
                AdditionalAuthenticatedData = ByteString.CopyFrom(kmsAad)
            });

            encryptedKey = encryptResponse.Ciphertext.ToByteArray();

            RandomNumberGenerator.Fill(nonce);
            var gcmAad = BuildGcmAad(options.CryptoKeyName, encryptedKey);

            using var aes = new AesGcm(dataKeyPlain, TagSize);
            aes.Encrypt(nonce, plaintextBytes, ciphertext, tag, gcmAad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
            CryptographicOperations.ZeroMemory(dataKeyPlain);
        }

        var encryptedElement = new XElement(
            RootElement,
            new XElement(
                ProviderElement,
                new XElement(KeyNameElement, options.CryptoKeyName),
                new XElement(DataKeyElement, Convert.ToBase64String(encryptedKey)),
                new XElement(NonceElement, Convert.ToBase64String(nonce)),
                new XElement(TagElement, Convert.ToBase64String(tag))),
            new XElement(CiphertextElement, Convert.ToBase64String(ciphertext)));

        return new EncryptedXmlInfo(encryptedElement, typeof(KyrolusGcpKmsXmlDecryptor));
    }

    internal static byte[] BuildKmsAad(string cryptoKeyName)
    {
        return Encoding.UTF8.GetBytes($"kyrolus-gcpkms-v1|{cryptoKeyName}");
    }

    internal static byte[] BuildGcmAad(string cryptoKeyName, byte[] encryptedKey)
    {
        return Encoding.UTF8.GetBytes($"kyrolus-gcpkms-v1|{cryptoKeyName}|{Convert.ToBase64String(encryptedKey)}");
    }

    internal static byte[] GetRequiredBase64(XElement parent, string name)
    {
        var value = parent.Element(name)?.Value;
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"Missing '{name}' element.");
        }

        return Convert.FromBase64String(value);
    }
}

internal sealed class KyrolusGcpKmsXmlDecryptor : IXmlDecryptor
{
    private const int TagSize = 16;
    private const string ProviderElement = "gcpKms";
    private const string KeyNameElement = "keyName";
    private const string DataKeyElement = "dataKey";
    private const string NonceElement = "nonce";
    private const string TagElement = "tag";
    private const string CiphertextElement = "ciphertext";

    private readonly KeyManagementServiceClient kmsClient;
    private readonly KyrolusGcpKmsOptions options;

    public KyrolusGcpKmsXmlDecryptor(KeyManagementServiceClient kmsClient, KyrolusGcpKmsOptions options)
    {
        this.kmsClient = kmsClient ?? throw new ArgumentNullException(nameof(kmsClient));
        this.options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(this.options.CryptoKeyName))
        {
            throw new ArgumentException("CryptoKey name is required.", nameof(options));
        }
    }

    public XElement Decrypt(XElement encryptedElement)
    {
        if (encryptedElement is null) throw new ArgumentNullException(nameof(encryptedElement));

        var provider = encryptedElement.Element(ProviderElement)
            ?? throw new InvalidDataException("Missing gcpKms element.");

        var keyName = provider.Element(KeyNameElement)?.Value;
        if (!string.IsNullOrWhiteSpace(keyName) &&
            !string.Equals(keyName, options.CryptoKeyName, StringComparison.Ordinal))
        {
            throw new CryptographicException("GCP KMS envelope keyName does not match the configured CryptoKeyName.");
        }

        var encryptedKey = KyrolusGcpKmsXmlEncryptor.GetRequiredBase64(provider, DataKeyElement);
        var nonce = KyrolusGcpKmsXmlEncryptor.GetRequiredBase64(provider, NonceElement);
        var tag = KyrolusGcpKmsXmlEncryptor.GetRequiredBase64(provider, TagElement);
        var ciphertext = KyrolusGcpKmsXmlEncryptor.GetRequiredBase64(encryptedElement, CiphertextElement);

        var kmsAad = KyrolusGcpKmsXmlEncryptor.BuildKmsAad(options.CryptoKeyName);
        var decryptResponse = kmsClient.Decrypt(new DecryptRequest
        {
            Name = options.CryptoKeyName,
            Ciphertext = ByteString.CopyFrom(encryptedKey),
            AdditionalAuthenticatedData = ByteString.CopyFrom(kmsAad)
        });

        var dataKeyPlain = decryptResponse.Plaintext.ToByteArray();
        var plaintext = new byte[ciphertext.Length];

        try
        {
            var gcmAad = KyrolusGcpKmsXmlEncryptor.BuildGcmAad(options.CryptoKeyName, encryptedKey);
            using var aes = new AesGcm(dataKeyPlain, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, gcmAad);

            var xml = Encoding.UTF8.GetString(plaintext);
            return XElement.Parse(xml);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(dataKeyPlain);
        }
    }
}
