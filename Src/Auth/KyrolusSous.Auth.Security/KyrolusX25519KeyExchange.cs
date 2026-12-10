using System.Security.Cryptography;

namespace KyrolusSous.Auth.Security;

/// <summary>
/// Represents an ephemeral or persistent X25519 key pair generated via .NET 11's native <see cref="X25519DiffieHellman"/>.
/// </summary>
public sealed record KyrolusX25519KeyPair(byte[] PublicKey, byte[] PrivateKey) : IDisposable
{
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(PrivateKey);
    }
}

/// <summary>
/// Contract for modern elliptic-curve Diffie-Hellman (X25519, RFC 7748) key exchange and HKDF-SHA256 key derivation.
/// </summary>
public interface IKyrolusKeyExchangeService
{
    /// <summary>
    /// Generates a new X25519 key pair.
    /// </summary>
    KyrolusX25519KeyPair GenerateKeyPair();

    /// <summary>
    /// Derives the raw 32-byte X25519 shared secret from a local private key and a peer's raw 32-byte public key.
    /// </summary>
    byte[] DeriveRawSharedSecret(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> peerPublicKey);

    /// <summary>
    /// Derives a symmetric key of <paramref name="outputLength"/> bytes using X25519 + HKDF-SHA256.
    /// </summary>
    byte[] DeriveSymmetricKey(
        ReadOnlySpan<byte> privateKey,
        ReadOnlySpan<byte> peerPublicKey,
        int outputLength = 32,
        ReadOnlySpan<byte> salt = default,
        ReadOnlySpan<byte> info = default);
}

/// <summary>
/// AOT-friendly RFC 7748 X25519 key exchange service backed by .NET 11's built-in <see cref="X25519DiffieHellman"/>.
/// </summary>
public sealed class KyrolusX25519KeyExchangeService : IKyrolusKeyExchangeService
{
    /// <inheritdoc />
    public KyrolusX25519KeyPair GenerateKeyPair()
    {
        using var ecdh = X25519DiffieHellman.GenerateKey();
        return new KyrolusX25519KeyPair(ecdh.ExportPublicKey(), ecdh.ExportPrivateKey());
    }

    /// <inheritdoc />
    public byte[] DeriveRawSharedSecret(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> peerPublicKey)
    {
        using var local = X25519DiffieHellman.ImportPrivateKey(privateKey);
        var secret = new byte[32];
        local.DeriveRawSecretAgreement(peerPublicKey, secret);
        return secret;
    }

    /// <inheritdoc />
    public byte[] DeriveSymmetricKey(
        ReadOnlySpan<byte> privateKey,
        ReadOnlySpan<byte> peerPublicKey,
        int outputLength = 32,
        ReadOnlySpan<byte> salt = default,
        ReadOnlySpan<byte> info = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputLength);

        var rawSecret = DeriveRawSharedSecret(privateKey, peerPublicKey);
        try
        {
            var output = new byte[outputLength];
            HKDF.DeriveKey(HashAlgorithmName.SHA256, rawSecret, output, salt, info);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawSecret);
        }
    }
}
