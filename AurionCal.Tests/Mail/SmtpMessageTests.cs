using AurionCal.Api.Services;
using MimeKit;

namespace AurionCal.Tests.Mail;

public class SmtpMessageTests
{
    private static MimeMessage Build(string? text = "plain")
        => SmtpSenderService.BuildMessage("AurionCal", "noreply@aurioncal.slabus.me", "student@junia.com", "Subject", "<p>html</p>", text);

    [Fact]
    public void MessageId_UsesTheDomainOfTheSender()
        => Assert.EndsWith("@aurioncal.slabus.me", Build().MessageId);

    [Fact]
    public void MessageId_IsDifferentForEveryMessage()
        => Assert.NotEqual(Build().MessageId, Build().MessageId);

    [Fact]
    public void Message_HasBothATextAndAnHtmlAlternative()
    {
        var message = Build();

        Assert.Equal("plain", message.TextBody);
        Assert.Equal("<p>html</p>", message.HtmlBody);
        Assert.IsType<MultipartAlternative>(message.Body);
    }

    [Fact]
    public void Message_WithoutTextBody_IsHtmlOnly()
    {
        var message = Build(text: null);

        Assert.Equal("<p>html</p>", message.HtmlBody);
        Assert.Null(message.TextBody);
    }

    [Fact]
    public void Message_HasTheExpectedEnvelopeAndIsMarkedAutomatic()
    {
        var message = Build();

        Assert.Equal("AurionCal", ((MailboxAddress)message.From.Single()).Name);
        Assert.Equal("noreply@aurioncal.slabus.me", ((MailboxAddress)message.From.Single()).Address);
        Assert.Equal("student@junia.com", ((MailboxAddress)message.To.Single()).Address);
        Assert.Equal("Subject", message.Subject);
        Assert.Equal("auto-generated", message.Headers["Auto-Submitted"]);
    }
}
