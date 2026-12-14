using System.Security.Cryptography;
using System.Text;

namespace KyrolusSous.Auth.Mfa;

/// <summary>
/// Service implementation for managing single-use recovery codes.
/// </summary>
public sealed class KyrolusRecoveryCodeService : IKyrolusRecoveryCodeService
{
    private const string CodeAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ"; // Unambiguous characters (no 0, 1, I, O)
    private const string Pbkdf2Prefix = "$pbkdf2-sha256$";
    private const int Pbkdf2Iterations = 100_000;
    private const int SaltSizeBytes = 16;
    private const int HashSizeBytes = 32;

    public IReadOnlyList<string> GenerateRecoveryCodes(int count = 10, int length = 10)
    {
        count = Math.Clamp(count, 1, 100);
        length = Math.Clamp(length, 10, 64);

        var codes = new List<string>(count);
        var bytes = new byte[length];

        for (var i = 0; i < count; i++)
        {
            RandomNumberGenerator.Fill(bytes);
            var sb = new StringBuilder(length);
            for (var j = 0; j < length; j++)
            {
                sb.Append(CodeAlphabet[bytes[j] % CodeAlphabet.Length]);
            }
            codes.Add(sb.ToString());
        }

        return codes;
    }

    public string HashRecoveryCode(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        var normalized = NormalizeCode(code);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("Recovery code cannot consist solely of whitespace or hyphens.", nameof(code));
        }

        var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        var derived = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(normalized),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            HashSizeBytes);

        return $"{Pbkdf2Prefix}{Pbkdf2Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(derived)}";
    }

    public bool VerifyRecoveryCode(string rawCode, string storedHash)
    {
        if (string.IsNullOrWhiteSpace(rawCode) || string.IsNullOrWhiteSpace(storedHash))
        {
            return false;
        }

        var normalized = NormalizeCode(rawCode);
        if (normalized.Length == 0)
        {
            return false;
        }

        var trimmedHash = storedHash.Trim();
        if (trimmedHash.StartsWith(Pbkdf2Prefix, StringComparison.Ordinal))
        {
            var parts = trimmedHash.Split('$', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 4 ||
                !int.TryParse(parts[1], out var iterations) ||
                iterations < 10_000 || iterations > 1_000_000)
            {
                return false;
            }

            try
            {
                var salt = Convert.FromBase64String(parts[2]);
                var expected = Convert.FromBase64String(parts[3]);
                if (salt.Length < 8 || expected.Length == 0)
                {
                    return false;
                }

                var actual = Rfc2898DeriveBytes.Pbkdf2(
                    Encoding.UTF8.GetBytes(normalized),
                    salt,
                    iterations,
                    HashAlgorithmName.SHA256,
                    expected.Length);

                return CryptographicOperations.FixedTimeEquals(actual, expected);
            }
            catch (FormatException)
            {
                return false;
            }
        }

        // Legacy unsalted SHA-256 hex format backward compatibility for existing persisted codes.
        var legacyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        var candidateBytes = Encoding.UTF8.GetBytes(legacyHash);
        var storedBytes = Encoding.UTF8.GetBytes(trimmedHash.ToUpperInvariant());
        return CryptographicOperations.FixedTimeEquals(candidateBytes, storedBytes);
    }

    private static string NormalizeCode(string code)
        => code.Trim().ToUpperInvariant().Replace(" ", "").Replace("-", "");
}
