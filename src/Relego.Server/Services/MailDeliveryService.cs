using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Relego.Server.Infrastructure.Smtp;

namespace Relego.Server.Services;

/// <summary>
/// Sends mail through the effective SMTP configuration.
/// </summary>
/// <remarks>
/// There is deliberately one implementation for every environment. A separate development
/// service used to exist, reading <c>IOptions&lt;SmtpSettings&gt;</c> — the environment
/// variables — directly. That silently ignored anything saved from a client, so mail server
/// settings entered in the UI appeared to save and then had no effect on delivery.
/// </remarks>
public sealed class MailDeliveryService(
    SmtpConfigurationService configuration,
    ILogger<MailDeliveryService> logger) : IMailDeliveryService
{
    public async Task SendRecapAsync(string toAddress, byte[] epubContent, string fileName, CancellationToken cancellationToken = default)
    {
        using var message = new MimeMessage();
        message.To.Add(MailboxAddress.Parse(toAddress));
        message.Subject = "Your Relego Recap";

        var body = new TextPart("plain")
        {
            Text = "Your Kindle highlight recap is attached."
        };

        var attachment = new MimePart("application", "epub+zip")
        {
            Content = new MimeContent(new MemoryStream(epubContent)),
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            ContentTransferEncoding = ContentEncoding.Base64,
            FileName = fileName
        };

        message.Body = new Multipart("mixed") { body, attachment };

        await SendEmailAsync(message, cancellationToken);
    }

    public async Task SendTestEmailAsync(string toAddress, CancellationToken cancellationToken = default, SmtpSettings? smtpSettings = null)
    {
        var (htmlBody, plainTextBody) = HtmlEmailComposer.ComposeTest(DateTimeOffset.Now);
        await SendHtmlEmailAsync(toAddress, htmlBody, plainTextBody, "Relego - Test Email", cancellationToken, smtpSettings);
    }

    public Task SendHtmlRecapAsync(
        string toAddress,
        string htmlBody,
        string plainTextBody,
        string subject = "Your Relego Recap",
        CancellationToken cancellationToken = default)
    {
        return SendHtmlEmailAsync(toAddress, htmlBody, plainTextBody, subject, cancellationToken, null);
    }

    private async Task SendHtmlEmailAsync(
        string toAddress,
        string htmlBody,
        string plainTextBody,
        string subject,
        CancellationToken cancellationToken,
        SmtpSettings? smtpSettings)
    {
        var bodyBuilder = new BodyBuilder
        {
            HtmlBody = htmlBody,
            TextBody = plainTextBody
        };

        using var message = new MimeMessage();
        message.To.Add(MailboxAddress.Parse(toAddress));
        message.Subject = subject;
        message.Body = bodyBuilder.ToMessageBody();

        await SendEmailAsync(message, cancellationToken, smtpSettings);

        logger.LogInformation("HTML recap sent to {ToAddress}", toAddress);
    }

    public async Task SendNotificationAsync(
        string toAddress,
        string subject,
        string htmlBody,
        string plainTextBody,
        CancellationToken cancellationToken = default)
    {
        using var message = new MimeMessage();
        message.To.Add(MailboxAddress.Parse(toAddress));
        message.Subject = subject;
        message.Body = new BodyBuilder
        {
            HtmlBody = htmlBody,
            TextBody = plainTextBody
        }.ToMessageBody();

        await SendEmailAsync(message, cancellationToken);

        logger.LogInformation("Notification sent to {ToAddress}", toAddress);
    }

    // The sender address and credentials are resolved per send so a change saved from a
    // client takes effect immediately, without restarting the server.
    private async Task SendEmailAsync(MimeMessage message, CancellationToken cancellationToken, SmtpSettings? smtpSettings = null)
    {
        var settings = smtpSettings ?? (await configuration.GetEffectiveAsync().ConfigureAwait(false)).Settings;
        message.From.Add(new MailboxAddress("Relego", settings.FromAddress));

        using var client = new SmtpClient();

        try
        {
            // Auto is the only option that covers every port a self-hoster will point us at:
            // implicit TLS on 465, STARTTLS on 587 when the server advertises it, and plain
            // on 25 / 2525 for a local relay such as smtp4dev. Forcing SSL-on-connect here
            // fails against 587, which is the most common submission port there is.
            await client.ConnectAsync(settings.Host, settings.Port, SecureSocketOptions.Auto, cancellationToken)
                .ConfigureAwait(false);

            if (!string.IsNullOrEmpty(settings.Username))
            {
                await client.AuthenticateAsync(settings.Username, settings.Password, cancellationToken)
                    .ConfigureAwait(false);
            }

            await client.SendAsync(new SmtpSendRequest(message), cancellationToken).ConfigureAwait(false);

            logger.LogInformation(
                "Mail sent via {Host}:{Port} (secure: {Secure}).",
                settings.Host,
                settings.Port,
                client.IsSecure);
        }
        finally
        {
            if (client.IsConnected)
            {
                await client.DisconnectAsync(quit: true, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
