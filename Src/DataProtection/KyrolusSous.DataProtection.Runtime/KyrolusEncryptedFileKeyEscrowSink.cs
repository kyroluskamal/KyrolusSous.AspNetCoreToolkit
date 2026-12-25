using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using KyrolusSous.DataProtection.Abstractions;
using Microsoft.AspNetCore.DataProtection.KeyManagement;

namespace KyrolusSous.DataProtection.Runtime;

public sealed class KyrolusEncryptedFileKeyEscrowSink(
    string directoryPath,
    KyrolusDataProtectionKeyEscrowEncryptionOptions options)
    : IKeyEscrowSink
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly string directoryPath = string.IsNullOrWhiteSpace(directoryPath)
        ? throw new ArgumentException("Directory path is required.", nameof(directoryPath))
        : directoryPath;
    private readonly KyrolusDataProtectionKeyEscrowEncryptionOptions options =
        options ?? throw new ArgumentNullException(nameof(options));

    public void Store(Guid keyId, XElement element)
    {
        var filePath = Path.Combine(directoryPath, $"{keyId}.xml");
        var xml = element.ToString(SaveOptions.DisableFormatting);
        var payload = options.Enabled
            ? EncryptPayload(keyId, xml)
            : xml;

        KyrolusDataProtectionKeyBackupService.WritePrivateTextFileAtomic(directoryPath, filePath, payload);
    }

    private string EncryptPayload(Guid keyId, string xml)
    {
        var (key, shouldZeroKey) = ResolveKey();
        byte[]? plaintext = null;
        try
        {
            plaintext = Encoding.UTF8.GetBytes(xml);
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var tag = new byte[TagSize];
            var cipher = new byte[plaintext.Length];
            var aad = Encoding.UTF8.GetBytes($"kyrolus-escrow-v1|{options.PayloadPrefix}|{keyId:D}");

            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, cipher, tag, aad);

            var combined = new byte[nonce.Length + tag.Length + cipher.Length];
            Buffer.BlockCopy(nonce, 0, combined, 0, nonce.Length);
            Buffer.BlockCopy(tag, 0, combined, nonce.Length, tag.Length);
            Buffer.BlockCopy(cipher, 0, combined, nonce.Length + tag.Length, cipher.Length);

            return options.PayloadPrefix + Convert.ToBase64String(combined);
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }

            if (shouldZeroKey)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    private (byte[] Key, bool ShouldZero) ResolveKey()
    {
        if (options.EncryptionKey is { Length: > 0 })
        {
            ValidateKey(options.EncryptionKey);
            return (options.EncryptionKey, false);
        }

        if (!string.IsNullOrWhiteSpace(options.EncryptionKeyBase64))
        {
            var key = Convert.FromBase64String(options.EncryptionKeyBase64);
            ValidateKey(key);
            return (key, true);
        }

        throw new InvalidOperationException(
            "Escrow encryption is enabled but no encryption key was provided.");
    }

    private static void ValidateKey(byte[] key)
    {
        if (key.Length is 16 or 24 or 32)
        {
            return;
        }

        throw new InvalidOperationException(
            "Escrow encryption key must be 16, 24, or 32 bytes.");
    }
}
