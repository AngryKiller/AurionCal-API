using AurionCal.Api.Services.Interfaces;
using AurionCal.Api.Templates.Mail;

namespace AurionCal.Api.Services;

/// <summary>
/// Sends the mail that warns a user that their planning cannot be refreshed anymore.
/// </summary>
public class RefreshFailureNotifier(
    IMailTemplateService templateService,
    IEmailSenderService emailSender,
    IConfiguration configuration,
    ILogger<RefreshFailureNotifier> logger)
{
    public const string Subject = "AurionCal - Mise à jour de votre emploi du temps impossible";

    public async Task SendDataFetchErrorAsync(string toEmail, DateTime? lastUpdatedUtc, CancellationToken c)
    {
        var appUrl = ResolveAppUrl(configuration);

        if (appUrl.Length == 0)
        {
            // On préfère quand même envoyer le mail plutôt que de bloquer la notif.
            logger.LogWarning("Neither ApiSettings:AppUrl nor ApiSettings:Cors is set: the failure email will have an empty link.");
        }

        var model = DataFetchError.Create(appUrl, lastUpdatedUtc, RefreshPolicy.NotifyAfterCredentialFailures);

        var html = await templateService.RenderAsync("DataFetchError.cshtml", model);
        await emailSender.SendEmailAsync(toEmail, Subject, html, model.ToPlainText());
    }

    /// <summary>
    /// The application URL, falling back on the CORS origin. An empty value counts as missing: Docker Compose
    /// passes an empty string for a variable that is not set, which would otherwise hide the fallback.
    /// </summary>
    public static string ResolveAppUrl(IConfiguration configuration)
    {
        var appUrl = configuration["ApiSettings:AppUrl"];
        if (!string.IsNullOrWhiteSpace(appUrl)) return appUrl.Trim();

        var cors = configuration["ApiSettings:Cors"];
        return string.IsNullOrWhiteSpace(cors) ? string.Empty : cors.Trim();
    }
}
