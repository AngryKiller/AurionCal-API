using AurionCal.Api.Entities;
using AurionCal.Api.Enums;
using AurionCal.Api.Services;

namespace AurionCal.Tests.Refresh;

public class RefreshPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    private static UserRefreshStatus Status() => new() { UserId = Guid.NewGuid() };

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    [InlineData(3, 6)]
    [InlineData(4, 12)]
    [InlineData(300, 12)]
    public void Backoff_GrowsThenStaysAtTwelveHours(int failures, int expectedHours)
        => Assert.Equal(TimeSpan.FromHours(expectedHours), RefreshPolicy.ComputeBackoff(failures));

    [Fact]
    public void RecordFailure_CredentialFailure_CountsInBothCounters()
    {
        var status = Status();

        RefreshPolicy.RecordFailure(status, RefreshFailureKind.Credentials, "bad password", Now);

        Assert.Equal(1, status.ConsecutiveFailureCount);
        Assert.Equal(1, status.ConsecutiveCredentialFailureCount);
        Assert.Equal(Now.AddHours(1), status.NextAttemptUtc);
        Assert.Equal("bad password", status.LastFailureReason);
    }

    [Theory]
    [InlineData(RefreshFailureKind.Technical)]
    [InlineData(RefreshFailureKind.Internal)]
    public void RecordFailure_OtherKinds_DoNotCountAsCredentialFailures(RefreshFailureKind kind)
    {
        var status = Status();

        RefreshPolicy.RecordFailure(status, kind, "boom", Now);

        Assert.Equal(1, status.ConsecutiveFailureCount);
        Assert.Equal(0, status.ConsecutiveCredentialFailureCount);
        Assert.NotNull(status.NextAttemptUtc);
    }

    [Fact]
    public void RecordFailure_TruncatesTheReason()
    {
        var status = Status();

        RefreshPolicy.RecordFailure(status, RefreshFailureKind.Technical, new string('x', 900), Now);

        Assert.Equal(500, status.LastFailureReason!.Length);
    }

    [Fact]
    public void RecordFailure_SuspendsOnceTheUserWasWarnedAndHadTimeToReact()
    {
        var status = Status();
        status.ConsecutiveCredentialFailureCount = RefreshPolicy.SuspendAfterCredentialFailures - 1;
        status.FailureEmailSentUtc = Now - RefreshPolicy.SuspendGracePeriodAfterNotice;

        RefreshPolicy.RecordFailure(status, RefreshFailureKind.Credentials, "bad password", Now);

        Assert.Equal(Now, status.SuspendedUtc);
    }

    [Fact]
    public void RecordFailure_NeverSuspendsAnAccountThatWasNotWarned()
    {
        // e.g. an account that failed for months before the alert existed
        var status = Status();
        status.ConsecutiveCredentialFailureCount = 1000;
        status.FailureEmailSentUtc = null;

        RefreshPolicy.RecordFailure(status, RefreshFailureKind.Credentials, "bad password", Now);

        Assert.Null(status.SuspendedUtc);
    }

    [Fact]
    public void RecordFailure_GivesTheUserTimeAfterTheAlert()
    {
        var status = Status();
        status.ConsecutiveCredentialFailureCount = 100;
        status.FailureEmailSentUtc = Now - RefreshPolicy.SuspendGracePeriodAfterNotice + TimeSpan.FromHours(1);

        RefreshPolicy.RecordFailure(status, RefreshFailureKind.Credentials, "bad password", Now);

        Assert.Null(status.SuspendedUtc);
    }

    [Fact]
    public void RecordFailure_NotEnoughFailuresYet_DoesNotSuspendEvenAfterTheGracePeriod()
    {
        var status = Status();
        status.ConsecutiveCredentialFailureCount = 5;
        status.FailureEmailSentUtc = Now.AddDays(-60);

        RefreshPolicy.RecordFailure(status, RefreshFailureKind.Credentials, "bad password", Now);

        Assert.Null(status.SuspendedUtc);
    }


    [Fact]
    public void RecordFailure_TechnicalFailuresNeverSuspend()
    {
        var status = Status();
        status.ConsecutiveCredentialFailureCount = RefreshPolicy.SuspendAfterCredentialFailures - 1;
        status.FailureEmailSentUtc = Now.AddDays(-60);
        status.ConsecutiveFailureCount = 500;

        RefreshPolicy.RecordFailure(status, RefreshFailureKind.Technical, "down", Now);

        Assert.Null(status.SuspendedUtc);
    }

    [Fact]
    public void RecordSuccess_ResetsEverything()
    {
        var status = Status();
        RefreshPolicy.RecordFailure(status, RefreshFailureKind.Credentials, "bad", Now.AddDays(-1));
        status.FailureEmailSentUtc = Now.AddHours(-5);
        status.SuspendedUtc = Now.AddHours(-5);

        RefreshPolicy.RecordSuccess(status, Now);

        Assert.Equal(0, status.ConsecutiveFailureCount);
        Assert.Equal(0, status.ConsecutiveCredentialFailureCount);
        Assert.Equal(Now, status.LastSuccessUtc);
        Assert.Null(status.LastFailureUtc);
        Assert.Null(status.LastFailureReason);
        Assert.Null(status.NextAttemptUtc);
        Assert.Null(status.FailureEmailSentUtc);
        Assert.Null(status.SuspendedUtc);
    }

    [Fact]
    public void ShouldNotify_NeedsEnoughCredentialFailures()
    {
        var status = Status();
        status.ConsecutiveCredentialFailureCount = RefreshPolicy.NotifyAfterCredentialFailures - 1;
        Assert.False(RefreshPolicy.ShouldNotify(status, Now));

        status.ConsecutiveCredentialFailureCount = RefreshPolicy.NotifyAfterCredentialFailures;
        Assert.True(RefreshPolicy.ShouldNotify(status, Now));
    }

    [Fact]
    public void ShouldNotify_TechnicalFailuresAlone_NeverNotify()
    {
        var status = Status();
        status.ConsecutiveFailureCount = 50;
        status.ConsecutiveCredentialFailureCount = 0;

        Assert.False(RefreshPolicy.ShouldNotify(status, Now));
    }

    [Fact]
    public void ShouldNotify_OnlyOncePerOutage()
    {
        var status = Status();
        status.ConsecutiveCredentialFailureCount = 10;
        status.FailureEmailSentUtc = Now.AddHours(-1);

        Assert.False(RefreshPolicy.ShouldNotify(status, Now));
    }

    [Theory]
    [InlineData(2, false)]   // a short outage must not look like a password problem
    [InlineData(23, false)]
    [InlineData(25, true)]
    [InlineData(24 * 40, true)]
    public void ShouldNotify_WaitsForADayWithoutSuccess(int hoursSinceLastSuccess, bool expected)
    {
        var status = Status();
        status.ConsecutiveCredentialFailureCount = 5;
        status.LastSuccessUtc = Now.AddHours(-hoursSinceLastSuccess);

        Assert.Equal(expected, RefreshPolicy.ShouldNotify(status, Now));
    }

    [Fact]
    public void ShouldNotify_NeverSucceeded_DoesNotWait()
    {
        var status = Status();
        status.ConsecutiveCredentialFailureCount = 3;
        status.LastSuccessUtc = null;

        Assert.True(RefreshPolicy.ShouldNotify(status, Now));
    }

    [Fact]
    public void Reactivate_LiftsTheSuspensionAndStartsOver()
    {
        var status = Status();
        status.ConsecutiveFailureCount = 40;
        status.ConsecutiveCredentialFailureCount = 40;
        status.NextAttemptUtc = Now.AddHours(12);
        status.FailureEmailSentUtc = Now.AddDays(-20);
        status.SuspendedUtc = Now.AddDays(-5);

        RefreshPolicy.Reactivate(status);

        Assert.Equal(0, status.ConsecutiveFailureCount);
        Assert.Equal(0, status.ConsecutiveCredentialFailureCount);
        Assert.Null(status.NextAttemptUtc);
        Assert.Null(status.FailureEmailSentUtc);
        Assert.Null(status.SuspendedUtc);
    }
}
