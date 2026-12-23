using System.Text.RegularExpressions;

namespace KyrolusSous.Payments.Abstractions;

public static partial class KyrolusPaymentDataMasker
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly Regex CardRegex = new(@"(?<!\d)(?:\d[ -]*?){13,19}(?!\d)", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex CvvRegex = new(@"(?i)(""?(?:cvv|cvc|securityCode|security_code|csc)""?\s*[:=]\s*)(?:""(?:\\.|[^""\\])*""|'[^']*'|\d{3,4})", RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex SecretRegex = new(@"(?i)(""?(?:apiKey|secretKey|clientSecret|api_key|secret_key|client_secret|password|passwd|webhookSecret|webhook_secret|access_token|accessToken|refresh_token|refreshToken|authorization|x-api-key|hmac|signature|cko-signature|hashstring)""?\s*[:=]\s*)(?:""(?:\\.|[^""\\])*""|'[^']*'|[^\s,;&}]+)", RegexOptions.Compiled, RegexTimeout);

    public static string MaskCardNumber(string? cardNumber)
    {
        if (string.IsNullOrWhiteSpace(cardNumber)) return string.Empty;

        var digits = Regex.Replace(cardNumber, @"\D", "", RegexOptions.None, RegexTimeout);
        if (digits.Length <= 4) return "****";
        if (digits.Length < 13)
        {
            return $"{new string('*', digits.Length - 4)}{digits[^4..]}";
        }

        var first6 = digits[..6];
        var last4 = digits[^4..];
        var masked = new string('*', digits.Length - 10);

        return $"{first6}{masked}{last4}";
    }

    public static string RedactSensitivePayload(string? rawJsonOrText)
    {
        if (string.IsNullOrWhiteSpace(rawJsonOrText)) return string.Empty;

        var redacted = CvvRegex.Replace(rawJsonOrText, "$1\"***\"");
        redacted = SecretRegex.Replace(redacted, "$1\"[REDACTED]\"");

        redacted = CardRegex.Replace(redacted, match =>
        {
            var clean = Regex.Replace(match.Value, @"\D", "", RegexOptions.None, RegexTimeout);
            return clean.Length is >= 13 and <= 19 ? MaskCardNumber(clean) : match.Value;
        });

        return redacted;
    }
}
