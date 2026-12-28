using System.Reflection;
using System.Text;
using KyrolusSous.Audit.Abstractions;

namespace KyrolusSous.Audit.Core;

internal static class KyrolusAuditHelper
{
    private static readonly string[] DefaultSensitiveKeywords =
    [
        "password",
        "passphrase",
        "pwd",
        "secret",
        "token",
        "apikey",
        "api_key",
        "api-key",
        "clientsecret",
        "client_secret",
        "privatekey",
        "private_key",
        "authorization",
        "bearer",
        "creditcard",
        "credit_card",
        "cardnumber",
        "card_number",
        "cvv",
        "cvc",
        "ssn",
        "socialsecurity",
        "social_security",
        "connectionstring",
        "connection_string",
        "connection-string",
        "sharedaccesskey",
        "sharedaccesssignature",
        "accesskey",
        "access_key",
        "accountkey"
    ];

    public static bool IsSensitiveProperty(string propertyName, KyrolusAuditOptions options)
    {
        if (!options.EnableSensitivePropertyMasking)
        {
            return false;
        }

        if (options.SensitivePropertyNames.Contains(propertyName))
        {
            return true;
        }

        foreach (var keyword in DefaultSensitiveKeywords)
        {
            if (propertyName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static object? MaskIfSensitive(object? value, bool isSensitive, KyrolusAuditOptions options)
    {
        if (!isSensitive || value is null)
        {
            return value;
        }

        return options.MaskedValue;
    }

    public static string? SanitizeMetadata(string? value, KyrolusAuditOptions options)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var maxLength = options.MaxMetadataLength > 0
            ? options.MaxMetadataLength
            : KyrolusAuditOptions.DefaultMaxMetadataLength;

        if (!options.StripMetadataControlCharacters)
        {
            return value.Length <= maxLength ? value : value[..maxLength];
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

    public static bool ShouldAuditEntity(
        Type entityType,
        IEnumerable<PropertyInfo?> properties,
        out bool classAuditable)
    {
        classAuditable = false;
        var classAttr = entityType.GetCustomAttribute<KyrolusAuditableAttribute>(inherit: true);
        if (classAttr is { Enabled: false })
        {
            return false;
        }

        classAuditable = classAttr is { Enabled: true };
        if (classAuditable)
        {
            return true;
        }

        return properties.Any(p =>
            p?.GetCustomAttribute<KyrolusAuditableAttribute>(inherit: true) is { Enabled: true });
    }

    public static bool ShouldAuditProperty(
        string propertyName,
        PropertyInfo? propertyInfo,
        bool classAuditable,
        KyrolusAuditOptions options)
    {
        if (options.IgnoredPropertyNames.Contains(propertyName))
        {
            return false;
        }

        if (propertyInfo?.GetCustomAttribute<KyrolusAuditIgnoreAttribute>(inherit: true) is not null)
        {
            return false;
        }

        var propAttr = propertyInfo?.GetCustomAttribute<KyrolusAuditableAttribute>(inherit: true);
        if (propAttr is { Enabled: false })
        {
            return false;
        }

        if (!classAuditable && propAttr is not { Enabled: true })
        {
            return false;
        }

        return true;
    }
}
