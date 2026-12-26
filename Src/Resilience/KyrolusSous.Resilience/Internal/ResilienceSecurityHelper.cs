using System.Security.Cryptography;
using System.Text;

namespace KyrolusSous.Resilience;

internal static class ResilienceSecurityHelper
{
    public const int DefaultMaxLogLength = 128;
    public const int DefaultMaxKeyLength = 256;

    public static string SanitizeForLog(string? value, int maxLength = DefaultMaxLogLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(Math.Min(value.Length, maxLength));
        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            sb.Append(ch);
            if (sb.Length >= maxLength)
            {
                break;
            }
        }

        return sb.ToString();
    }

    public static string NormalizeBoundedKey(string key, int maxLength = DefaultMaxKeyLength)
    {
        if (key.Length <= maxLength)
        {
            return key;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return $"sha256:{Convert.ToHexStringLower(hash)}";
    }
}
