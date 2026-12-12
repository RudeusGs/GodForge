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
/// 2. Sends deduplicated upcoming-deadline, due-today, overdue work-item reminders,
///    and milestone-at-risk escalations to active members using CanonicalDeadlinePolicy,
///    batch-loaded preferences/dedupe keys, conflict-safe persistence, and post-commit SignalR.
/// </summary>
public sealed class DeliveryReminderHostedService(
    IServiceScopeFactory scopes,
    IClock clock,
    ILogger<DeliveryReminderHostedService> logger,
    IWorkspaceRealtimePublisher? realtime = null) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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
            try
            {
                await ProcessProjectAsync(proj.Id, proj.OrganizationId, now, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Delivery reminder sweep failed for project {ProjectId}.", proj.Id);
            }
        }
    }

    private async Task ProcessProjectAsync(Guid projectId, Guid organizationId, DateTimeOffset now, CancellationToken ct)
    {
        using var projectScope = scopes.CreateScope();
        var db = projectScope.ServiceProvider.GetRequiredService<GodForgeDbContext>();

        var policy = await db.ProjectDeliveryPolicies.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        var plan = await db.ProjectPlans.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);

        var tz = CanonicalDeadlinePolicy.ResolveProjectTimezone(plan, policy);
        var dueSoonWindowDays = CanonicalDeadlinePolicy.ResolveDueSoonWindowDays(policy);
        var unit = policy?.EstimationUnit ?? "points";
        var today = CanonicalDeadlinePolicy.ResolveProjectDate(now, tz);

        var items = await db.WorkItems.AsNoTracking().Where(w => w.ProjectId == projectId).ToListAsync(ct);
        if (items.Count == 0) return;

        var milestones = await db.Milestones.AsNoTracking().Where(m => m.ProjectId == projectId).ToListAsync(ct);
        ProjectPlanVersion? baseline = null;
        if (plan?.ApprovedBaselineVersionNumber is { } bv)
        {
            baseline = await db.ProjectPlanVersions.AsNoTracking()
                .FirstOrDefaultAsync(v => v.ProjectPlanId == plan.Id && v.VersionNumber == bv, ct);
        }

        // 1. Capture daily progress snapshot idempotently.
        var progress = ProjectProgressCalculator.Calculate(items, milestones, plan, baseline, unit, tz, now);
        var existingSnap = await db.ProjectProgressSnapshots
            .FirstOrDefaultAsync(s => s.ProjectId == projectId && s.SnapshotDate == today, ct);
        var msJson = System.Text.Json.JsonSerializer.Serialize(progress.Milestones);
        if (existingSnap is null)
        {
            db.ProjectProgressSnapshots.Add(ProjectProgressSnapshot.Create(
                projectId, today, tz, progress.EstimationMethod,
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

        // 2. Batch-load active project+org members (with roles for manager escalations).
        var activeMembers = await (
            from pm in db.ProjectMembers.AsNoTracking()
            join om in db.OrganizationMembers.AsNoTracking() on new { OrganizationId = organizationId, pm.UserId } equals new { om.OrganizationId, om.UserId }
            where pm.ProjectId == projectId && pm.Status == MembershipStatus.Active && om.Status == MembershipStatus.Active
            select new { pm.UserId, pm.Role }
        ).ToListAsync(ct);

        var activeMemberIds = activeMembers.Select(m => m.UserId).ToHashSet();
        var managerIds = activeMembers
            .Where(m => m.Role is ProjectRole.ProjectOwner or ProjectRole.Maintainer)
            .Select(m => m.UserId)
            .Distinct()
            .ToList();

        if (activeMemberIds.Count == 0)
        {
            await SaveProjectChangesSafelyAsync(db, projectId, ct);
            return;
        }

        // Batch-load account master switches and per-event notification preferences (zero N+1).
        var globalInAppDisabled = (await db.UserSettings.AsNoTracking()
            .Where(s => activeMemberIds.Contains(s.UserId) && !s.NotificationInApp)
            .Select(s => s.UserId)
            .ToListAsync(ct))
            .ToHashSet();

        var prefRows = await db.NotificationPreferences.AsNoTracking()
            .Where(p => activeMemberIds.Contains(p.UserId))
            .Select(p => new { p.UserId, p.EventType, p.InApp })
            .ToListAsync(ct);
        var optedOut = prefRows
            .Where(p => !p.InApp)
            .Select(p => (p.UserId, p.EventType))
            .ToHashSet();

        bool AllowsInApp(Guid userId, string eventType)
            => !globalInAppDisabled.Contains(userId) && !optedOut.Contains((userId, eventType));

        // Build candidate reminders first, then batch-query existing dedupe keys once!
        var candidates = new List<(Guid UserId, string EventType, string Title, string Message, string Link, string DedupeKey, string Category, string Severity, string PayloadJson)>();

        foreach (var wi in items.Where(w => w.Status != WorkItemStatus.Done && w.Status != WorkItemStatus.Cancelled && w.DueDate.HasValue && w.PrimaryAssigneeUserId.HasValue))
        {
            var recipient = wi.PrimaryAssigneeUserId!.Value;
            if (!activeMemberIds.Contains(recipient)) continue;

            var dl = CanonicalDeadlinePolicy.ClassifyWorkItem(wi.Status, wi.DueDate, today, tz, dueSoonWindowDays);
            string? eventType = dl.Bucket switch
            {
                CanonicalDeadlinePolicy.BucketOverdue => "work_item_overdue",
                CanonicalDeadlinePolicy.BucketDueToday => "work_item_due_today",
                CanonicalDeadlinePolicy.BucketDueTomorrow or CanonicalDeadlinePolicy.BucketDueSoon => "work_item_due_soon",
                _ => null
            };
            if (eventType is null) continue;
            if (!AllowsInApp(recipient, eventType)) continue;
            if (eventType == "work_item_due_soon" && !AllowsInApp(recipient, "deadline_upcoming")) continue;

            var def = CanonicalNotificationCatalog.Resolve(eventType);
            var target = new CanonicalNotificationCatalog.NotificationTargetDto("work_item", organizationId, projectId, wi.Id.ToString(), wi.Key, Tab: "overview");
            var link = CanonicalNotificationCatalog.BuildCanonicalLink(target) ?? $"/organizations/{organizationId}/projects/{projectId}/work?item={Uri.EscapeDataString(wi.Key)}";
            var dedupeKey = CanonicalDeadlinePolicy.BuildDeadlineDedupeKey("wi", wi.Id, wi.DueDate!.Value, dl.Bucket, today);
            var payload = CanonicalNotificationCatalog.SerializePayload(
                eventType,
                new Dictionary<string, string>
                {
                    ["key"] = wi.Key,
                    ["title"] = wi.Title,
                    ["dueDate"] = wi.DueDate.Value.ToString("yyyy-MM-dd")
                },
                target,
                dl.IsOverdue ? "resolve_overdue" : "open_work_item");

            var title = eventType == "work_item_overdue"
                ? $"Overdue work item: {wi.Key}"
                : eventType == "work_item_due_today"
                    ? $"Due today: {wi.Key}"
                    : $"Upcoming deadline ({wi.DueDate.Value:yyyy-MM-dd}): {wi.Key}";

            candidates.Add((recipient, eventType, title, wi.Title, link, dedupeKey, def.Category, def.DefaultSeverity, payload));
        }

        // 3. Milestone-at-risk escalations (overdue or CPM critical-path slip) -> managers/owners ONLY.
        if (managerIds.Count > 0 && milestones.Count > 0)
        {
            var deps = await db.WorkItemDependencies.AsNoTracking().Where(d => d.ProjectId == projectId).ToListAsync(ct);
            var cpm = CriticalPathCalculator.Compute(items, deps, milestones, plan?.PlannedStartDate ?? today);
            var cpmMsById = cpm.MilestoneSchedules.ToDictionary(m => m.MilestoneId);

            foreach (var ms in milestones.Where(m => m.Status != MilestoneStatus.Accepted && m.Status != MilestoneStatus.Cancelled && m.TargetDate.HasValue))
            {
                var isOverdue = ms.TargetDate!.Value < today;
                var isSlipping = cpmMsById.TryGetValue(ms.Id, out var sched) && sched.IsAtRisk && sched.SlipDays is > 0;
                if (!isOverdue && !isSlipping) continue;

                var slipDays = isOverdue ? (today.DayNumber - ms.TargetDate.Value.DayNumber) : (sched?.SlipDays ?? 1);
                var msTarget = new CanonicalNotificationCatalog.NotificationTargetDto("milestone", organizationId, projectId, ms.Id.ToString(), Tab: "milestones");
                var msLink = CanonicalNotificationCatalog.BuildCanonicalLink(msTarget) ?? $"/organizations/{organizationId}/projects/{projectId}/planning?milestone={ms.Id}";
                var def = CanonicalNotificationCatalog.Resolve("milestone_at_risk");
                var payload = CanonicalNotificationCatalog.SerializePayload(
                    "milestone_at_risk",
                    new Dictionary<string, string>
                    {
                        ["milestone"] = ms.Title,
                        ["targetDate"] = ms.TargetDate.Value.ToString("yyyy-MM-dd"),
                        ["days"] = Math.Max(1, slipDays).ToString()
                    },
                    msTarget,
                    "open_milestone");

                foreach (var mgr in managerIds)
                {
                    if (!AllowsInApp(mgr, "milestone_at_risk")) continue;
                    var dedupeKey = CanonicalDeadlinePolicy.BuildDeadlineDedupeKey("ms", ms.Id, ms.TargetDate.Value, CanonicalDeadlinePolicy.BucketOverdue, today);
                    candidates.Add((mgr, "milestone_at_risk", $"Milestone at risk: {ms.Title}", ms.Title, msLink, dedupeKey, def.Category, def.DefaultSeverity, payload));
                }
            }
        }

        // Single batch dedupe check against DB + in-memory deduplication.
        var notifiedUsers = new HashSet<Guid>();
        if (candidates.Count > 0)
        {
            var allKeys = candidates.Select(c => c.DedupeKey).Distinct().ToList();
            var existingPairs = (await db.Notifications.AsNoTracking()
                .Where(n => n.ProjectId == projectId && n.DedupeKey != null && allKeys.Contains(n.DedupeKey))
                .Select(n => new { n.UserId, n.DedupeKey })
                .ToListAsync(ct))
                .Select(x => (x.UserId, x.DedupeKey!))
                .ToHashSet();

            var insertedPairs = new HashSet<(Guid, string)>();
            foreach (var c in candidates)
            {
                var pair = (c.UserId, c.DedupeKey);
                if (existingPairs.Contains(pair) || !insertedPairs.Add(pair))
                    continue;

                db.Notifications.Add(Notification.Create(
                    c.UserId, projectId, c.EventType, c.Title, c.Message, c.Link, now,
                    c.DedupeKey, c.Category, c.Severity, c.PayloadJson));
                notifiedUsers.Add(c.UserId);
            }
        }

        var saved = await SaveProjectChangesSafelyAsync(db, projectId, ct);
        if (saved && realtime is not null)
        {
            foreach (var uid in notifiedUsers)
            {
                try
                {
                    await realtime.PublishAsync(new WorkspaceRealtimeEvent("notification.created", ProjectId: projectId, UserId: uid, Timestamp: now), ct);
                }
                catch
                {
                    // Realtime push is advisory.
                }
            }
        }
    }

    private async Task<bool> SaveProjectChangesSafelyAsync(GodForgeDbContext db, Guid projectId, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex)
        {
            logger.LogWarning(ex, "Concurrent snapshot or notification dedupe conflict while saving reminder sweep for project {ProjectId}; skipping duplicate insert.", projectId);
            return false;
        }
    }
}
