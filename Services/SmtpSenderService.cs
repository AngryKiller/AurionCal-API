using AurionCal.Api.Services.Interfaces;
using MailKitSimplified.Sender.Abstractions;
using MimeKit;
using MimeKit.Utils;

namespace AurionCal.Api.Services;

public class SmtpSenderService(ISmtpSender smtpSender, IConfiguration configuration) : IEmailSenderService
{
    public async Task SendEmailAsync(string to, string subject, string htmlBody, string? textBody = null)
    {
        var message = BuildMessage(
            configuration["EmailSender:Sender:Name"], configuration["EmailSender:Sender:Email"],
            to, subject, htmlBody, textBody);

        smtpSender.SmtpClient.CheckCertificateRevocation = false;
        await smtpSender.SendAsync(message);
    }

    /// <summary>
    /// Builds the message. The Message-Id uses the domain of the sender: by default it would use the name of the
    /// machine, which is the identifier of the container and not a domain, something mail filters penalize.
    /// </summary>
    public static MimeMessage BuildMessage(string? fromName, string? fromEmail, string to, string subject,
        string htmlBody, string? textBody)
    {
        var from = new MailboxAddress(fromName ?? string.Empty, fromEmail);

        var message = new MimeMessage();
        message.From.Add(from);
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.MessageId = MimeUtils.GenerateMessageId(from.Domain);
        message.Headers.Add("Auto-Submitted", "auto-generated");
        message.Body = new BodyBuilder { HtmlBody = htmlBody, TextBody = textBody }.ToMessageBody();

        return message;
    }
}
