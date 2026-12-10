using System.Globalization;
using AurionCal.Api.Templates.Mail;

namespace AurionCal.Tests.Mail;

public class DataFetchErrorTests
{
    [Fact]
    public void Create_ShowsTheDateInParisTime_WinterAndSummer()
    {
        var winter = DataFetchError.Create("https://app.test", new DateTime(2026, 12, 10, 8, 30, 0, DateTimeKind.Utc), 3);
        var summer = DataFetchError.Create("https://app.test", new DateTime(2026, 7, 10, 8, 30, 0, DateTimeKind.Utc), 3);

        Assert.Equal("10/12/2026 à 09:30", winter.LastUpdatedFr);
        Assert.Equal("2026-12-10 09:30 (Paris time)", winter.LastUpdatedEn);
        Assert.Equal("10/07/2026 à 10:30", summer.LastUpdatedFr);
    }

    [Fact]
    public void Create_DoesNotDependOnTheCultureOfTheServer()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var invariant = DataFetchError.Create("u", new DateTime(2026, 12, 10, 8, 30, 0, DateTimeKind.Utc), 3);
            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            var american = DataFetchError.Create("u", new DateTime(2026, 12, 10, 8, 30, 0, DateTimeKind.Utc), 3);

            Assert.Equal(invariant.LastUpdatedFr, american.LastUpdatedFr);
            Assert.Equal(invariant.LastUpdatedEn, american.LastUpdatedEn);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Create_TreatsAnUnspecifiedKindAsUtc()
    {
        var model = DataFetchError.Create("u", new DateTime(2026, 12, 10, 8, 30, 0, DateTimeKind.Unspecified), 3);

        Assert.Equal("10/12/2026 à 09:30", model.LastUpdatedFr);
    }

    [Fact]
    public void Create_NeverUpdated_SaysSoInsteadOfShowingTheCurrentTime()
    {
        var model = DataFetchError.Create("u", null, 3);

        Assert.Equal("jamais", model.LastUpdatedFr);
        Assert.Equal("never", model.LastUpdatedEn);
    }

    [Fact]
    public void ToPlainText_ContainsBothLanguagesTheLinkAndTheDate()
    {
        var text = DataFetchError.Create("https://app.test", new DateTime(2026, 12, 10, 8, 30, 0, DateTimeKind.Utc), 3).ToPlainText();

        Assert.Contains("Mise à jour de votre emploi du temps impossible", text);
        Assert.Contains("Your schedule could not be updated", text);
        Assert.Contains("10/12/2026 à 09:30", text);
        Assert.Contains("2026-12-10 09:30 (Paris time)", text);
        Assert.Contains("https://app.test", text);
        Assert.Contains("les 3 dernières tentatives", text);
        Assert.Contains("the last 3 attempts", text);
        Assert.DoesNotContain("<", text);
    }
}
