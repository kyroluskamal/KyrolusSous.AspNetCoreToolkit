using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using KyrolusSous.Notifications.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KyrolusSous.Notifications.Smtp;

public sealed class KyrolusSmtpOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 587;
    public bool EnableSsl { get; set; } = true;
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string DefaultFrom { get; set; } = "noreply@kyrolus.local";
    public HashSet<string> AllowedFromAddresses { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class KyrolusSmtpEmailSender : IKyrolusEmailSender
{
    private readonly KyrolusSmtpOptions _options;
    private readonly ILogger<KyrolusSmtpEmailSender>? _logger;

    public KyrolusSmtpEmailSender(IOptions<KyrolusSmtpOptions> options, ILogger<KyrolusSmtpEmailSender>? logger = null)
    {
        _options = options?.Value ?? new KyrolusSmtpOptions();
        _logger = logger;
    }

    public async Task<KyrolusNotificationResult> SendEmailAsync(KyrolusEmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        try
        {
            var defaultFrom = ParseSingleAddress(_options.DefaultFrom, nameof(KyrolusSmtpOptions.DefaultFrom));
            var fromAddress = string.IsNullOrWhiteSpace(message.From)
                ? defaultFrom
                : ValidateFromAddress(message.From, defaultFrom);
            var toAddress = ParseSingleAddress(message.To, nameof(message.To));

            using var client = new SmtpClient(_options.Host, _options.Port)
            {
                EnableSsl = _options.EnableSsl
            };

            if (!string.IsNullOrEmpty(_options.UserName) && !string.IsNullOrEmpty(_options.Password))
            {
                client.Credentials = new NetworkCredential(_options.UserName, _options.Password);
            }

            using var mail = new MailMessage(fromAddress, toAddress)
            {
                Subject = StripControlCharacters(message.Subject),
                Body = message.BodyHtml ?? message.BodyText ?? string.Empty,
                IsBodyHtml = !string.IsNullOrEmpty(message.BodyHtml)
            };

            if (message.Cc != null)
            {
                foreach (var cc in message.Cc) mail.CC.Add(ParseSingleAddress(cc, nameof(message.Cc)));
            }

            if (message.Bcc != null)
            {
                foreach (var bcc in message.Bcc) mail.Bcc.Add(ParseSingleAddress(bcc, nameof(message.Bcc)));
            }

            if (message.Attachments != null)
            {
                foreach (var att in message.Attachments)
                {
                    var safeName = SanitizeAttachmentFileName(att.FileName);
                    var contentType = new ContentType(string.IsNullOrWhiteSpace(att.ContentType) ? MediaTypeNames.Application.Octet : att.ContentType);
                    mail.Attachments.Add(new Attachment(new MemoryStream(att.Content), safeName, contentType.MediaType));
                }
            }

            await client.SendMailAsync(mail, cancellationToken).ConfigureAwait(false);
            return KyrolusNotificationResult.Success(Guid.NewGuid().ToString("N"), "SMTP");
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to send email via SMTP.");
            return KyrolusNotificationResult.Failure("Failed to deliver email notification.", "SMTP");
        }
    }

    private MailAddress ValidateFromAddress(string requestedFrom, MailAddress defaultFrom)
    {
        var parsed = ParseSingleAddress(requestedFrom, nameof(KyrolusEmailMessage.From));
        if (string.Equals(parsed.Address, defaultFrom.Address, StringComparison.OrdinalIgnoreCase) ||
            _options.AllowedFromAddresses.Contains(parsed.Address))
        {
            return parsed;
        }

        throw new ArgumentException("The requested From address is not allowed by SMTP configuration.", nameof(requestedFrom));
    }

    private static MailAddress ParseSingleAddress(string address, string paramName)
    {
        if (string.IsNullOrWhiteSpace(address) ||
            address.Contains(',') ||
            address.Contains(';') ||
            address.Any(ch => ch < 0x20 || ch == 0x7F))
        {
            throw new ArgumentException("A single valid email address without separators or control characters is required.", paramName);
        }

        return new MailAddress(address.Trim());
    }

    private static string SanitizeAttachmentFileName(string? fileName)
    {
        var baseName = Path.GetFileName(fileName ?? "attachment");
        var cleaned = StripControlCharacters(baseName);
        return string.IsNullOrWhiteSpace(cleaned) ? "attachment" : cleaned;
    }

    private static string StripControlCharacters(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] < 0x20 || chars[i] == 0x7F)
            {
                chars[i] = ' ';
            }
        }

        return new string(chars);
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddKyrolusSmtp(this IServiceCollection services, Action<KyrolusSmtpOptions>? configure = null)
    {
        if (configure != null)
        {
            services.Configure(configure);
        }

        services.AddSingleton<IKyrolusEmailSender, KyrolusSmtpEmailSender>();
        return services;
    }
}
