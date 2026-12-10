using AurionCal.Api.Templates.Mail;
using Ical.Net;
using Ical.Net.DataTypes;
using IcalEvent = Ical.Net.CalendarComponents.CalendarEvent;

namespace AurionCal.Api.Services;

/// <summary>What the feed needs to show the "refresh failing" alert.</summary>
public sealed record FeedAlert(Guid UserId, DateTime? LastUpdatedUtc, string AppUrl);

/// <summary>
/// An all-day event shown in the user's calendar while their planning cannot be refreshed. The calendar is the
/// one place where the user is sure to look: when the password changed they cannot even open the application
/// until they log in with the new one, and an email may end up in the junk folder.
/// </summary>
public static class FeedAlertEvent
{
    private const string ParisTimeZoneId = "Europe/Paris";

    public static IcalEvent Create(FeedAlert alert, DateTime nowUtc)
    {
        var dates = DataFetchError.Create(alert.AppUrl, alert.LastUpdatedUtc, RefreshPolicy.NotifyAfterCredentialFailures);
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc),
            TimeZoneInfo.FindSystemTimeZoneById(ParisTimeZoneId)).Date;

        var description =
            $"Votre emploi du temps n'est plus mis à jour (dernière mise à jour réussie : {dates.LastUpdatedFr}).\n" +
            "Si vous avez changé votre mot de passe Aurion, connectez-vous à AurionCal avec votre nouveau mot de passe : " +
            "il sera mis à jour automatiquement.\n\n" +
            $"Your schedule is no longer updated (last successful update: {dates.LastUpdatedEn}).\n" +
            "If you changed your Aurion password, log in to AurionCal with your new password: it will be updated automatically.";

        if (alert.AppUrl.Length > 0)
            description += $"\n\n{alert.AppUrl}";

        var result = new IcalEvent
        {
            Summary = "⚠ AurionCal : mise à jour impossible / update failed",
            Description = description,
            Start = new CalDateTime(today.Year, today.Month, today.Day),
            End = new CalDateTime(today.AddDays(1).Year, today.AddDays(1).Month, today.AddDays(1).Day),
            // Stable, so that calendar apps move the same event from one day to the next instead of piling them up
            Uid = $"aurioncal-refresh-alert-{alert.UserId}"
        };

        // Does not make the user look busy
        result.Properties.Add(new CalendarProperty("TRANSP", "TRANSPARENT"));

        if (Uri.TryCreate(alert.AppUrl, UriKind.Absolute, out var url))
            result.Url = url;

        return result;
    }
}
