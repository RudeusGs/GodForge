using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Enums;

namespace GodForge.Application.Features.Delivery.Services;

/// <summary>
/// Single canonical deadline and project-timezone policy shared across My Work,
/// Project Dashboard, Workload, Progress, and the background DeliveryReminderHostedService.
/// </summary>
public static class CanonicalDeadlinePolicy
{
    public const int DefaultDueSoonWindowDays = 3;

    public const string BucketOverdue = "overdue";
    public const string BucketDueToday = "due_today";
    public const string BucketDueTomorrow = "due_tomorrow";
    public const string BucketDueSoon = "due_soon";
    public const string BucketUpcoming = "upcoming";
    public const string BucketNoDueDate = "no_due_date";
    public const string BucketCompleted = "completed";
    public const string BucketCancelled = "cancelled";

    public sealed record DeadlineClassification(
        string Bucket,
        int? DaysUntilDue,
        bool IsOverdue,
        bool IsDueToday,
        bool IsDueTomorrow,
        bool IsDueSoon,
        DateOnly ProjectToday,
        string ProjectTimezone,
        int DueSoonWindowDays);

    public static string ResolveProjectTimezone(ProjectPlan? plan, ProjectDeliveryPolicy? policy)
    {
        if (!string.IsNullOrWhiteSpace(plan?.ProjectTimezone))
            return plan.ProjectTimezone.Trim();
        if (!string.IsNullOrWhiteSpace(policy?.ProjectTimezone))
            return policy.ProjectTimezone.Trim();
        return "UTC";
    }

    public static int ResolveDueSoonWindowDays(ProjectDeliveryPolicy? policy)
        => policy is null ? DefaultDueSoonWindowDays : Math.Clamp(policy.DueSoonWindowDays, 1, 30);

    public static DateOnly ResolveProjectDate(DateTimeOffset utcNow, string? timezoneId)
    {
        if (!string.IsNullOrWhiteSpace(timezoneId))
        {
            var trimmed = timezoneId.Trim();
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(trimmed);
                var local = TimeZoneInfo.ConvertTime(utcNow, tz);
                return DateOnly.FromDateTime(local.DateTime);
            }
            catch (TimeZoneNotFoundException)
            {
                if (TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmed, out var winId))
                {
                    try
                    {
                        var tz = TimeZoneInfo.FindSystemTimeZoneById(winId);
                        var local = TimeZoneInfo.ConvertTime(utcNow, tz);
                        return DateOnly.FromDateTime(local.DateTime);
                    }
                    catch (TimeZoneNotFoundException) { }
                    catch (InvalidTimeZoneException) { }
                }
            }
            catch (InvalidTimeZoneException) { }
        }

        return DateOnly.FromDateTime(utcNow.UtcDateTime);
    }

    public static DeadlineClassification ClassifyWorkItem(
        WorkItemStatus status,
        DateOnly? dueDate,
        DateOnly projectToday,
        string projectTimezone,
        int dueSoonWindowDays = DefaultDueSoonWindowDays)
    {
        var window = Math.Clamp(dueSoonWindowDays, 1, 30);
        if (status == WorkItemStatus.Done)
            return new(BucketCompleted, null, false, false, false, false, projectToday, projectTimezone, window);
        if (status == WorkItemStatus.Cancelled)
            return new(BucketCancelled, null, false, false, false, false, projectToday, projectTimezone, window);
        return ClassifyOpenDueDate(dueDate, projectToday, projectTimezone, window);
    }

    public static DeadlineClassification ClassifyMilestone(
        MilestoneStatus status,
        DateOnly? targetDate,
        DateOnly projectToday,
        string projectTimezone,
        int dueSoonWindowDays = DefaultDueSoonWindowDays)
    {
        var window = Math.Clamp(dueSoonWindowDays, 1, 30);
        if (status == MilestoneStatus.Accepted)
            return new(BucketCompleted, null, false, false, false, false, projectToday, projectTimezone, window);
        if (status == MilestoneStatus.Cancelled)
            return new(BucketCancelled, null, false, false, false, false, projectToday, projectTimezone, window);
        return ClassifyOpenDueDate(targetDate, projectToday, projectTimezone, window);
    }

    private static DeadlineClassification ClassifyOpenDueDate(
        DateOnly? dueDate,
        DateOnly projectToday,
        string projectTimezone,
        int window)
    {
        if (!dueDate.HasValue)
            return new(BucketNoDueDate, null, false, false, false, false, projectToday, projectTimezone, window);

        var days = dueDate.Value.DayNumber - projectToday.DayNumber;
        if (days < 0)
            return new(BucketOverdue, days, true, false, false, false, projectToday, projectTimezone, window);
        if (days == 0)
            return new(BucketDueToday, 0, false, true, false, true, projectToday, projectTimezone, window);
        if (days == 1)
            return new(BucketDueTomorrow, 1, false, false, true, true, projectToday, projectTimezone, window);
        if (days <= window)
            return new(BucketDueSoon, days, false, false, false, true, projectToday, projectTimezone, window);

        return new(BucketUpcoming, days, false, false, false, false, projectToday, projectTimezone, window);
    }

    /// <summary>
    /// Deterministic dedupe key for deadline reminders. Includes the target due date so rescheduling
    /// naturally allows a fresh reminder while superseding stale ones, and prevents duplicate reminders
    /// across worker restarts or horizontal replicas.
    /// </summary>
    public static string BuildDeadlineDedupeKey(string scope, Guid entityId, DateOnly dueDate, string bucket, DateOnly projectToday)
    {
        // For overdue items, remind at most once per local calendar day to prevent spam every poll tick.
        if (string.Equals(bucket, BucketOverdue, StringComparison.Ordinal))
            return $"deadline:{scope}:{entityId:N}:{dueDate:yyyyMMdd}:overdue:{projectToday:yyyyMMdd}";
        return $"deadline:{scope}:{entityId:N}:{dueDate:yyyyMMdd}:{bucket}";
    }

    public static string BuildDeadlineDedupePrefix(string scope, Guid entityId)
        => $"deadline:{scope}:{entityId:N}:";
}
