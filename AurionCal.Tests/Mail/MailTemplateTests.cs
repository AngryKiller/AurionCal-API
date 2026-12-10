using System.Net;
using AurionCal.Api.Services;
using AurionCal.Api.Templates.Mail;
using Mjml.Net;

namespace AurionCal.Tests.Mail;

/// <summary>Renders the real Razor + MJML template, to catch template errors before a user is supposed to get the mail.</summary>
public class MailTemplateTests
{
    // Razor HTML-encodes accented characters of the model ("à" becomes "&#xE0;"): decode to read the text as a mail client does
    private static async Task<string> Render(DataFetchError model)
        => WebUtility.HtmlDecode(await new RazorMjmlTemplateService(new MjmlRenderer()).RenderAsync("DataFetchError.cshtml", model));

    private static DataFetchError Model() => DataFetchError.Create(
        "https://aurioncal.slabus.me", new DateTime(2026, 12, 10, 8, 30, 0, DateTimeKind.Utc), 3);

    [Fact]
    public async Task Renders_BothLanguagesWithTheLinkAndTheDates()
    {
        var html = await Render(Model());

        Assert.Contains("Mise à jour de votre emploi du temps impossible", html);
        Assert.Contains("Your schedule could not be updated", html);
        Assert.Contains("10/12/2026 à 09:30", html);
        Assert.Contains("2026-12-10 09:30 (Paris time)", html);
        Assert.Contains("les 3 dernières tentatives", html);
        Assert.Contains("href=\"https://aurioncal.slabus.me\"", html);
    }

    [Fact]
    public async Task Renders_WithoutLeftoversOfTheTemplateEngines()
    {
        var html = await Render(Model());

        Assert.DoesNotContain("@Model", html);
        Assert.DoesNotContain("<mj-", html);
    }

    [Fact]
    public async Task Renders_ADeclaredLanguageAndNoInlineSvg()
    {
        var html = await Render(Model());

        Assert.Contains("<html lang=\"fr\"", html);
        Assert.DoesNotContain("<svg", html);
    }

    [Fact]
    public async Task Renders_ForAnAccountThatNeverUpdated()
    {
        var html = await Render(DataFetchError.Create("https://aurioncal.slabus.me", null, 3));

        Assert.Contains("jamais", html);
        Assert.Contains("never", html);
    }
}
