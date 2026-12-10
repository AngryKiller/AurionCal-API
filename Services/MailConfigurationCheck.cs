namespace AurionCal.Api.Services;

/// <summary>
/// Looks for mail settings that would silently break the failure emails. Run at startup and only logged: a
/// mail problem must not stop the API, but it should not stay invisible until a user is supposed to be warned.
/// </summary>
public static class MailConfigurationCheck
{
    public static IReadOnlyList<string> Validate(IConfiguration configuration)
    {
        var problems = new List<string>();
        var smtp = configuration.GetSection("EmailSender");

        var host = smtp["SmtpHost"];
        if (string.IsNullOrWhiteSpace(host) || host.Equals("default", StringComparison.OrdinalIgnoreCase))
            problems.Add("EmailSender:SmtpHost is not set: failure emails cannot be sent.");

        var port = smtp["SmtpPort"];
        if (!string.IsNullOrWhiteSpace(port) && !ushort.TryParse(port, out _))
            problems.Add($"EmailSender:SmtpPort '{port}' is not a valid port.");

        var sender = smtp["Sender:Email"];
        if (string.IsNullOrWhiteSpace(sender) || !sender.Contains('@'))
            problems.Add("EmailSender:Sender:Email is not set or is not an email address.");

        if (string.IsNullOrWhiteSpace(smtp["SmtpCredential:UserName"]) || string.IsNullOrWhiteSpace(smtp["SmtpCredential:Password"]))
            problems.Add("EmailSender:SmtpCredential is incomplete: the SMTP server will probably refuse the messages.");

        // MailKitSimplified calls this option SocketOptions: the old name is silently ignored.
        if (!string.IsNullOrWhiteSpace(smtp["SecureSocketOptions"]))
            problems.Add("EmailSender:SecureSocketOptions is ignored, the option is called EmailSender:SocketOptions.");

        if (string.IsNullOrWhiteSpace(RefreshFailureNotifier.ResolveAppUrl(configuration)))
            problems.Add("Neither ApiSettings:AppUrl nor ApiSettings:Cors is set: the link in failure emails will be empty.");

        return problems;
    }
}
