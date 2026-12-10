using AurionCal.Api.Entities;
using AurionCal.Api.Schools;
using AurionCal.Api.Services;
using AurionCal.Api.Services.Formatting;
using Ical.Net;
using Ical.Net.Serialization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AurionCal.Tests.Refresh;

public class FeedAlertTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid UserId = Guid.Parse("bb9b7fcc-e669-4b27-9674-3f925952c441");
    private static readonly FeedAlert Alert = new(UserId, new DateTime(2026, 10, 29, 7, 0, 0, DateTimeKind.Utc), "https://aurioncal.slabus.me");

    private static string Ics(DateTime now)
    {
        var calendar = new Calendar();
        calendar.Events.Add(FeedAlertEvent.Create(Alert, now));
        return new CalendarSerializer().SerializeToString(calendar);
    }

    // ---- when to show it -----------------------------------------------------------------------

    [Fact]
    public void NoStatus_NoAlert()
        => Assert.False(RefreshPolicy.ShouldWarnInFeed(null, Now));

    [Fact]
    public void TooFewCredentialFailures_NoAlert()
        => Assert.False(RefreshPolicy.ShouldWarnInFeed(
            new UserRefreshStatus { ConsecutiveCredentialFailureCount = 2 }, Now));

    [Fact]
    public void TechnicalFailures_NeverShowTheAlert()
        => Assert.False(RefreshPolicy.ShouldWarnInFeed(
            new UserRefreshStatus { ConsecutiveFailureCount = 40, ConsecutiveCredentialFailureCount = 0 }, Now));

    [Fact]
    public void ARecentSuccess_NoAlert()
        => Assert.False(RefreshPolicy.ShouldWarnInFeed(
            new UserRefreshStatus { ConsecutiveCredentialFailureCount = 5, LastSuccessUtc = Now.AddHours(-2) }, Now));

    [Fact]
    public void CredentialsInvalidForAWhile_ShowTheAlert()
        => Assert.True(RefreshPolicy.ShouldWarnInFeed(
            new UserRefreshStatus { ConsecutiveCredentialFailureCount = 5, LastSuccessUtc = Now.AddDays(-3) }, Now));

    [Fact]
    public void TheAlertDoesNotDependOnTheEmail_AndStaysWhenSuspended()
        => Assert.True(RefreshPolicy.ShouldWarnInFeed(new UserRefreshStatus
        {
            ConsecutiveCredentialFailureCount = 40,
            LastSuccessUtc = Now.AddDays(-40),
            FailureEmailSentUtc = Now.AddDays(-30),
            SuspendedUtc = Now.AddDays(-20)
        }, Now));

    [Fact]
    public void AfterASuccess_TheAlertGoesAway()
    {
        var status = new UserRefreshStatus { ConsecutiveCredentialFailureCount = 5, LastSuccessUtc = Now.AddDays(-3) };

        RefreshPolicy.RecordSuccess(status, Now);

        Assert.False(RefreshPolicy.ShouldWarnInFeed(status, Now.AddDays(5)));
    }

    // ---- the event ---------------------------------------------------------------------------------

    [Fact]
    public void TheEventIsAnAllDayEventOnTodayInParis()
    {
        var ics = Ics(Now);

        Assert.Contains("DTSTART;VALUE=DATE:20261210", ics);
        Assert.Contains("DTEND;VALUE=DATE:20261211", ics);
    }

    [Fact]
    public void JustAfterMidnightInParis_ItIsAlreadyTheNextDay()
        // 23:30 UTC on the 10th is 00:30 on the 11th in Paris
        => Assert.Contains("DTSTART;VALUE=DATE:20261211", Ics(new DateTime(2026, 12, 10, 23, 30, 0, DateTimeKind.Utc)));

    [Fact]
    public void TheEventHasAStableUid_SoItMovesInsteadOfPilingUp()
        => Assert.Equal(
            Ics(Now).Split('\n').Single(l => l.StartsWith("UID:")),
            Ics(Now.AddDays(3)).Split('\n').Single(l => l.StartsWith("UID:")));

    [Fact]
    public void TheEventTellsTheUserWhatToDo_InBothLanguages()
    {
        var ics = Ics(Now).Replace("\r\n ", "").Replace("\\n", "\n").Replace("\\,", ",");

        Assert.Contains("SUMMARY:⚠ AurionCal : mise à jour impossible / update failed", ics);
        Assert.Contains("connectez-vous à AurionCal avec votre nouveau mot de passe", ics);
        Assert.Contains("log in to AurionCal with your new password", ics);
        Assert.Contains("dernière mise à jour réussie : 29/10/2026 à 08:00", ics);
        Assert.Contains("URL:https://aurioncal.slabus.me", ics);
    }

    [Fact]
    public void TheEventDoesNotMakeTheUserLookBusy()
        => Assert.Contains("TRANSP:TRANSPARENT", Ics(Now));

    // ---- in the feed ---------------------------------------------------------------------------------

    private static CalendarService Service() => new(
        keyVaultService: null!, scopeFactory: null!, NullLogger<CalendarService>.Instance,
        new ConfigSchoolCatalog(Options.Create(new SchoolsOptions { DefaultSchoolId = "junia", Items = [TestData.School()] })),
        new EventFormatterFactory(NullLogger<EventFormatterFactory>.Instance));

    [Fact]
    public void TheFeedContainsTheAlertNextToTheCourses()
    {
        var feed = Service().GenerateCalendarFeed([TestData.Event("Salle A1\nAlgo\nTD", "TD", id: "course")], TestData.School(),
            alert: new FeedAlert(UserId, null, "https://aurioncal.slabus.me"));

        Assert.Contains("UID:course", feed);
        Assert.Contains($"UID:aurioncal-refresh-alert-{UserId}", feed);
    }

    [Fact]
    public void WithoutAnAlert_TheFeedIsUnchanged()
    {
        var feed = Service().GenerateCalendarFeed([TestData.Event("Salle A1\nAlgo\nTD", "TD", id: "course")], TestData.School());

        Assert.DoesNotContain("aurioncal-refresh-alert", feed);
    }
}
