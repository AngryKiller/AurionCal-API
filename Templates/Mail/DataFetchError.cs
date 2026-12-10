using System.Globalization;
using System.Text;

namespace AurionCal.Api.Templates.Mail;

public record DataFetchError
{
    private const string ParisTimeZoneId = "Europe/Paris";

    public string AppUrl { get; init; } = string.Empty;

    /// <summary>Last successful update in Paris time, formatted for the French part of the mail.</summary>
    public string LastUpdatedFr { get; init; } = string.Empty;

    /// <summary>Same date, formatted for the English part of the mail.</summary>
    public string LastUpdatedEn { get; init; } = string.Empty;

    public int FailedAttempts { get; init; }

    /// <summary>
    /// Builds the model from a UTC date. Dates are shown in Paris time with fixed formats, so that the result
    /// does not depend on the culture of the server.
    /// </summary>
    public static DataFetchError Create(string appUrl, DateTime? lastUpdatedUtc, int failedAttempts)
    {
        if (lastUpdatedUtc is null)
            return new DataFetchError { AppUrl = appUrl, LastUpdatedFr = "jamais", LastUpdatedEn = "never", FailedAttempts = failedAttempts };

        var utc = DateTime.SpecifyKind(lastUpdatedUtc.Value, DateTimeKind.Utc);
        var paris = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById(ParisTimeZoneId));

        return new DataFetchError
        {
            AppUrl = appUrl,
            LastUpdatedFr = paris.ToString("dd/MM/yyyy 'à' HH:mm", CultureInfo.InvariantCulture),
            LastUpdatedEn = paris.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " (Paris time)",
            FailedAttempts = failedAttempts
        };
    }

    /// <summary>Plain text version of the mail (French then English), sent next to the HTML one.</summary>
    public string ToPlainText()
    {
        var text = new StringBuilder();
        text.AppendLine("Mise à jour de votre emploi du temps impossible");
        text.AppendLine();
        text.AppendLine($"Bonjour, les {FailedAttempts} dernières tentatives de mise à jour de votre emploi du temps AurionCal ont échoué.");
        text.AppendLine($"Dernière mise à jour réussie : {LastUpdatedFr}");
        text.AppendLine();
        text.AppendLine("Si vous avez changé votre mot de passe Aurion, connectez-vous à AurionCal avec votre nouveau mot de passe : il sera mis à jour automatiquement.");
        text.AppendLine("Si vous n'utilisez plus le service, vous pouvez aussi supprimer votre compte une fois connecté.");
        text.AppendLine();
        text.AppendLine("--");
        text.AppendLine();
        text.AppendLine("Your schedule could not be updated");
        text.AppendLine();
        text.AppendLine($"Hello, the last {FailedAttempts} attempts to update your AurionCal schedule failed.");
        text.AppendLine($"Last successful update: {LastUpdatedEn}");
        text.AppendLine();
        text.AppendLine("If you changed your Aurion password, log in to AurionCal with your new password: it will be updated automatically.");
        text.AppendLine("If you no longer use the service, you can also delete your account once logged in.");
        text.AppendLine();
        text.AppendLine($"AurionCal : {AppUrl}");
        text.AppendLine("Ce message est envoyé automatiquement. / This message was sent automatically.");
        return text.ToString();
    }
}
