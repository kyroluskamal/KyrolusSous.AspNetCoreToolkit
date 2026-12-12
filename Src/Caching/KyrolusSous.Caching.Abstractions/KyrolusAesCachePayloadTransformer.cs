namespace KyrolusSous.Caching.Abstractions;

/// <summary>
/// A secure payload transformer that encrypts and authenticates cache byte payloads.
/// Uses AES-GCM (AEAD) with a random 12-byte nonce by default, and Encrypt-then-MAC (AES-CBC + HMAC-SHA256)
/// when a legacy static 16-byte IV is explicitly configured.
/// </summary>
public sealed class KyrolusAesCachePayloadTransformer : IKyrolusCachePayloadTransformer
{
    private const int AesBlockSizeBytes = 16;
    private const int GcmNonceSizeBytes = 12;
    private const int GcmTagSizeBytes = 16;
    private const int HmacSizeBytes = 32;
    private const byte GcmVersionByte = 0x02;
    private const byte StaticIvEtmVersionByte = 0x03;

    private static readonly byte[] StaticEncInfo = "KyrolusSous.Cache.AesCbc.Enc"u8.ToArray();
    private static readonly byte[] StaticMacInfo = "KyrolusSous.Cache.AesCbc.Mac"u8.ToArray();

    private readonly byte[] key;
    private readonly byte[]? staticIv;
    private readonly byte[]? staticEncKey;
    private readonly byte[]? staticMacKey;

    /// <summary>
    /// Initializes a new instance of <see cref="KyrolusAesCachePayloadTransformer"/> with a cryptographic key and optional static IV.
    /// </summary>
    /// <param name="key">The AES symmetric secret key. Must be exactly 16 bytes (AES-128), 24 bytes (AES-192), or 32 bytes (AES-256).</param>
    /// <param name="iv">Optional static 16-byte initialization vector. Leave <c>null</c> (recommended) to use AES-GCM with a random per-payload nonce.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="key"/> or <paramref name="iv"/> has an invalid length.</exception>
    public KyrolusAesCachePayloadTransformer(byte[] key, byte[]? iv = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!IsValidKeySize(key.Length))
        {
            throw new ArgumentException("AES key must be 16, 24, or 32 bytes.", nameof(key));
        }

        if (iv is { Length: > 0 } && iv.Length != AesBlockSizeBytes)
        {
            throw new ArgumentException("AES IV must be 16 bytes.", nameof(iv));
        }

        this.key = key.ToArray();
        if (iv is { Length: > 0 })
        {
            staticIv = iv.ToArray();
            staticEncKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, this.key, this.key.Length, info: StaticEncInfo);
            staticMacKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, this.key, HmacSizeBytes, info: StaticMacInfo);
        }
    }

    /// <summary>
    /// Encrypts and authenticates the plaintext byte payload.
    /// </summary>
    public byte[] Transform(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (staticIv is null)
        {
            var result = new byte[1 + GcmNonceSizeBytes + GcmTagSizeBytes + payload.Length];
            result[0] = GcmVersionByte;

            var nonceSpan = result.AsSpan(1, GcmNonceSizeBytes);
            var tagSpan = result.AsSpan(1 + GcmNonceSizeBytes, GcmTagSizeBytes);
            var cipherSpan = result.AsSpan(1 + GcmNonceSizeBytes + GcmTagSizeBytes, payload.Length);

            RandomNumberGenerator.Fill(nonceSpan);
            using var aesGcm = new AesGcm(key, GcmTagSizeBytes);
            aesGcm.Encrypt(nonceSpan, payload, cipherSpan, tagSpan, associatedData: result.AsSpan(0, 1));
            return result;
        }

        using var aes = Aes.Create();
        aes.Key = staticEncKey!;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.IV = staticIv;

        using var encryptor = aes.CreateEncryptor();
        var cipher = encryptor.TransformFinalBlock(payload, 0, payload.Length);

        var output = new byte[1 + cipher.Length + HmacSizeBytes];
        output[0] = StaticIvEtmVersionByte;
        Buffer.BlockCopy(cipher, 0, output, 1, cipher.Length);

        var mac = ComputeStaticMac(staticMacKey!, staticIv, output.AsSpan(0, 1 + cipher.Length));
        Buffer.BlockCopy(mac, 0, output, 1 + cipher.Length, HmacSizeBytes);
        return output;
    }

    /// <summary>
    /// Verifies authenticity and decrypts the ciphertext byte payload back to original plaintext bytes.
    /// </summary>
    public byte[] Restore(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (staticIv is null)
        {
            const int headerLength = 1 + GcmNonceSizeBytes + GcmTagSizeBytes;
            if (payload.Length < headerLength)
            {
                throw new InvalidOperationException("Encrypted payload is too small.");
            }

            if (payload[0] != GcmVersionByte)
            {
                throw new CryptographicException("Unsupported or corrupted encrypted payload format.");
            }

            var nonceSpan = payload.AsSpan(1, GcmNonceSizeBytes);
            var tagSpan = payload.AsSpan(1 + GcmNonceSizeBytes, GcmTagSizeBytes);
            var cipherSpan = payload.AsSpan(headerLength);
            var plaintext = new byte[cipherSpan.Length];

            using var aesGcm = new AesGcm(key, GcmTagSizeBytes);
            aesGcm.Decrypt(nonceSpan, cipherSpan, tagSpan, plaintext, associatedData: payload.AsSpan(0, 1));
            return plaintext;
        }

        const int minStaticLength = 1 + AesBlockSizeBytes + HmacSizeBytes;
        if (payload.Length < minStaticLength)
        {
            throw new InvalidOperationException("Encrypted payload is too small.");
        }

        if (payload[0] != StaticIvEtmVersionByte)
        {
            throw new CryptographicException("Unsupported or corrupted encrypted payload format.");
        }

        var authenticatedLength = payload.Length - HmacSizeBytes;
        var expectedMac = ComputeStaticMac(staticMacKey!, staticIv, payload.AsSpan(0, authenticatedLength));
        var providedMac = payload.AsSpan(authenticatedLength, HmacSizeBytes);

        if (!CryptographicOperations.FixedTimeEquals(expectedMac, providedMac))
        {
            throw new CryptographicException("Encrypted payload authentication failed.");
        }

        using var aes = Aes.Create();
        aes.Key = staticEncKey!;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.IV = staticIv;

        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(payload, 1, authenticatedLength - 1);
    }

    private static byte[] ComputeStaticMac(byte[] macKey, byte[] iv, ReadOnlySpan<byte> versionAndCiphertext)
    {
        var macInput = new byte[iv.Length + versionAndCiphertext.Length];
        Buffer.BlockCopy(iv, 0, macInput, 0, iv.Length);
        versionAndCiphertext.CopyTo(macInput.AsSpan(iv.Length));
        return HMACSHA256.HashData(macKey, macInput);
    }

    private static bool IsValidKeySize(int size) => size is 16 or 24 or 32;
}
