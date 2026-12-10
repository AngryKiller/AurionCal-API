using AurionCal.Api.Services;
using Microsoft.Extensions.Configuration;

namespace AurionCal.Tests.Mail;

public class MailConfigurationCheckTests
{
    private static Dictionary<string, string?> Valid() => new()
    {
        ["EmailSender:SmtpHost"] = "mail.example.com",
        ["EmailSender:SmtpPort"] = "587",
        ["EmailSender:SmtpCredential:UserName"] = "noreply",
        ["EmailSender:SmtpCredential:Password"] = "secret",
        ["EmailSender:Sender:Email"] = "noreply@example.com",
        ["ApiSettings:AppUrl"] = "https://app.example.com",
    };

    private static IReadOnlyList<string> Check(Action<Dictionary<string, string?>>? change = null)
    {
        var values = Valid();
        change?.Invoke(values);
        return MailConfigurationCheck.Validate(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    [Fact]
    public void ACompleteConfiguration_HasNoProblem()
        => Assert.Empty(Check());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("default")]   // the placeholder of the committed appsettings
    public void AMissingHost_IsReported(string? host)
        => Assert.Contains(Check(v => v["EmailSender:SmtpHost"] = host), p => p.Contains("SmtpHost"));

    [Fact]
    public void AnInvalidPort_IsReported()
        => Assert.Contains(Check(v => v["EmailSender:SmtpPort"] = "abc"), p => p.Contains("SmtpPort"));

    [Fact]
    public void AnEmptyPort_IsAccepted()
        // Docker Compose passes an empty string for a variable that is not set; the library then picks a default
        => Assert.DoesNotContain(Check(v => v["EmailSender:SmtpPort"] = ""), p => p.Contains("SmtpPort"));

    [Fact]
    public void AMissingSenderAddress_IsReported()
        => Assert.Contains(Check(v => v["EmailSender:Sender:Email"] = "not-an-address"), p => p.Contains("Sender:Email"));

    [Fact]
    public void IncompleteCredentials_AreReported()
        => Assert.Contains(Check(v => v["EmailSender:SmtpCredential:Password"] = ""), p => p.Contains("SmtpCredential"));

    [Fact]
    public void TheIgnoredOptionName_IsReported()
        => Assert.Contains(Check(v => v["EmailSender:SecureSocketOptions"] = "1"), p => p.Contains("SocketOptions"));

    [Fact]
    public void TheCorrectOptionName_IsFine()
        => Assert.Empty(Check(v => v["EmailSender:SocketOptions"] = "1"));

    [Fact]
    public void ANoUrlAtAll_IsReported()
        => Assert.Contains(Check(v => v["ApiSettings:AppUrl"] = ""), p => p.Contains("AppUrl"));

    [Fact]
    public void TheCorsOriginIsAGoodEnoughUrl()
        => Assert.Empty(Check(v => { v["ApiSettings:AppUrl"] = ""; v["ApiSettings:Cors"] = "https://cors.example.com"; }));
}
