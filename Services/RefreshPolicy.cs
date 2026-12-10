using AurionCal.Api.Entities;
using AurionCal.Api.Enums;

namespace AurionCal.Api.Services;

/// <summary>
/// Rules and state transitions of the planning refresh: when to retry, when to warn the user, when to stop.
/// Pure functions on <see cref="UserRefreshStatus"/>, so that they can be tested without a database.
/// </summary>
public static class RefreshPolicy
{
    /// <summary>Credential failures in a row before the user is warned by email.</summary>
    public const int NotifyAfterCredentialFailures = 3;

    /// <summary>
    /// Credential failures in a row after which the refresh can be suspended (about two weeks at one attempt
    /// every 12 hours), so that we stop sending invalid credentials to Aurion. See <see cref="ShouldSuspend"/>.
    /// </summary>
    public const int SuspendAfterCredentialFailures = 30;

    /// <summary>The user gets this long after the alert email before the refresh is suspended.</summary>
    public static readonly TimeSpan SuspendGracePeriodAfterNotice = TimeSpan.FromDays(14);

    /// <summary>
    /// No email is sent while the last success is more recent than this: a short outage on Aurion's side
    /// must not look like a password problem.
    /// </summary>
    public static readonly TimeSpan MinTimeWithoutSuccessBeforeNotice = TimeSpan.FromHours(24);

    private const int MaxReasonLength = 500;

    public static TimeSpan ComputeBackoff(int consecutiveFailures) => consecutiveFailures switch
    {
        <= 1 => TimeSpan.FromHours(1),
        2 => TimeSpan.FromHours(3),
        3 => TimeSpan.FromHours(6),
        _ => TimeSpan.FromHours(12)
    };

    public static void RecordSuccess(UserRefreshStatus status, DateTime nowUtc)
    {
        status.ConsecutiveFailureCount = 0;
        status.ConsecutiveCredentialFailureCount = 0;
        status.LastSuccessUtc = nowUtc;
        status.LastFailureUtc = null;
        status.LastFailureReason = null;
        status.NextAttemptUtc = null;
        status.FailureEmailSentUtc = null;
        status.SuspendedUtc = null;
    }

    public static void RecordFailure(UserRefreshStatus status, RefreshFailureKind kind, string reason, DateTime nowUtc)
    {
        status.ConsecutiveFailureCount++;
        if (kind == RefreshFailureKind.Credentials)
            status.ConsecutiveCredentialFailureCount++;

        status.LastFailureUtc = nowUtc;
        status.LastFailureReason = reason.Length <= MaxReasonLength ? reason : reason[..MaxReasonLength];
        status.NextAttemptUtc = nowUtc + ComputeBackoff(status.ConsecutiveFailureCount);

        if (ShouldSuspend(status, nowUtc))
            status.SuspendedUtc = nowUtc;
    }

    /// <summary>
    /// A refresh is suspended only once the user has been warned: enough credential failures and an alert email
    /// sent at least <see cref="SuspendGracePeriodAfterNotice"/> ago. There is no other way to get suspended,
    /// not even after months of failures: the email always goes first (if it cannot be sent, the account keeps
    /// being retried, the error is logged each time and the alert stays in the calendar feed).
    /// </summary>
    public static bool ShouldSuspend(UserRefreshStatus status, DateTime nowUtc)
        => status.ConsecutiveCredentialFailureCount >= SuspendAfterCredentialFailures
           && status.FailureEmailSentUtc is { } notifiedUtc
           && nowUtc - notifiedUtc >= SuspendGracePeriodAfterNotice;

    /// <summary>The alert is sent once per outage, and only for credential failures.</summary>
    public static bool ShouldNotify(UserRefreshStatus status, DateTime nowUtc)
        => status.FailureEmailSentUtc is null && HasCredentialOutage(status, nowUtc);

    /// <summary>
    /// Whether the calendar feed should show the alert event. Unlike the email, it does not depend on a message
    /// being delivered: it stays for as long as the credentials are invalid, and disappears by itself once a
    /// refresh succeeds again (the user logged in with the new password).
    /// </summary>
    public static bool ShouldWarnInFeed(UserRefreshStatus? status, DateTime nowUtc)
        => status is not null && HasCredentialOutage(status, nowUtc);

    private static bool HasCredentialOutage(UserRefreshStatus status, DateTime nowUtc)
        => status.ConsecutiveCredentialFailureCount >= NotifyAfterCredentialFailures
           && (status.LastSuccessUtc is null || nowUtc - status.LastSuccessUtc >= MinTimeWithoutSuccessBeforeNotice);

    /// <summary>The user proved that their credentials work: start over.</summary>
    public static void Reactivate(UserRefreshStatus status)
    {
        status.ConsecutiveFailureCount = 0;
        status.ConsecutiveCredentialFailureCount = 0;
        status.NextAttemptUtc = null;
        status.FailureEmailSentUtc = null;
        status.SuspendedUtc = null;
    }
}
