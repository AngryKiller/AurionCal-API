using AurionCal.Api.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AurionCal.Tests.Mail;

public class RefreshFailureNotifierTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => v.Value))
            .Build();

    [Fact]
    public void ResolveAppUrl_PrefersAppUrl()
        => Assert.Equal("https://app.test",
            RefreshFailureNotifier.ResolveAppUrl(Config(("ApiSettings:AppUrl", "https://app.test"), ("ApiSettings:Cors", "https://cors.test"))));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveAppUrl_AnEmptyAppUrlFallsBackOnCors(string? appUrl)
        // Docker Compose passes an empty string for a variable that is not set
        => Assert.Equal("https://cors.test",
            RefreshFailureNotifier.ResolveAppUrl(Config(("ApiSettings:AppUrl", appUrl), ("ApiSettings:Cors", "https://cors.test"))));

    [Fact]
    public void ResolveAppUrl_NothingConfigured_IsEmpty()
        => Assert.Equal(string.Empty, RefreshFailureNotifier.ResolveAppUrl(Config()));

    [Fact]
    public async Task Send_GivesTheMailBothAHtmlAndATextBody()
    {
        var sender = new FakeEmailSender();
        var notifier = new RefreshFailureNotifier(new FakeTemplateService(), sender,
            Config(("ApiSettings:AppUrl", "https://app.test")), NullLogger<RefreshFailureNotifier>.Instance);

        await notifier.SendDataFetchErrorAsync("student@junia.com", new DateTime(2026, 12, 10, 8, 30, 0, DateTimeKind.Utc), CancellationToken.None);

        var mail = Assert.Single(sender.Sent);
        Assert.Equal("student@junia.com", mail.To);
        Assert.Equal(RefreshFailureNotifier.Subject, mail.Subject);
        Assert.Contains("fake", mail.Html);
        Assert.Contains("https://app.test", mail.Text);
        Assert.Contains("les 3 dernières tentatives", mail.Text);
    }

    [Fact]
    public async Task Send_WithoutAnyUrl_StillSends()
    {
        var sender = new FakeEmailSender();
        var notifier = new RefreshFailureNotifier(new FakeTemplateService(), sender, Config(), NullLogger<RefreshFailureNotifier>.Instance);

        await notifier.SendDataFetchErrorAsync("student@junia.com", null, CancellationToken.None);

        Assert.Single(sender.Sent);
    }
}
