using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GodForge.Worker.Handlers;

/// <summary>
/// Durable periodic background service that:
/// 1. Captures daily timezone-anchored project progress snapshots (Part 19).
/// 2. Sends deduplicated upcoming-deadline and overdue work item reminders to active members
///    respecting user notification preferences (Part 26).
/// </summary>
public sealed class DeliveryReminderHostedService(
    IServiceScopeFactory scopes,
    IClock clock,
    ILogger<DeliveryReminderHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Short initial delay so startup migrations & health checks finish first.
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunSweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Delivery reminder & progress snapshot sweep encountered an error.");
            }

            try { await Task.Delay(Interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task RunSweepAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GodForgeDbContext>();
        var now = clock.UtcNow;

        var activeProjects = await db.Projects.AsNoTracking()
            .Where(p => p.DeletedAt == null && p.Status == ProjectStatus.Active)
            .Select(p => new { p.Id, p.OrganizationId })
            .ToListAsync(ct);

        foreach (var proj in activeProjects)
        {
            ct.ThrowIfCancellationRequested();
            var policy = await db.ProjectDeliveryPolicies.AsNoTracking()
                .FirstOrDefaultAsync(p => p.ProjectId == proj.Id, ct);
            var tz = policy?.ProjectTimezone ?? "UTC";
            var unit = policy?.EstimationUnit ?? "points";
            var today = ProjectProgressCalculator.ResolveProjectDate(now, tz);

            var items = await db.WorkItems.AsNoTracking().Where(w => w.ProjectId == proj.Id).ToListAsync(ct);
            if (items.Count == 0) continue;

            var milestones = await db.Milestones.AsNoTracking().Where(m => m.ProjectId == proj.Id).ToListAsync(ct);
            var plan = await db.ProjectPlans.AsNoTracking().FirstOrDefaultAsync(p => p.ProjectId == proj.Id, ct);
            ProjectPlanVersion? baseline = null;
            if (plan?.ApprovedBaselineVersionNumber is { } bv)
            {
                baseline = await db.ProjectPlanVersions.AsNoTracking()
                    .FirstOrDefaultAsync(v => v.ProjectPlanId == plan.Id && v.VersionNumber == bv, ct);
            }

            // 1. Capture daily progress snapshot idempotently.
            var progress = ProjectProgressCalculator.Calculate(items, milestones, plan, baseline, unit, tz, now);
            var existingSnap = await db.ProjectProgressSnapshots
                .FirstOrDefaultAsync(s => s.ProjectId == proj.Id && s.SnapshotDate == today, ct);
            var msJson = System.Text.Json.JsonSerializer.Serialize(progress.Milestones);
            if (existingSnap is null)
            {
                db.ProjectProgressSnapshots.Add(ProjectProgressSnapshot.Create(
                    proj.Id, today, tz, progress.EstimationMethod,
                    progress.TotalCurrentPlannedEffort, progress.AcceptedPlannedEffort, progress.InProgressEffort,
                    progress.ReviewPendingEffort, progress.AwaitingAcceptanceEffort, progress.BlockedEffort,
                    progress.OverdueEffort, progress.BaselinePlannedEffort, progress.AddedScopeEffort,
                    progress.RemovedScopeEffort, progress.ReopenedEffort, progress.RemainingEffort,
                    progress.PlannedProgressPercent, progress.OfficialProgressPercent, progress.ScheduleVariancePercent,
                    msJson, now));
            }
            else
            {
                existingSnap.Refresh(
                    progress.EstimationMethod, progress.TotalCurrentPlannedEffort, progress.AcceptedPlannedEffort,
                    progress.InProgressEffort, progress.ReviewPendingEffort, progress.AwaitingAcceptanceEffort,
                    progress.BlockedEffort, progress.OverdueEffort, progress.BaselinePlannedEffort,
                    progress.AddedScopeEffort, progress.RemovedScopeEffort, progress.ReopenedEffort,
                    progress.RemainingEffort, progress.PlannedProgressPercent, progress.OfficialProgressPercent,
                    progress.ScheduleVariancePercent, msJson, now);
            }

            // 2. Durable deadline & overdue reminders to active members only.
            var activeMemberIds = (await (
                from pm in db.ProjectMembers.AsNoTracking()
                join om in db.OrganizationMembers.AsNoTracking() on new { OrganizationId = proj.OrganizationId, pm.UserId } equals new { om.OrganizationId, om.UserId }
                where pm.ProjectId == proj.Id && pm.Status == MembershipStatus.Active && om.Status == MembershipStatus.Active
                select pm.UserId
            ).ToListAsync(ct)).ToHashSet();

            var soonCutoff = today.AddDays(2);
            foreach (var wi in items.Where(w => w.Status != WorkItemStatus.Done && w.Status != WorkItemStatus.Cancelled && w.DueDate.HasValue && w.PrimaryAssigneeUserId.HasValue))
            {
                var recipient = wi.PrimaryAssigneeUserId!.Value;
                if (!activeMemberIds.Contains(recipient)) continue;

                string? eventType = null;
                string? title = null;
                if (wi.DueDate!.Value < today)
                {
                    eventType = "work_item_overdue";
                    title = $"Overdue work item: {wi.Key}";
                }
                else if (wi.DueDate.Value <= soonCutoff)
                {
                    eventType = "deadline_upcoming";
                    title = $"Upcoming deadline ({wi.DueDate.Value:yyyy-MM-dd}): {wi.Key}";
                }

                if (eventType is null || title is null) continue;

                var pref = await db.NotificationPreferences.AsNoTracking()
                    .FirstOrDefaultAsync(p => p.UserId == recipient && p.EventType == eventType, ct);
                if (pref is not null && !pref.InApp) continue;

                var dedupeKey = $"{eventType}:{wi.Id:N}:{today:yyyyMMdd}";
                var alreadySent = await db.Notifications.AsNoTracking()
                    .AnyAsync(n => n.UserId == recipient && n.DedupeKey == dedupeKey, ct);
                if (alreadySent) continue;

                db.Notifications.Add(Notification.Create(
                    recipient, proj.Id, eventType, title, wi.Title,
                    $"/projects/{proj.Id}/work?item={Uri.EscapeDataString(wi.Key)}", now, dedupeKey));
            }

            await db.SaveChangesAsync(ct);
        }
    }
}
