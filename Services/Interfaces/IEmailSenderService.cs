namespace AurionCal.Api.Services.Interfaces;

public interface IEmailSenderService
{
    /// <param name="textBody">Plain text alternative; mail filters score HTML-only messages lower.</param>
    Task SendEmailAsync(string to, string subject, string htmlBody, string? textBody = null);
}
