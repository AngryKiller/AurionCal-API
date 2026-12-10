using AurionCal.Api.Schools;
using AurionCal.Api.Services;
using AurionCal.Api.Services.Interfaces;

namespace AurionCal.Tests;

public sealed class FakeMauriaClient : IMauriaClient
{
    public enum Answer { Ok, WrongCredentials, Throw, NullResponse, MissingData }

    public Answer Next { get; set; } = Answer.Ok;
    public List<PlanningEvent> Events { get; set; } = [];
    public int PlanningCalls { get; private set; }

    public Task<CheckLoginInfoResponse> CheckLoginAsync(School school, string email, string password, CancellationToken c = default)
        => throw new NotImplementedException();

    public Task<GetPlanningResponse> GetPlanningAsync(School school, string email, string password, CancellationToken c = default)
    {
        PlanningCalls++;
        return Next switch
        {
            Answer.Throw => throw new HttpRequestException("Mauria is down"),
            Answer.WrongCredentials => Task.FromResult(new GetPlanningResponse { Success = false }),
            Answer.NullResponse => Task.FromResult<GetPlanningResponse>(null!),
            Answer.MissingData => Task.FromResult(new GetPlanningResponse { Success = true, Data = null }),
            _ => Task.FromResult(new GetPlanningResponse { Success = true, Data = Events })
        };
    }
}

internal sealed class FakeEncryptionService : IEncryptionService
{
    public bool ThrowOnDecrypt { get; set; }

    public Task<string> EncryptAsync(string plainText, CancellationToken c = default) => Task.FromResult(plainText);

    public Task<string> DecryptAsync(string cipherText, CancellationToken c = default)
        => ThrowOnDecrypt ? throw new InvalidOperationException("wrong key") : Task.FromResult(cipherText);
}

internal sealed record SentMail(string To, string Subject, string Html, string? Text);

internal sealed class FakeEmailSender : IEmailSenderService
{
    public List<SentMail> Sent { get; } = [];
    public bool Throw { get; set; }

    public Task SendEmailAsync(string to, string subject, string htmlBody, string? textBody = null)
    {
        if (Throw) throw new InvalidOperationException("SMTP server unreachable");
        Sent.Add(new SentMail(to, subject, htmlBody, textBody));
        return Task.CompletedTask;
    }
}

internal sealed class FakeTemplateService : IMailTemplateService
{
    public Task<string> RenderAsync<T>(string templateKey, T model) => Task.FromResult("<html>fake</html>");
}
