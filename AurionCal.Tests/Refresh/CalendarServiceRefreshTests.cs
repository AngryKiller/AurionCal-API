using AurionCal.Api.Contexts;
using AurionCal.Api.Entities;
using AurionCal.Api.Schools;
using AurionCal.Api.Services;
using AurionCal.Api.Services.Formatting;
using AurionCal.Api.Services.Interfaces;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AurionCal.Tests.Refresh;

/// <summary>
/// The refresh and failure notification, end to end except for Mauria and SMTP (faked), on a real SQLite database
/// (it supports the transactions and bulk deletes the service uses).
/// </summary>
public sealed class CalendarServiceRefreshTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _provider;
    private readonly FakeMauriaClient _mauria = new();
    private readonly FakeEncryptionService _encryption = new();
    private readonly FakeEmailSender _sender = new();
    private readonly CalendarService _service;
    private readonly Guid _userId = Guid.NewGuid();

    public CalendarServiceRefreshTests()
    {
        _connection.Open();

        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(o => o.UseSqlite(_connection));
        services.AddSingleton<IMauriaClient>(_mauria);
        services.AddSingleton<IEmailSenderService>(_sender);
        services.AddSingleton<IMailTemplateService, FakeTemplateService>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ApiSettings:AppUrl"] = "https://app.test" }).Build());
        services.AddLogging();
        services.AddScoped<RefreshFailureNotifier>();
        _provider = services.BuildServiceProvider();

        var catalog = new ConfigSchoolCatalog(Options.Create(new SchoolsOptions
        {
            DefaultSchoolId = "junia",
            Items = [TestData.School()]
        }));
        _service = new CalendarService(_encryption, _provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CalendarService>.Instance, catalog, new EventFormatterFactory(NullLogger<EventFormatterFactory>.Instance));

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Database.EnsureCreated();
        db.Users.Add(new User { Id = _userId, SchoolId = "junia", Email = "student@junia.com", Password = "secret", CalendarToken = Guid.NewGuid() });
        db.SaveChanges();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private Task Refresh() => _service.RefreshCalendarEventsAsync(_userId, CancellationToken.None);

    private async Task<UserRefreshStatus> Status()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.UserRefreshStatuses.AsNoTracking().SingleAsync(s => s.UserId == _userId);
    }

    private async Task Edit(Action<UserRefreshStatus> change)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var status = await db.UserRefreshStatuses.SingleAsync(s => s.UserId == _userId);
        change(status);
        await db.SaveChangesAsync();
    }

    /// <summary>Pretends the waiting time between two attempts has passed.</summary>
    private Task SkipBackoff() => Edit(s => s.NextAttemptUtc = DateTime.UtcNow.AddMinutes(-1));

    private async Task RefreshAfterBackoff()
    {
        await SkipBackoff();
        await Refresh();
    }

    private async Task Fail(int times)
    {
        for (var i = 0; i < times; i++)
            await (i == 0 ? Refresh() : RefreshAfterBackoff());
    }

    // ---- credential failures ----------------------------------------------------------

    [Fact]
    public async Task CredentialFailures_AlertTheUserOnTheThirdOne()
    {
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;

        await Fail(2);
        Assert.Empty(_sender.Sent);

        await RefreshAfterBackoff();

        var mail = Assert.Single(_sender.Sent);
        Assert.Equal("student@junia.com", mail.To);
        Assert.Equal(RefreshFailureNotifier.Subject, mail.Subject);
        Assert.NotNull(mail.Text);
        var status = await Status();
        Assert.Equal(3, status.ConsecutiveCredentialFailureCount);
        Assert.NotNull(status.FailureEmailSentUtc);
    }

    [Fact]
    public async Task CredentialFailures_BackOffAndAreNotRetriedTooSoon()
    {
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;

        await Refresh();
        await Refresh(); // still inside the backoff window

        Assert.Equal(1, _mauria.PlanningCalls);
        var status = await Status();
        Assert.Equal(1, status.ConsecutiveFailureCount);
        Assert.Equal(TimeSpan.FromHours(1), (status.NextAttemptUtc!.Value - status.LastFailureUtc!.Value).RoundToMinutes());
    }

    [Fact]
    public async Task TheAlertIsSentOnlyOncePerOutage()
    {
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;

        await Fail(6);

        Assert.Single(_sender.Sent);
    }

    [Fact]
    public async Task NoAlertWhileTheLastSuccessIsRecent()
    {
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;
        await Refresh();
        await Edit(s => s.LastSuccessUtc = DateTime.UtcNow.AddHours(-3));

        await Fail(5);

        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task TheAlertIsSentOnceTheLastSuccessIsOldEnough()
    {
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;
        await Refresh();
        await Edit(s => s.LastSuccessUtc = DateTime.UtcNow.AddDays(-3));

        await Fail(3);

        Assert.Single(_sender.Sent);
    }

    // ---- technical failures -------------------------------------------------------------

    [Theory]
    [InlineData(FakeMauriaClient.Answer.Throw)]
    [InlineData(FakeMauriaClient.Answer.NullResponse)]
    [InlineData(FakeMauriaClient.Answer.MissingData)]
    public async Task TechnicalFailures_NeverAlertTheUser(FakeMauriaClient.Answer answer)
    {
        _mauria.Next = answer;

        await Fail(8);

        Assert.Empty(_sender.Sent);
        var status = await Status();
        Assert.Equal(8, status.ConsecutiveFailureCount);
        Assert.Equal(0, status.ConsecutiveCredentialFailureCount);
        Assert.Null(status.SuspendedUtc);
    }

    [Fact]
    public async Task AnOutageInTheMiddleDoesNotResetTheCredentialFailures()
    {
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;
        await Fail(2);

        _mauria.Next = FakeMauriaClient.Answer.Throw;
        await RefreshAfterBackoff();

        var status = await Status();
        Assert.Equal(3, status.ConsecutiveFailureCount);
        Assert.Equal(2, status.ConsecutiveCredentialFailureCount);
    }

    // ---- mail problems ---------------------------------------------------------------------

    [Fact]
    public async Task WhenTheMailCannotBeSent_NothingIsLostAndTheNextFailureRetries()
    {
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;
        _sender.Throw = true;

        await Fail(3);

        Assert.Empty(_sender.Sent);
        var status = await Status();
        Assert.Null(status.FailureEmailSentUtc);
        Assert.Equal(3, status.ConsecutiveFailureCount);

        _sender.Throw = false;
        await RefreshAfterBackoff();

        Assert.Single(_sender.Sent);
        Assert.NotNull((await Status()).FailureEmailSentUtc);
    }

    // ---- recovery --------------------------------------------------------------------------------

    [Fact]
    public async Task ASuccessStartsOverAndAllowsANewAlert()
    {
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;
        await Fail(3);
        Assert.Single(_sender.Sent);

        _mauria.Next = FakeMauriaClient.Answer.Ok;
        await RefreshAfterBackoff();

        var status = await Status();
        Assert.Equal(0, status.ConsecutiveFailureCount);
        Assert.Equal(0, status.ConsecutiveCredentialFailureCount);
        Assert.Null(status.FailureEmailSentUtc);
        Assert.NotNull(status.LastSuccessUtc);

        // a new outage warns again (the last success is now recent: wait for it to be old)
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;
        await Edit(s => s.LastSuccessUtc = DateTime.UtcNow.AddDays(-2));
        await Fail(3);
        Assert.Equal(2, _sender.Sent.Count);
    }

    [Fact]
    public async Task ASuccessReplacesTheStoredEvents()
    {
        _mauria.Events =
        [
            new PlanningEvent
            {
                Id = " e1 ", Title = " Salle A1\nAlgo\nTD ", ClassName = "TD",
                Start = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero),
                End = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero)
            }
        ];

        await Refresh();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await db.CalendarEvents.SingleAsync();
        Assert.Equal("e1", stored.Id);
        Assert.Equal("Salle A1\nAlgo\nTD", stored.Title);
        Assert.NotNull((await db.Users.SingleAsync()).LastUpdate);
    }

    // ---- problems on our side -------------------------------------------------------------------

    [Fact]
    public async Task APasswordThatCannotBeDecrypted_IsRecordedAndBacksOff()
    {
        _encryption.ThrowOnDecrypt = true;

        await Refresh();
        await Refresh();

        var status = await Status();
        Assert.Equal(1, status.ConsecutiveFailureCount);
        Assert.Equal(0, status.ConsecutiveCredentialFailureCount);
        Assert.NotNull(status.NextAttemptUtc);
        Assert.Contains("decryption", status.LastFailureReason);
        Assert.Equal(0, _mauria.PlanningCalls);
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task AnUnknownSchool_IsRecordedAndBacksOff()
    {
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Users.SingleAsync()).SchoolId = "removed-school";
            await db.SaveChangesAsync();
        }

        await Refresh();
        await Refresh();

        var status = await Status();
        Assert.Equal(1, status.ConsecutiveFailureCount);
        Assert.Contains("removed-school", status.LastFailureReason);
        Assert.Equal(0, _mauria.PlanningCalls);
        Assert.Empty(_sender.Sent);
    }

    // ---- suspension ---------------------------------------------------------------------------------

    [Fact]
    public async Task AfterTheAlertAndTheGracePeriod_TheRefreshIsSuspended()
    {
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;
        await Refresh();
        await Edit(s =>
        {
            s.ConsecutiveCredentialFailureCount = RefreshPolicy.SuspendAfterCredentialFailures - 1;
            s.FailureEmailSentUtc = DateTime.UtcNow - RefreshPolicy.SuspendGracePeriodAfterNotice - TimeSpan.FromHours(1);
        });

        await RefreshAfterBackoff();

        Assert.NotNull((await Status()).SuspendedUtc);
        var callsWhenSuspended = _mauria.PlanningCalls;

        await RefreshAfterBackoff();
        await RefreshAfterBackoff();

        Assert.Equal(callsWhenSuspended, _mauria.PlanningCalls);
    }

    [Fact]
    public async Task AnAccountThatFailedForMonthsWithoutAnAlert_IsWarnedFirst_AndSuspendedLater()
    {
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;
        await Refresh();
        await Edit(s =>
        {
            s.ConsecutiveCredentialFailureCount = RefreshPolicy.SuspendAfterCredentialFailures + 20;
            s.LastSuccessUtc = DateTime.UtcNow.AddDays(-40);
            s.FailureEmailSentUtc = null;
        });

        await RefreshAfterBackoff();

        // the alert goes out, and the account keeps being refreshed: the user has to get a chance to react
        Assert.Single(_sender.Sent);
        var status = await Status();
        Assert.NotNull(status.FailureEmailSentUtc);
        Assert.Null(status.SuspendedUtc);

        await RefreshAfterBackoff();
        Assert.Null((await Status()).SuspendedUtc);

        // once the grace period has passed after the alert, the next failure suspends it
        await Edit(s => s.FailureEmailSentUtc = DateTime.UtcNow - RefreshPolicy.SuspendGracePeriodAfterNotice - TimeSpan.FromHours(1));
        await RefreshAfterBackoff();
        Assert.NotNull((await Status()).SuspendedUtc);
        Assert.Single(_sender.Sent);
    }

    [Fact]
    public async Task AnAccountWithHundredsOfFailures_GetsItsAlertBeforeAnythingElse()
    {
        // what the migration does to accounts that are currently failing: the flag is cleared
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;
        await Refresh();
        await Edit(s =>
        {
            s.ConsecutiveCredentialFailureCount = 300;
            s.LastSuccessUtc = DateTime.UtcNow.AddDays(-200);
            s.FailureEmailSentUtc = null;
        });

        await RefreshAfterBackoff();

        Assert.Single(_sender.Sent);
        Assert.Null((await Status()).SuspendedUtc);
    }

    [Fact]
    public async Task ReactivatingASuspendedAccount_ResumesTheRefresh()
    {
        _mauria.Next = FakeMauriaClient.Answer.WrongCredentials;
        await Refresh();
        await Edit(s => s.SuspendedUtc = DateTime.UtcNow.AddDays(-1));
        var calls = _mauria.PlanningCalls;
        await Refresh();
        Assert.Equal(calls, _mauria.PlanningCalls);

        await Edit(RefreshPolicy.Reactivate);
        _mauria.Next = FakeMauriaClient.Answer.Ok;
        await Refresh();

        Assert.Equal(calls + 1, _mauria.PlanningCalls);
        Assert.Null((await Status()).SuspendedUtc);
    }
}

internal static class TimeSpanExtensions
{
    public static TimeSpan RoundToMinutes(this TimeSpan value) => TimeSpan.FromMinutes(Math.Round(value.TotalMinutes));
}
