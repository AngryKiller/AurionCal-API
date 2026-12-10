using System.Collections.Concurrent;
using AurionCal.Api.Contexts;
using AurionCal.Api.Enums;
using AurionCal.Api.Services.Interfaces;
using Ical.Net.CalendarComponents;
using Microsoft.EntityFrameworkCore;
using CalendarEvent = AurionCal.Api.Entities.CalendarEvent;
using AurionCal.Api.Schools;
using AurionCal.Api.Services.Formatting;
using Ical.Net;
using Ical.Net.Serialization;
using AurionCal.Api.Entities;

namespace AurionCal.Api.Services;

public class CalendarService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IEncryptionService _keyVaultService;
    private readonly ILogger<CalendarService> _logger;
    private readonly ISchoolCatalog _schools;
    private readonly IEventFormatterFactory _formatters;

    // Cache pour les SemaphoreSlim pour éviter de les recréer constamment
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();

    public CalendarService(IEncryptionService keyVaultService, IServiceScopeFactory scopeFactory, ILogger<CalendarService> logger,
        ISchoolCatalog schools, IEventFormatterFactory formatters)
    {
        _schools = schools;
        _formatters = formatters;
        _keyVaultService = keyVaultService;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task RefreshCalendarEventsAsync(Guid userId, CancellationToken c)
    {
        var userLock = _locks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        await userLock.WaitAsync(c);

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var user = await db.Users
                .Include(u => u.RefreshStatus)
                .FirstOrDefaultAsync(u => u.Id == userId, c);
            if (user == null) return;

            var status = user.RefreshStatus ??= new UserRefreshStatus { UserId = user.Id };
            var now = DateTime.UtcNow;

            // A suspended account is only retried once the user has logged in again
            if (status.SuspendedUtc.HasValue) return;

            status.LastAttemptUtc = now;

            if (status.NextAttemptUtc.HasValue && status.NextAttemptUtc.Value > now)
            {
                await db.SaveChangesAsync(c);
                return;
            }

            var fetch = await FetchPlanningAsync(scope.ServiceProvider, user, c);

            if (fetch.Events is null)
                await HandleFailureAsync(db, scope.ServiceProvider, user, status, fetch, now, c);
            else
                await StoreEventsAsync(db, user, status, fetch.Events, now, c);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while refreshing the planning of user {UserId}", userId);
        }
        finally
        {
            userLock.Release();
        }
    }

    private sealed record PlanningFetch(List<PlanningEvent>? Events, RefreshFailureKind? FailureKind, string? FailureReason)
    {
        public static PlanningFetch Success(List<PlanningEvent> events) => new(events, null, null);

        public static PlanningFetch Failure(RefreshFailureKind kind, string reason) => new(null, kind, reason);
    }

    /// <summary>Calls Mauria and sorts the outcome: events, or a failure of a known kind. Never throws on failures.</summary>
    private async Task<PlanningFetch> FetchPlanningAsync(IServiceProvider services, User user, CancellationToken c)
    {
        var school = _schools.GetById(user.SchoolId);
        if (school is null)
        {
            _logger.LogError("Unknown school '{SchoolId}' for user {UserId}", user.SchoolId, user.Id);
            return PlanningFetch.Failure(RefreshFailureKind.Internal, $"Unknown school '{user.SchoolId}'");
        }

        string password;
        try
        {
            password = await _keyVaultService.DecryptAsync(user.Password, c);
        }
        catch (Exception ex) when (!c.IsCancellationRequested)
        {
            _logger.LogError(ex, "Could not decrypt the stored password of user {UserId}", user.Id);
            return PlanningFetch.Failure(RefreshFailureKind.Internal, $"Password decryption failed: {ex.GetType().Name}");
        }

        GetPlanningResponse? result;
        try
        {
            result = await services.GetRequiredService<IMauriaClient>().GetPlanningAsync(school, user.Email, password, c);
        }
        catch (Exception ex) when (!c.IsCancellationRequested)
        {
            return PlanningFetch.Failure(RefreshFailureKind.Technical, $"Exception: {ex.Message}");
        }

        return result switch
        {
            null => PlanningFetch.Failure(RefreshFailureKind.Technical, "Planning response null"),
            { Success: false } => PlanningFetch.Failure(RefreshFailureKind.Credentials, "Mauria returned Success=false"),
            { Data: null } => PlanningFetch.Failure(RefreshFailureKind.Technical, "Planning missing data"),
            _ => PlanningFetch.Success(result.Data)
        };
    }

    private async Task StoreEventsAsync(ApplicationDbContext db, User user, UserRefreshStatus status,
        List<PlanningEvent> rawEvents, DateTime now, CancellationToken c)
    {
        await using var tx = await db.Database.BeginTransactionAsync(c);

        await db.CalendarEvents
            .Where(e => e.UserId == user.Id)
            .ExecuteDeleteAsync(c);

        var newEvents = rawEvents
            .Where(e => !string.IsNullOrWhiteSpace(e.Id))
            .GroupBy(e => e.Id.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Select(e => new CalendarEvent
            {
                Id = e.Id.Trim(),
                Title = e.Title.Trim(),
                Start = e.Start.ToUniversalTime(),
                End = e.End.ToUniversalTime(),
                ClassName = e.ClassName,
                UserId = user.Id // utiliser la FK plutôt que l'entité
            })
            .ToList();

        if (newEvents.Count > 0)
        {
            await db.CalendarEvents.AddRangeAsync(newEvents, c);
        }

        user.LastUpdate = now;
        RefreshPolicy.RecordSuccess(status, now);

        await db.SaveChangesAsync(c);
        await tx.CommitAsync(c);
    }

    private async Task HandleFailureAsync(ApplicationDbContext db, IServiceProvider services, User user,
        UserRefreshStatus status, PlanningFetch fetch, DateTime now, CancellationToken c)
    {
        RefreshPolicy.RecordFailure(status, fetch.FailureKind!.Value, fetch.FailureReason!, now);
        await db.SaveChangesAsync(c);

        _logger.LogWarning("Planning refresh failed for user {UserId} ({Kind}, {Count} in a row): {Reason}",
            user.Id, fetch.FailureKind, status.ConsecutiveFailureCount, fetch.FailureReason);

        if (status.SuspendedUtc.HasValue)
        {
            _logger.LogWarning("Planning refresh suspended for user {UserId} after {Count} credential failures; it resumes when the user logs in again",
                user.Id, status.ConsecutiveCredentialFailureCount);
        }

        if (RefreshPolicy.ShouldNotify(status, now))
            await TryNotifyAsync(db, services, user, status, c);
    }

    /// <summary>
    /// Sends the alert email. A failure here is logged with its own message and the "sent" flag stays empty,
    /// so the next failed refresh tries again.
    /// </summary>
    private async Task TryNotifyAsync(ApplicationDbContext db, IServiceProvider services, User user,
        UserRefreshStatus status, CancellationToken c)
    {
        try
        {
            var notifier = services.GetRequiredService<RefreshFailureNotifier>();
            await notifier.SendDataFetchErrorAsync(user.Email, user.LastUpdate, c);

            status.FailureEmailSentUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(c);
        }
        catch (Exception ex) when (!c.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to send the refresh failure email for user {UserId}; it will be retried after the next failed refresh", user.Id);
        }
    }

    public string GenerateCalendarFeed(IEnumerable<CalendarEvent> planningEvents, School school, FormatOptions? options = null,
        FeedAlert? alert = null)
    {
        options ??= FormatOptions.Default;
        var formatter = _formatters.For(school);
        var calendar = new Calendar();
        calendar.AddTimeZone(new VTimeZone("Europe/Paris"));

        foreach (var evt in planningEvents)
        {
            if (!formatter.IsVisible(evt, options)) continue;
            calendar.Events.Add(formatter.Format(evt, options));
        }

        if (alert is not null)
            calendar.Events.Add(FeedAlertEvent.Create(alert, DateTime.UtcNow));

        return new CalendarSerializer().SerializeToString(calendar);
    }
}