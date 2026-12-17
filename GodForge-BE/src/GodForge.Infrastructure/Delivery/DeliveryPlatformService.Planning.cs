using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Delivery;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Delivery;

public sealed partial class DeliveryPlatformService
{
    private static readonly HashSet<string> DelegatablePermissions = new(StringComparer.Ordinal)
    {
        Permissions.PlansManage,
        Permissions.MilestonesManage,
        Permissions.WorkItemsAccept,
        Permissions.WorkItemsAssign,
        Permissions.WorkItemsSelectReviewer,
        Permissions.WorkItemsSelectAcceptanceOwner,
        Permissions.WorkItemsManageEstimates,
        Permissions.WorkItemsManagePlanScope,
        Permissions.WorkItemsManageGovernance,
        Permissions.WorkItemsCancel,
        Permissions.PullRequestsMerge,
        Permissions.WorkloadRead
    };

    // --- Project Plan & Baselines (Part 16) ---

    public async Task<Result<ProjectPlanDto>> GetProjectPlanAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var plan = await db.ProjectPlans.AsNoTracking().FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        if (plan is null)
        {
            var policy = await GetOrCreatePolicyAsync(projectId, ct);
            var created = ProjectPlan.Create(projectId, "Project Delivery Plan", string.Empty, null, null, policy.ProjectTimezone, "[]", "[]", "[]", string.Empty, actorId, clock.UtcNow);
            db.ProjectPlans.Add(created);
            await db.SaveChangesAsync(ct);
            plan = created;
        }

        return MapPlan(plan);
    }

    public async Task<Result<ProjectPlanDto>> UpsertProjectPlanAsync(
        Guid projectId, Guid actorId, UpsertProjectPlanRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var now = clock.UtcNow;
        var plan = await db.ProjectPlans.FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        if (plan is null)
        {
            plan = ProjectPlan.Create(
                projectId, request.Title, request.Objectives, request.PlannedStartDate, request.PlannedEndDate,
                request.ProjectTimezone, SerializeJson(request.Phases), SerializeJson(request.DeliveryCriteria),
                SerializeJson(request.AcceptanceCriteria), request.Assumptions, actorId, now);
            db.ProjectPlans.Add(plan);
        }
        else
        {
            if (request.ExpectedVersion.HasValue && request.ExpectedVersion.Value != plan.Version)
                return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Project plan was modified concurrently. Reload and retry.");

            var datesChanged = plan.PlannedStartDate != request.PlannedStartDate || plan.PlannedEndDate != request.PlannedEndDate;
            if (plan.ApprovedBaselineVersionNumber.HasValue && datesChanged && string.IsNullOrWhiteSpace(request.ChangeReason))
                return ApplicationError.Validation("PLAN_CHANGE_REASON_REQUIRED", "A documented change reason is required when modifying dates or scope of a baselined plan.");

            try
            {
                plan.Update(
                    request.Title, request.Objectives, request.PlannedStartDate, request.PlannedEndDate,
                    request.ProjectTimezone, SerializeJson(request.Phases), SerializeJson(request.DeliveryCriteria),
                    SerializeJson(request.AcceptanceCriteria), request.Assumptions, actorId, plan.Version, now);
            }
            catch (ArgumentException ex) { return ApplicationError.Validation("VALIDATION_ERROR", ex.Message); }
        }

        // Capture immutable version snapshot.
        var progress = await ComputeProgressInternalAsync(projectId, ct);
        var snapshotJson = SerializeJson(new
        {
            plan.Title,
            plan.Objectives,
            plan.PlannedStartDate,
            plan.PlannedEndDate,
            plan.ProjectTimezone,
            phases = request.Phases,
            deliveryCriteria = request.DeliveryCriteria,
            acceptanceCriteria = request.AcceptanceCriteria,
            plan.Assumptions,
            milestones = progress.Milestones
        });

        db.ProjectPlanVersions.Add(ProjectPlanVersion.Create(
            plan.Id, projectId, plan.CurrentVersionNumber, false,
            request.ChangeSummary ?? $"Updated plan (v{plan.CurrentVersionNumber})",
            request.ChangeReason ?? "Plan update",
            snapshotJson,
            progress.TotalCurrentPlannedEffort,
            progress.EligibleItemCount,
            actorId, now));

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.PlanUpdated, "project_plan", plan.Id, "succeeded",
            new { plan.CurrentVersionNumber, request.ChangeReason, plan.PlannedStartDate, plan.PlannedEndDate }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.PlanUpdated, "project_plan", $"v{plan.CurrentVersionNumber}", ActivityStatus.Succeeded, correlationId, null, ct);

        await db.SaveChangesAsync(ct);
        return MapPlan(plan);
    }

    public async Task<Result<ProjectPlanVersionDto>> ApprovePlanBaselineAsync(
        Guid projectId, Guid actorId, ApproveBaselineRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var now = clock.UtcNow;
        var plan = await db.ProjectPlans.FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        if (plan is null)
        {
            var policy = await GetOrCreatePolicyAsync(projectId, ct);
            plan = ProjectPlan.Create(projectId, "Project Delivery Plan", string.Empty, null, null, policy.ProjectTimezone, "[]", "[]", "[]", string.Empty, actorId, now);
            db.ProjectPlans.Add(plan);
        }

        var nextVer = (await db.ProjectPlanVersions.Where(v => v.ProjectPlanId == plan.Id).Select(v => (int?)v.VersionNumber).MaxAsync(ct) ?? 0) + 1;
        var progress = await ComputeProgressInternalAsync(projectId, ct);

        var snapshotJson = SerializeJson(new
        {
            plan.Title,
            plan.Objectives,
            plan.PlannedStartDate,
            plan.PlannedEndDate,
            plan.ProjectTimezone,
            phases = DeserializePhases(plan.PhasesJson),
            milestones = progress.Milestones,
            progress.TotalCurrentPlannedEffort,
            progress.EligibleItemCount
        });

        var version = ProjectPlanVersion.Create(
            plan.Id, projectId, nextVer, true,
            string.IsNullOrWhiteSpace(request.ChangeSummary) ? $"Approved Baseline v{nextVer}" : request.ChangeSummary,
            string.IsNullOrWhiteSpace(request.ChangeReason) ? "Owner approved project baseline" : request.ChangeReason,
            snapshotJson,
            progress.TotalCurrentPlannedEffort,
            progress.EligibleItemCount,
            actorId, now);

        db.ProjectPlanVersions.Add(version);
        plan.MarkApprovedBaseline(nextVer, actorId, now);

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.PlanBaselineApproved, "project_plan", plan.Id, "succeeded",
            new { baselineVersion = nextVer, progress.TotalCurrentPlannedEffort, request.ChangeReason }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.PlanBaselineApproved, "project_plan", $"baseline-v{nextVer}", ActivityStatus.Succeeded, correlationId, null, ct);

        await db.SaveChangesAsync(ct);
        var names = await LoadUserNamesAsync([actorId], ct);
        return new ProjectPlanVersionDto(
            version.Id, version.VersionNumber, version.IsApprovedBaseline, version.ChangeSummary, version.ChangeReason,
            version.TotalPlannedEffort, version.WorkItemCount, version.CreatedBy, names.GetValueOrDefault(actorId, "Owner"),
            version.CreatedAt, version.SnapshotJson);
    }

    public async Task<Result<IReadOnlyList<ProjectPlanVersionDto>>> ListPlanVersionsAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var rows = await db.ProjectPlanVersions.AsNoTracking()
            .Where(v => v.ProjectId == projectId)
            .OrderByDescending(v => v.VersionNumber)
            .Take(50)
            .ToListAsync(ct);

        var names = await LoadUserNamesAsync(rows.Select(r => (Guid?)r.CreatedBy), ct);
        return rows.Select(v => new ProjectPlanVersionDto(
            v.Id, v.VersionNumber, v.IsApprovedBaseline, v.ChangeSummary, v.ChangeReason,
            v.TotalPlannedEffort, v.WorkItemCount, v.CreatedBy, names.GetValueOrDefault(v.CreatedBy, "Member"),
            v.CreatedAt, v.SnapshotJson)).ToList();
    }

    // --- Milestones & Optional Sprints (Part 17) ---

    public async Task<Result<IReadOnlyList<MilestoneDto>>> ListMilestonesAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var milestones = await db.Milestones.AsNoTracking()
            .Where(m => m.ProjectId == projectId)
            .OrderBy(m => m.SortOrder).ThenBy(m => m.TargetDate).ThenBy(m => m.CreatedAt)
            .ToListAsync(ct);

        return await ProjectMilestonesAsync(projectId, milestones, ct);
    }

    public async Task<Result<MilestoneDto>> CreateMilestoneAsync(
        Guid projectId, Guid actorId, CreateMilestoneRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.MilestonesManage, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        if (request.OwnerUserId.HasValue && !await IsActiveProjectMemberAsync(projectId, request.OwnerUserId.Value, ct))
            return ApplicationError.Validation("VALIDATION_ERROR", "Milestone owner must be an active project member.");
        if (request.RelatedMilestoneIds is { Count: > 0 })
        {
            var relIds = request.RelatedMilestoneIds.Distinct().ToList();
            var ownedCount = await db.Milestones.AsNoTracking().CountAsync(m => m.ProjectId == projectId && relIds.Contains(m.Id), ct);
            if (ownedCount != relIds.Count)
                return ApplicationError.Validation("MILESTONE_NOT_FOUND", "All related milestones must belong to this project.");
        }

        var planId = await db.ProjectPlans.AsNoTracking().Where(p => p.ProjectId == projectId).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        Milestone ms;
        try
        {
            ms = Milestone.Create(
                projectId, planId, request.Title, request.Description, request.StartDate, request.TargetDate,
                request.OwnerUserId ?? actorId, SerializeJson(request.DeliveryCriteria ?? []),
                request.PlannedWeight, SerializeJson(request.RelatedMilestoneIds ?? []), request.SortOrder, clock.UtcNow);
        }
        catch (ArgumentException ex) { return ApplicationError.Validation("VALIDATION_ERROR", ex.Message); }

        db.Milestones.Add(ms);
        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.MilestoneCreated, "milestone", ms.Id, "succeeded",
            new { ms.Title, ms.StartDate, ms.TargetDate }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.MilestoneCreated, "milestone", ms.Title, ActivityStatus.Succeeded, correlationId, null, ct);
        await db.SaveChangesAsync(ct);

        return (await ProjectMilestonesAsync(projectId, [ms], ct)).Single();
    }

    public async Task<Result<MilestoneDto>> UpdateMilestoneAsync(
        Guid projectId, Guid actorId, Guid milestoneId, UpdateMilestoneRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.MilestonesManage, "MILESTONE_NOT_FOUND", ct);
        if (err is not null) return err;

        var ms = await db.Milestones.FirstOrDefaultAsync(m => m.Id == milestoneId && m.ProjectId == projectId, ct);
        if (ms is null) return ApplicationError.NotFound("MILESTONE_NOT_FOUND", "Milestone was not found.");
        if (ms.Version != request.ExpectedVersion)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Milestone was modified concurrently. Reload and retry.");
        if (request.OwnerUserId.HasValue && !await IsActiveProjectMemberAsync(projectId, request.OwnerUserId.Value, ct))
            return ApplicationError.Validation("VALIDATION_ERROR", "Milestone owner must be an active project member.");
        if (request.RelatedMilestoneIds is { Count: > 0 })
        {
            var relIds = request.RelatedMilestoneIds.Distinct().ToList();
            var ownedCount = await db.Milestones.AsNoTracking().CountAsync(m => m.ProjectId == projectId && relIds.Contains(m.Id), ct);
            if (ownedCount != relIds.Count)
                return ApplicationError.Validation("MILESTONE_NOT_FOUND", "All related milestones must belong to this project.");
        }

        MilestoneStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(request.Status) && Enum.TryParse<MilestoneStatus>(request.Status.Replace("_", ""), true, out var st))
            parsedStatus = st;

        try
        {
            ms.Update(
                request.Title, request.Description, request.StartDate, request.TargetDate, request.OwnerUserId, parsedStatus,
                request.DeliveryCriteria is not null ? SerializeJson(request.DeliveryCriteria) : null,
                request.PlannedWeight,
                request.RelatedMilestoneIds is not null ? SerializeJson(request.RelatedMilestoneIds) : null,
                request.SortOrder, request.ExpectedVersion, clock.UtcNow);
        }
        catch (ArgumentException ex) { return ApplicationError.Validation("VALIDATION_ERROR", ex.Message); }

        await audit.WriteAuditAsync(actorId, projectId, "milestone.updated", "milestone", ms.Id, "succeeded",
            new { ms.Title, ms.StartDate, ms.TargetDate, request.ChangeReason }, ct);
        await db.SaveChangesAsync(ct);

        return (await ProjectMilestonesAsync(projectId, [ms], ct)).Single();
    }

    public async Task<Result<MilestoneDto>> AcceptMilestoneAsync(
        Guid projectId, Guid actorId, Guid milestoneId, MilestoneActionRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAccept, "MILESTONE_NOT_FOUND", ct);
        if (err is not null) return err;

        var ms = await db.Milestones.FirstOrDefaultAsync(m => m.Id == milestoneId && m.ProjectId == projectId, ct);
        if (ms is null) return ApplicationError.NotFound("MILESTONE_NOT_FOUND", "Milestone was not found.");

        var openItems = await db.WorkItems.AsNoTracking()
            .Where(w => w.ProjectId == projectId && w.MilestoneId == ms.Id && w.Status != WorkItemStatus.Done && w.Status != WorkItemStatus.Cancelled)
            .Select(w => w.Key)
            .ToListAsync(ct);

        if (openItems.Count > 0)
            return ApplicationError.Conflict("MILESTONE_ACCEPTANCE_BLOCKED", $"Cannot accept milestone while {openItems.Count} work item(s) remain unaccepted: {string.Join(", ", openItems.Take(5))}.");

        var now = clock.UtcNow;
        ms.Accept(actorId, request.Notes, now);
        db.MilestoneAcceptanceRecords.Add(MilestoneAcceptanceRecord.Create(
            ms.Id, projectId, AcceptanceAction.Accepted, actorId, SerializeJson(new { verifiedZeroOpenItems = true }), request.Notes, now));

        var activeMembers = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.Status == MembershipStatus.Active && m.UserId != actorId)
            .Select(m => m.UserId)
            .ToListAsync(ct);
        var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
        var msTarget = new CanonicalNotificationCatalog.NotificationTargetDto("milestone", orgId, projectId, ms.Id.ToString(), Tab: "milestones");
        var notified = new List<Guid>();
        foreach (var memberId in activeMembers)
        {
            if (await SendAuthorizedNotificationAsync(
                memberId, projectId, "milestone_accepted",
                $"Milestone accepted: {ms.Title}",
                request.Notes ?? "All milestone work items and delivery criteria have been accepted.",
                CanonicalNotificationCatalog.BuildCanonicalLink(msTarget) ?? $"/projects/{projectId}/planning?milestone={ms.Id}",
                $"ms_accepted:{ms.Id:N}:{memberId:N}",
                actorId,
                new Dictionary<string, string> { ["milestone"] = ms.Title },
                msTarget,
                ct: ct))
            {
                notified.Add(memberId);
            }
        }

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.MilestoneAccepted, "milestone", ms.Id, "succeeded", new { ms.Title, request.Notes }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.MilestoneAccepted, "milestone", ms.Title, ActivityStatus.Succeeded, correlationId, null, ct);
        await db.SaveChangesAsync(ct);

        foreach (var memberId in notified)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: memberId, ct: ct);

        return (await ProjectMilestonesAsync(projectId, [ms], ct)).Single();
    }

    public async Task<Result<MilestoneDto>> CancelMilestoneAsync(
        Guid projectId, Guid actorId, Guid milestoneId, MilestoneActionRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.MilestonesManage, "MILESTONE_NOT_FOUND", ct);
        if (err is not null) return err;
        if (string.IsNullOrWhiteSpace(request.Reason))
            return ApplicationError.Validation("VALIDATION_ERROR", "A cancellation reason is required.");

        var ms = await db.Milestones.FirstOrDefaultAsync(m => m.Id == milestoneId && m.ProjectId == projectId, ct);
        if (ms is null) return ApplicationError.NotFound("MILESTONE_NOT_FOUND", "Milestone was not found.");

        var now = clock.UtcNow;
        ms.Cancel(request.Reason, now);
        db.MilestoneAcceptanceRecords.Add(MilestoneAcceptanceRecord.Create(ms.Id, projectId, AcceptanceAction.Cancelled, actorId, "{}", request.Reason, now));
        await db.SaveChangesAsync(ct);

        return (await ProjectMilestonesAsync(projectId, [ms], ct)).Single();
    }

    public async Task<Result<MilestoneDto>> ReopenMilestoneAsync(
        Guid projectId, Guid actorId, Guid milestoneId, MilestoneActionRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.MilestonesManage, "MILESTONE_NOT_FOUND", ct);
        if (err is not null) return err;

        var ms = await db.Milestones.FirstOrDefaultAsync(m => m.Id == milestoneId && m.ProjectId == projectId, ct);
        if (ms is null) return ApplicationError.NotFound("MILESTONE_NOT_FOUND", "Milestone was not found.");

        var now = clock.UtcNow;
        ms.Reopen(now);
        db.MilestoneAcceptanceRecords.Add(MilestoneAcceptanceRecord.Create(ms.Id, projectId, AcceptanceAction.Reopened, actorId, "{}", request.Notes ?? request.Reason, now));
        await db.SaveChangesAsync(ct);

        return (await ProjectMilestonesAsync(projectId, [ms], ct)).Single();
    }

    public async Task<Result<IReadOnlyList<SprintDto>>> ListSprintsAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var sprints = await db.Sprints.AsNoTracking().Where(s => s.ProjectId == projectId).OrderBy(s => s.StartDate).ThenBy(s => s.CreatedAt).ToListAsync(ct);
        var items = await db.WorkItems.AsNoTracking().Where(w => w.ProjectId == projectId && w.SprintId != null && w.Status != WorkItemStatus.Cancelled).ToListAsync(ct);

        return sprints.Select(s =>
        {
            var si = items.Where(w => w.SprintId == s.Id).ToList();
            return new SprintDto(
                s.Id, s.ProjectId, s.MilestoneId, s.Name, s.Goal, s.StartDate, s.EndDate,
                s.Status.ToString().ToLowerInvariant(), s.CapacityEffort, si.Count,
                si.Sum(w => w.EstimatedEffort ?? 0m),
                si.Where(w => w.Status == WorkItemStatus.Done).Sum(w => w.EstimatedEffort ?? 0m),
                s.Version);
        }).ToList();
    }

    public async Task<Result<SprintDto>> CreateSprintAsync(Guid projectId, Guid actorId, CreateSprintRequestDto request, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.MilestonesManage, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;
        if (request.MilestoneId.HasValue && !await db.Milestones.AsNoTracking().AnyAsync(m => m.Id == request.MilestoneId.Value && m.ProjectId == projectId, ct))
            return ApplicationError.Validation("MILESTONE_NOT_FOUND", "Specified milestone does not belong to this project.");

        Sprint sprint;
        try { sprint = Sprint.Create(projectId, request.MilestoneId, request.Name, request.Goal, request.StartDate, request.EndDate, request.CapacityEffort, clock.UtcNow); }
        catch (ArgumentException ex) { return ApplicationError.Validation("VALIDATION_ERROR", ex.Message); }

        db.Sprints.Add(sprint);
        await db.SaveChangesAsync(ct);
        return new SprintDto(sprint.Id, sprint.ProjectId, sprint.MilestoneId, sprint.Name, sprint.Goal, sprint.StartDate, sprint.EndDate, sprint.Status.ToString().ToLowerInvariant(), sprint.CapacityEffort, 0, 0m, 0m, sprint.Version);
    }

    public async Task<Result<SprintDto>> UpdateSprintAsync(Guid projectId, Guid actorId, Guid sprintId, UpdateSprintRequestDto request, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.MilestonesManage, "SPRINT_NOT_FOUND", ct);
        if (err is not null) return err;

        var sprint = await db.Sprints.FirstOrDefaultAsync(s => s.Id == sprintId && s.ProjectId == projectId, ct);
        if (sprint is null) return ApplicationError.NotFound("SPRINT_NOT_FOUND", "Sprint was not found.");
        if (sprint.Version != request.ExpectedVersion)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Sprint was modified concurrently.");
        if (request.MilestoneId.HasValue && !await db.Milestones.AsNoTracking().AnyAsync(m => m.Id == request.MilestoneId.Value && m.ProjectId == projectId, ct))
            return ApplicationError.Validation("MILESTONE_NOT_FOUND", "Specified milestone does not belong to this project.");
        if (!Enum.TryParse<SprintStatus>(request.Status, true, out var status))
            return ApplicationError.Validation("VALIDATION_ERROR", "Invalid sprint status.");

        try { sprint.Update(request.Name, request.Goal, request.MilestoneId, request.StartDate, request.EndDate, status, request.CapacityEffort, request.ExpectedVersion, clock.UtcNow); }
        catch (ArgumentException ex) { return ApplicationError.Validation("VALIDATION_ERROR", ex.Message); }

        await db.SaveChangesAsync(ct);
        var si = await db.WorkItems.AsNoTracking().Where(w => w.ProjectId == projectId && w.SprintId == sprint.Id && w.Status != WorkItemStatus.Cancelled).ToListAsync(ct);
        return new SprintDto(sprint.Id, sprint.ProjectId, sprint.MilestoneId, sprint.Name, sprint.Goal, sprint.StartDate, sprint.EndDate, sprint.Status.ToString().ToLowerInvariant(), sprint.CapacityEffort, si.Count, si.Sum(w => w.EstimatedEffort ?? 0m), si.Where(w => w.Status == WorkItemStatus.Done).Sum(w => w.EstimatedEffort ?? 0m), sprint.Version);
    }

    // --- Progress & Historical Snapshots (Parts 18 & 19) ---

    public async Task<Result<ProjectProgressCalculator.ProjectProgressDto>> GetProjectProgressAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;
        return await ComputeProgressInternalAsync(projectId, ct);
    }

    public async Task<Result<IReadOnlyList<ProgressSnapshotPointDto>>> GetProgressHistoryAsync(Guid projectId, Guid actorId, int days, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var boundedDays = Math.Clamp(days, 7, 365);
        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var today = ProjectProgressCalculator.ResolveProjectDate(clock.UtcNow, policy.ProjectTimezone);
        var cutoff = today.AddDays(-boundedDays);

        // Return ONLY genuine persisted snapshots — never fabricate historical dates prior to recorded snapshots.
        var rows = await db.ProjectProgressSnapshots.AsNoTracking()
            .Where(s => s.ProjectId == projectId && s.SnapshotDate >= cutoff)
            .OrderBy(s => s.SnapshotDate)
            .Select(s => new ProgressSnapshotPointDto(
                s.SnapshotDate, s.EstimationMethod, s.TotalPlannedEffort, s.AcceptedEffort,
                s.InProgressEffort, s.InReviewEffort, s.AwaitingAcceptanceEffort, s.BlockedEffort,
                s.OverdueEffort, s.BaselinePlannedEffort, s.AddedScopeEffort, s.RemovedScopeEffort,
                s.ReopenedEffort, s.RemainingEffort, s.PlannedProgressPercent, s.OfficialProgressPercent, s.ScheduleVariancePercent))
            .ToListAsync(ct);

        return rows;
    }

    public async Task<Result<ProgressSnapshotPointDto>> CaptureProgressSnapshotAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var snap = await UpsertTodayProgressSnapshotInternalAsync(projectId, ct);
        return new ProgressSnapshotPointDto(
            snap.SnapshotDate, snap.EstimationMethod, snap.TotalPlannedEffort, snap.AcceptedEffort,
            snap.InProgressEffort, snap.InReviewEffort, snap.AwaitingAcceptanceEffort, snap.BlockedEffort,
            snap.OverdueEffort, snap.BaselinePlannedEffort, snap.AddedScopeEffort, snap.RemovedScopeEffort,
            snap.ReopenedEffort, snap.RemainingEffort, snap.PlannedProgressPercent, snap.OfficialProgressPercent, snap.ScheduleVariancePercent);
    }

    public async Task<ProjectProgressSnapshot> UpsertTodayProgressSnapshotInternalAsync(Guid projectId, CancellationToken ct)
    {
        var progress = await ComputeProgressInternalAsync(projectId, ct);
        var now = clock.UtcNow;
        var existing = await db.ProjectProgressSnapshots.FirstOrDefaultAsync(s => s.ProjectId == projectId && s.SnapshotDate == progress.AsOfDate, ct);
        var msJson = SerializeJson(progress.Milestones);

        if (existing is null)
        {
            existing = ProjectProgressSnapshot.Create(
                projectId, progress.AsOfDate, progress.ProjectTimezone, progress.EstimationMethod,
                progress.TotalCurrentPlannedEffort, progress.AcceptedPlannedEffort, progress.InProgressEffort,
                progress.ReviewPendingEffort, progress.AwaitingAcceptanceEffort, progress.BlockedEffort,
                progress.OverdueEffort, progress.BaselinePlannedEffort, progress.AddedScopeEffort,
                progress.RemovedScopeEffort, progress.ReopenedEffort, progress.RemainingEffort,
                progress.PlannedProgressPercent, progress.OfficialProgressPercent, progress.ScheduleVariancePercent,
                msJson, now);
            db.ProjectProgressSnapshots.Add(existing);
        }
        else
        {
            existing.Refresh(
                progress.EstimationMethod, progress.TotalCurrentPlannedEffort, progress.AcceptedPlannedEffort,
                progress.InProgressEffort, progress.ReviewPendingEffort, progress.AwaitingAcceptanceEffort,
                progress.BlockedEffort, progress.OverdueEffort, progress.BaselinePlannedEffort,
                progress.AddedScopeEffort, progress.RemovedScopeEffort, progress.ReopenedEffort,
                progress.RemainingEffort, progress.PlannedProgressPercent, progress.OfficialProgressPercent,
                progress.ScheduleVariancePercent, msJson, now);
        }

        await db.SaveChangesAsync(ct);
        return existing;
    }

    // --- Team Workload & My Work (Part 23) ---

    public async Task<Result<TeamWorkloadDto>> GetTeamWorkloadAsync(
        Guid projectId,
        Guid actorId,
        string? windowMode,
        Guid? windowTargetId,
        DateOnly? windowStartDate,
        DateOnly? windowEndDate,
        CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkloadRead, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        return await BuildTeamWorkloadInternalAsync(projectId, windowMode ?? "default_week", windowTargetId, windowStartDate, windowEndDate, ct);
    }

    private async Task<TeamWorkloadDto> BuildTeamWorkloadInternalAsync(
        Guid projectId,
        string windowMode,
        Guid? windowTargetId,
        DateOnly? customStart,
        DateOnly? customEnd,
        CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().FirstAsync(p => p.Id == projectId, ct);
        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var plan = await db.ProjectPlans.AsNoTracking().FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        var tz = CanonicalDeadlinePolicy.ResolveProjectTimezone(plan, policy);
        var today = CanonicalDeadlinePolicy.ResolveProjectDate(clock.UtcNow, tz);

        var normMode = (windowMode ?? "default_week").Trim().ToLowerInvariant();
        DateOnly? winStart = null;
        DateOnly? winEnd = null;
        Guid? resolvedTargetId = windowTargetId;
        string? targetName = null;
        Guid? filterSprintId = null;
        Guid? filterMilestoneId = null;

        if (normMode == "current_sprint")
        {
            var sp = await db.Sprints.AsNoTracking()
                .Where(s => s.ProjectId == projectId && s.Status == SprintStatus.Active)
                .OrderBy(s => s.StartDate)
                .FirstOrDefaultAsync(ct)
                ?? await db.Sprints.AsNoTracking()
                    .Where(s => s.ProjectId == projectId && s.Status == SprintStatus.Planned)
                    .OrderBy(s => s.StartDate)
                    .FirstOrDefaultAsync(ct);
            if (sp is not null)
            {
                filterSprintId = sp.Id;
                resolvedTargetId = sp.Id;
                targetName = sp.Name;
                winStart = sp.StartDate;
                winEnd = sp.EndDate;
            }
        }
        else if (normMode == "next_sprint")
        {
            var sp = await db.Sprints.AsNoTracking()
                .Where(s => s.ProjectId == projectId && s.Status == SprintStatus.Planned)
                .OrderBy(s => s.StartDate)
                .FirstOrDefaultAsync(ct);
            if (sp is not null)
            {
                filterSprintId = sp.Id;
                resolvedTargetId = sp.Id;
                targetName = sp.Name;
                winStart = sp.StartDate;
                winEnd = sp.EndDate;
            }
        }
        else if (normMode == "milestone")
        {
            var ms = windowTargetId.HasValue
                ? await db.Milestones.AsNoTracking().FirstOrDefaultAsync(m => m.ProjectId == projectId && m.Id == windowTargetId.Value, ct)
                : await db.Milestones.AsNoTracking()
                    .Where(m => m.ProjectId == projectId && (m.Status == MilestoneStatus.Active || m.Status == MilestoneStatus.Planned))
                    .OrderBy(m => m.TargetDate == null).ThenBy(m => m.TargetDate)
                    .FirstOrDefaultAsync(ct);
            if (ms is not null)
            {
                filterMilestoneId = ms.Id;
                resolvedTargetId = ms.Id;
                targetName = ms.Title;
                winStart = ms.StartDate ?? today;
                winEnd = ms.TargetDate;
            }
        }
        else if (normMode == "custom" && customStart.HasValue && customEnd.HasValue && customEnd.Value >= customStart.Value)
        {
            winStart = customStart.Value;
            winEnd = customEnd.Value;
        }
        else
        {
            normMode = "default_week";
            winStart = today;
            winEnd = today.AddDays(6);
        }

        decimal windowWeeks = 1m;
        if (winStart.HasValue && winEnd.HasValue && winEnd.Value >= winStart.Value)
        {
            var days = (winEnd.Value.DayNumber - winStart.Value.DayNumber) + 1;
            windowWeeks = Math.Max(0.2m, Math.Round(days / 7m, 2));
        }

        // Join both ProjectMembers and OrganizationMembers so revoked org members are never shown.
        var members = await (
            from pm in db.ProjectMembers.AsNoTracking()
            join om in db.OrganizationMembers.AsNoTracking() on new { project.OrganizationId, pm.UserId } equals new { om.OrganizationId, om.UserId }
            where pm.ProjectId == projectId && pm.Status == MembershipStatus.Active && om.Status == MembershipStatus.Active
            select pm
        ).ToListAsync(ct);

        var names = await LoadUserNamesAsync(members.Select(m => (Guid?)m.UserId), ct);
        var capacities = await db.ProjectMemberCapacities.AsNoTracking()
            .Where(c => c.ProjectId == projectId)
            .ToDictionaryAsync(c => c.UserId, ct);

        var allItems = await db.WorkItems.AsNoTracking()
            .Where(w => w.ProjectId == projectId && w.Status != WorkItemStatus.Cancelled)
            .ToListAsync(ct);

        // Deduplicate parent aggregate items with active children (same rule as ProjectProgressCalculator).
        var parentIdsWithChildren = allItems
            .Where(w => w.ParentWorkItemId.HasValue)
            .Select(w => w.ParentWorkItemId!.Value)
            .ToHashSet();
        var deduplicatedParents = 0;
        var leafItems = new List<WorkItem>(allItems.Count);
        foreach (var wi in allItems)
        {
            if (parentIdsWithChildren.Contains(wi.Id))
            {
                deduplicatedParents++;
                continue;
            }
            leafItems.Add(wi);
        }

        // Scope items to the selected time window when sprint/milestone/custom is active.
        var scopedItems = leafItems.Where(w =>
        {
            if (filterSprintId.HasValue) return w.SprintId == filterSprintId.Value;
            if (filterMilestoneId.HasValue) return w.MilestoneId == filterMilestoneId.Value;
            if (normMode == "custom" && winStart.HasValue && winEnd.HasValue)
            {
                if (!w.StartDate.HasValue && !w.DueDate.HasValue) return w.Status != WorkItemStatus.Done;
                var s = w.StartDate ?? w.DueDate!.Value;
                var e = w.DueDate ?? w.StartDate!.Value;
                return s <= winEnd.Value && e >= winStart.Value;
            }
            return true;
        }).ToList();

        var pendingReviews = await (
            from rev in db.PullRequestReviewers.AsNoTracking()
            join pr in db.PullRequests.AsNoTracking() on rev.PullRequestId equals pr.Id
            where rev.ProjectId == projectId && pr.State == PullRequestState.Open && rev.Status == PullRequestReviewerStatus.Pending
            group rev by rev.UserId into g
            select new { UserId = g.Key, Count = g.Count() }
        ).ToDictionaryAsync(x => x.UserId, x => x.Count, ct);

        var unit = ProjectDeliveryPolicy.NormalizeEstimationUnit(policy.EstimationUnit);

        decimal WeightOf(WorkItem w)
        {
            if (unit == "count") return 1m;
            if (w.EstimatedEffort is > 0 && string.Equals(w.EstimationUnit, unit, StringComparison.OrdinalIgnoreCase))
                return w.EstimatedEffort.Value;
            return 0m;
        }

        var memberRows = members.Select(m =>
        {
            var assigned = scopedItems.Where(w => w.PrimaryAssigneeUserId == m.UserId).ToList();
            capacities.TryGetValue(m.UserId, out var cap);

            var activeItems = assigned.Where(w => w.Status is WorkItemStatus.Backlog or WorkItemStatus.Ready or WorkItemStatus.InProgress or WorkItemStatus.ChangesRequested or WorkItemStatus.InReview or WorkItemStatus.AwaitingAcceptance).ToList();
            var activeEffort = activeItems.Sum(WeightOf);
            var completedEffort = assigned.Where(w => w.Status == WorkItemStatus.Done).Sum(WeightOf);
            var pendingReviewEffort = assigned.Where(w => w.Status is WorkItemStatus.InReview or WorkItemStatus.AwaitingAcceptance).Sum(WeightOf);
            var blockedEffort = assigned.Where(w => w.IsBlocked && w.Status != WorkItemStatus.Done).Sum(WeightOf);
            var unestimatedActive = unit == "count" ? 0 : activeItems.Count(w => WeightOf(w) <= 0m);

            var capacityConfigured = cap is not null;
            var availabilityPct = cap?.AvailabilityPercent ?? 100m;
            var availabilityStatus = cap?.AvailabilityStatus ?? "available";
            decimal? windowCapacity = null;
            decimal? remainingCap = null;
            decimal? utilizationPct = null;

            var capacityUnitMismatch = false;
            if (cap is not null)
            {
                var unitMatches = string.Equals(cap.Unit, unit, StringComparison.OrdinalIgnoreCase) || unit == "count";
                if (unitMatches)
                {
                    var effectiveWeekly = cap.WeeklyCapacityEffort * (Math.Clamp(availabilityPct, 0m, 100m) / 100m);
                    windowCapacity = Math.Round(effectiveWeekly * windowWeeks, 2);
                    remainingCap = Math.Round(windowCapacity.Value - activeEffort, 2);
                    if (windowCapacity.Value > 0m)
                        utilizationPct = Math.Round((activeEffort / windowCapacity.Value) * 100m, 1);
                }
                else
                {
                    capacityUnitMismatch = true;
                }
            }

            var capacityState = capacityUnitMismatch
                ? "unit_mismatch"
                : AssignmentRecommendationEngine.ClassifyCapacityState(capacityConfigured, windowCapacity, activeEffort);

            return new MemberWorkloadDto(
                m.UserId,
                names.GetValueOrDefault(m.UserId, "Member"),
                m.Role.ToString(),
                cap?.WeeklyCapacityEffort,
                cap?.Unit ?? unit,
                capacityConfigured,
                ActiveEffort: activeEffort,
                CompletedEffort: completedEffort,
                PendingReviewEffort: pendingReviewEffort,
                BlockedEffort: blockedEffort,
                ActiveItemCount: activeItems.Count,
                OverdueItemCount: activeItems.Count(w => w.DueDate.HasValue && w.DueDate.Value < today),
                PendingReviewRequestCount: pendingReviews.GetValueOrDefault(m.UserId, 0),
                CapacityState: capacityState,
                WindowCapacityEffort: windowCapacity,
                RemainingCapacityEffort: remainingCap,
                UtilizationPercent: utilizationPct,
                Skills: cap is not null ? DeserializeStringList(cap.SkillsJson) : [],
                AvailabilityStatus: availabilityStatus,
                AvailabilityPercent: availabilityPct,
                Version: cap?.Version ?? 1,
                UnestimatedActiveCount: unestimatedActive);
        }).OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

        var configuredCount = memberRows.Count(r => r.CapacityConfigured);
        var disclosure = configuredCount == 0
            ? $"Window '{normMode}' ({windowWeeks:0.##}w): team member capacities are not configured yet. Showing assigned {unit} effort only ({deduplicatedParents} parent container(s) deduplicated)."
            : $"Window '{normMode}' ({windowWeeks:0.##}w): {configuredCount} of {memberRows.Count} active member(s) have configured capacity ({deduplicatedParents} parent container(s) deduplicated). Workload is planning capacity only, never developer performance scoring.";

        return new TeamWorkloadDto(
            projectId,
            unit,
            disclosure,
            memberRows,
            normMode,
            winStart,
            winEnd,
            windowWeeks,
            resolvedTargetId,
            targetName,
            deduplicatedParents);
    }

    public async Task<Result<MemberWorkloadDto>> SetMemberCapacityAsync(
        Guid projectId, Guid actorId, Guid targetUserId, SetMemberCapacityRequestDto request, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;
        if (!await IsActiveProjectMemberAsync(projectId, targetUserId, ct))
            return ApplicationError.NotFound("MEMBERSHIP_NOT_FOUND", "Target user is not an active project member.");

        var skillsJson = request.Skills is not null
            ? SerializeJson(request.Skills.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList())
            : null;

        var existing = await db.ProjectMemberCapacities.FirstOrDefaultAsync(c => c.ProjectId == projectId && c.UserId == targetUserId, ct);
        if (existing is null)
        {
            db.ProjectMemberCapacities.Add(ProjectMemberCapacity.Create(
                projectId,
                targetUserId,
                request.WeeklyCapacityEffort,
                request.Unit,
                actorId,
                clock.UtcNow,
                skillsJson,
                request.AvailabilityStatus,
                request.AvailabilityPercent));
        }
        else
        {
            try
            {
                existing.Update(
                    request.WeeklyCapacityEffort,
                    request.Unit,
                    actorId,
                    clock.UtcNow,
                    skillsJson,
                    request.AvailabilityStatus,
                    request.AvailabilityPercent,
                    request.ExpectedVersion);
            }
            catch (InvalidOperationException)
            {
                return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Member capacity was updated concurrently. Reload and retry.");
            }
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Member capacity was updated concurrently. Reload and retry.");
        }

        // Compute directly via internal helper so callers with PlansManage (but not WorkloadRead) never get 403!
        var workload = await BuildTeamWorkloadInternalAsync(projectId, "default_week", null, null, null, ct);
        var updatedRow = workload.Members.FirstOrDefault(m => m.UserId == targetUserId);
        return updatedRow is not null
            ? updatedRow
            : ApplicationError.NotFound("MEMBERSHIP_NOT_FOUND", "Target user is not an active project member.");
    }

    public async Task<Result<MyWorkSummaryDto>> GetMyWorkAsync(
        Guid actorId,
        Guid? projectId,
        string? status,
        string? priority,
        string? deadlineBucket,
        string? search,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var safePage = Math.Max(1, page);
        var safePageSize = Math.Clamp(pageSize, 1, 100);

        var membershipsQuery = from pm in db.ProjectMembers.AsNoTracking()
                               join p in db.Projects.AsNoTracking() on pm.ProjectId equals p.Id
                               join om in db.OrganizationMembers.AsNoTracking() on new { p.OrganizationId, pm.UserId } equals new { om.OrganizationId, om.UserId }
                               where pm.UserId == actorId && pm.Status == MembershipStatus.Active &&
                                     om.Status == MembershipStatus.Active && p.DeletedAt == null && p.Status == ProjectStatus.Active
                               select new { p.Id, p.Name, p.OrganizationId };

        if (projectId.HasValue)
            membershipsQuery = membershipsQuery.Where(x => x.Id == projectId.Value);

        var accessibleProjects = await membershipsQuery.ToListAsync(ct);
        var projIds = accessibleProjects.Select(p => p.Id).ToList();
        var projMap = accessibleProjects.ToDictionary(p => p.Id);

        if (projIds.Count == 0)
            return new MyWorkSummaryDto([], [], [], [], [], [], [], new MyWorkCountsDto(0, 0, 0, 0, 0, 0, 0), [], safePage, safePageSize);

        // Load per-project timezone & canonical due-soon window policy.
        var plans = await db.ProjectPlans.AsNoTracking().Where(p => projIds.Contains(p.ProjectId)).ToDictionaryAsync(p => p.ProjectId, ct);
        var policies = await db.ProjectDeliveryPolicies.AsNoTracking().Where(p => projIds.Contains(p.ProjectId)).ToDictionaryAsync(p => p.ProjectId, ct);

        // Include work items where actor is primary assignee, reviewer, acceptance owner, OR collaborator.
        var collaboratedItemIds = await db.WorkItemCollaborators.AsNoTracking()
            .Where(c => c.UserId == actorId)
            .Select(c => c.WorkItemId)
            .ToListAsync(ct);
        var collabSet = collaboratedItemIds.ToHashSet();

        var workQuery = db.WorkItems.AsNoTracking()
            .Where(w => projIds.Contains(w.ProjectId)
                && w.Status != WorkItemStatus.Done
                && w.Status != WorkItemStatus.Cancelled
                && (w.PrimaryAssigneeUserId == actorId
                    || w.ReviewerUserId == actorId
                    || w.AcceptanceOwnerUserId == actorId
                    || collaboratedItemIds.Contains(w.Id)));

        if (!string.IsNullOrWhiteSpace(status))
        {
            try
            {
                var parsedStatus = WorkItem.ParseStatus(status);
                workQuery = workQuery.Where(w => w.Status == parsedStatus);
            }
            catch (ArgumentException) { }
        }
        if (!string.IsNullOrWhiteSpace(priority))
        {
            var normPrio = WorkItem.NormalizePriority(priority);
            workQuery = workQuery.Where(w => w.Priority == normPrio);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            workQuery = workQuery.Where(w => w.Key.ToLower().Contains(term) || w.Title.ToLower().Contains(term));
        }

        // Load lightweight classification projection first so totals across all buckets are exact (zero silent Take(200) truncation!).
        var candidateMeta = await workQuery
            .OrderBy(w => w.DueDate == null)
            .ThenBy(w => w.DueDate)
            .ThenByDescending(w => w.UpdatedAt)
            .Select(w => new
            {
                w.Id,
                w.ProjectId,
                w.Status,
                w.DueDate,
                w.IsBlocked,
                w.BlockedReason,
                w.PrimaryAssigneeUserId,
                w.ReviewerUserId,
                w.AcceptanceOwnerUserId
            })
            .ToListAsync(ct);

        var assignedIds = new List<Guid>();
        var dueSoonIds = new List<Guid>();
        var overdueIds = new List<Guid>();
        var blockedIds = new List<Guid>();
        var actionReqEntries = new List<(Guid WorkItemId, string Reason, string ReasonKey)>();
        var deadlineByItemId = new Dictionary<Guid, CanonicalDeadlinePolicy.DeadlineClassification>(candidateMeta.Count);

        foreach (var wi in candidateMeta)
        {
            plans.TryGetValue(wi.ProjectId, out var plan);
            policies.TryGetValue(wi.ProjectId, out var policy);
            var tz = CanonicalDeadlinePolicy.ResolveProjectTimezone(plan, policy);
            var winDays = CanonicalDeadlinePolicy.ResolveDueSoonWindowDays(policy);
            var projToday = CanonicalDeadlinePolicy.ResolveProjectDate(clock.UtcNow, tz);
            var dl = CanonicalDeadlinePolicy.ClassifyWorkItem(wi.Status, wi.DueDate, projToday, tz, winDays);
            deadlineByItemId[wi.Id] = dl;

            if (!string.IsNullOrWhiteSpace(deadlineBucket) && !string.Equals(dl.Bucket, deadlineBucket.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;

            var isAssignedOrCollab = wi.PrimaryAssigneeUserId == actorId || collabSet.Contains(wi.Id);
            if (isAssignedOrCollab)
            {
                assignedIds.Add(wi.Id);
                if (wi.IsBlocked) blockedIds.Add(wi.Id);
                if (dl.IsOverdue) overdueIds.Add(wi.Id);
                else if (dl.IsDueSoon) dueSoonIds.Add(wi.Id);
                if (wi.Status == WorkItemStatus.ChangesRequested && wi.PrimaryAssigneeUserId == actorId)
                    actionReqEntries.Add((wi.Id, "Changes requested", "myWork.reason.changesRequested"));
            }
            if (wi.AcceptanceOwnerUserId == actorId && wi.Status == WorkItemStatus.AwaitingAcceptance && wi.PrimaryAssigneeUserId != actorId)
                actionReqEntries.Add((wi.Id, "Awaiting your acceptance", "myWork.reason.awaitingAcceptance"));
            if (wi.ReviewerUserId == actorId && wi.Status == WorkItemStatus.InReview && wi.PrimaryAssigneeUserId != actorId)
                actionReqEntries.Add((wi.Id, "Awaiting your review", "myWork.reason.awaitingReview"));
        }

        // Paginate each bucket cleanly with exact total counts.
        var skip = (safePage - 1) * safePageSize;
        var pageAssignedIds = assignedIds.Skip(skip).Take(safePageSize).ToList();
        var pageDueSoonIds = dueSoonIds.Skip(skip).Take(safePageSize).ToList();
        var pageOverdueIds = overdueIds.Skip(skip).Take(safePageSize).ToList();
        var pageBlockedIds = blockedIds.Skip(skip).Take(safePageSize).ToList();
        var pageActionReq = actionReqEntries.Skip(skip).Take(safePageSize).ToList();

        var idsToHydrate = pageAssignedIds
            .Concat(pageDueSoonIds)
            .Concat(pageOverdueIds)
            .Concat(pageBlockedIds)
            .Concat(pageActionReq.Select(x => x.WorkItemId))
            .Distinct()
            .ToList();

        var hydratedItems = idsToHydrate.Count == 0
            ? new Dictionary<Guid, WorkItem>()
            : await db.WorkItems.AsNoTracking().Where(w => idsToHydrate.Contains(w.Id)).ToDictionaryAsync(w => w.Id, ct);

        var summariesById = new Dictionary<Guid, WorkItemSummaryDto>();
        foreach (var grp in hydratedItems.Values.GroupBy(w => w.ProjectId))
        {
            var dtos = await ProjectWorkItemSummariesAsync(grp.Key, grp.ToList(), ct);
            foreach (var d in dtos) summariesById[d.Id] = d;
        }

        MyWorkItemEntryDto? BuildEntry(Guid id, string reason, string reasonKey)
        {
            if (!hydratedItems.TryGetValue(id, out var wi) || !summariesById.TryGetValue(id, out var dto) || !projMap.TryGetValue(wi.ProjectId, out var p))
                return null;
            var dl = deadlineByItemId[id];
            var isCollab = wi.PrimaryAssigneeUserId != actorId && collabSet.Contains(id);
            return new MyWorkItemEntryDto(
                p.Id, p.Name, p.OrganizationId, dto, reason, reasonKey, dl.Bucket, dl.DaysUntilDue, dl.ProjectTimezone, isCollab);
        }

        var assigned = pageAssignedIds.Select(id => BuildEntry(id, collabSet.Contains(id) && hydratedItems.GetValueOrDefault(id)?.PrimaryAssigneeUserId != actorId ? "Collaborator" : "Assigned", collabSet.Contains(id) && hydratedItems.GetValueOrDefault(id)?.PrimaryAssigneeUserId != actorId ? "myWork.reason.collaborator" : "myWork.reason.assigned")).Where(x => x is not null).Select(x => x!).ToList();
        var dueSoon = pageDueSoonIds.Select(id =>
        {
            var b = deadlineByItemId[id].Bucket;
            var rk = b == CanonicalDeadlinePolicy.BucketDueToday ? "myWork.reason.dueToday" : b == CanonicalDeadlinePolicy.BucketDueTomorrow ? "myWork.reason.dueTomorrow" : "myWork.reason.dueSoon";
            return BuildEntry(id, b, rk);
        }).Where(x => x is not null).Select(x => x!).ToList();
        var overdue = pageOverdueIds.Select(id => BuildEntry(id, "Overdue", "myWork.reason.overdue")).Where(x => x is not null).Select(x => x!).ToList();
        var blocked = pageBlockedIds.Select(id => BuildEntry(id, hydratedItems.GetValueOrDefault(id)?.BlockedReason ?? "Blocked", "myWork.reason.blocked")).Where(x => x is not null).Select(x => x!).ToList();
        var actionReq = pageActionReq.Select(x => BuildEntry(x.WorkItemId, x.Reason, x.ReasonKey)).Where(x => x is not null).Select(x => x!).ToList();

        // Paged PR reviews with exact total count.
        var reviewBaseQuery =
            from rev in db.PullRequestReviewers.AsNoTracking()
            join pr in db.PullRequests.AsNoTracking() on rev.PullRequestId equals pr.Id
            where projIds.Contains(pr.ProjectId) && rev.UserId == actorId && pr.State == PullRequestState.Open && rev.Status == PullRequestReviewerStatus.Pending
            orderby pr.UpdatedAt descending
            select new { pr, Status = rev.Status };

        var reviewsTotal = await reviewBaseQuery.CountAsync(ct);
        var pendingReviewRows = await reviewBaseQuery.Skip(skip).Take(safePageSize).ToListAsync(ct);

        var requestedReviews = new List<MyWorkReviewEntryDto>();
        foreach (var grp in pendingReviewRows.GroupBy(x => x.pr.ProjectId))
        {
            var prDtos = (await ProjectPullRequestSummariesAsync(grp.Key, grp.Select(x => x.pr).ToList(), ct)).ToDictionary(x => x.Id);
            var p = projMap[grp.Key];
            foreach (var row in grp)
            {
                if (prDtos.TryGetValue(row.pr.Id, out var prDto))
                    requestedReviews.Add(new(p.Id, p.Name, p.OrganizationId, prDto, PullRequestReviewer.ToApiStatus(row.Status)));
            }
        }

        // Native PostgreSQL JSONB containment (`@>`) for mentions with exact total count + pagination.
        int mentionsTotal;
        List<Guid> mentionedThreadIds;
        if (db.Database.IsNpgsql())
        {
            var actorJsonArray = $"[\"{actorId:D}\"]";
            var mentionQuery = (
                from c in db.ReviewThreadComments.AsNoTracking()
                join t in db.ReviewThreads.AsNoTracking() on c.ThreadId equals t.Id
                where !c.IsDeleted
                    && t.Status == ReviewThreadStatus.Open
                    && projIds.Contains(t.ProjectId)
                    && c.MentionedUserIdsJson != null
                    && EF.Functions.JsonContains(c.MentionedUserIdsJson, actorJsonArray)
                select t.Id
            ).Distinct();

            mentionsTotal = await mentionQuery.CountAsync(ct);
            mentionedThreadIds = await db.ReviewThreads.AsNoTracking()
                .Where(t => mentionQuery.Contains(t.Id))
                .OrderByDescending(t => t.UpdatedAt)
                .Skip(skip)
                .Take(safePageSize)
                .Select(t => t.Id)
                .ToListAsync(ct);
        }
        else
        {
            var openProjectComments = await (
                from c in db.ReviewThreadComments.AsNoTracking()
                join t in db.ReviewThreads.AsNoTracking() on c.ThreadId equals t.Id
                where !c.IsDeleted
                    && t.Status == ReviewThreadStatus.Open
                    && projIds.Contains(t.ProjectId)
                    && c.MentionedUserIdsJson != null
                    && c.MentionedUserIdsJson != "[]"
                orderby t.UpdatedAt descending
                select new { c.ThreadId, c.MentionedUserIdsJson }
            ).ToListAsync(ct);

            var allMentionIds = openProjectComments
                .Where(c => DeserializeGuidList(c.MentionedUserIdsJson).Contains(actorId))
                .Select(c => c.ThreadId)
                .Distinct()
                .ToList();
            mentionsTotal = allMentionIds.Count;
            mentionedThreadIds = allMentionIds.Skip(skip).Take(safePageSize).ToList();
        }

        var mentionedThreads = new List<ReviewThreadDto>();
        var mentionEntries = new List<MyWorkMentionEntryDto>();
        if (mentionedThreadIds.Count > 0)
        {
            var rawThreads = await db.ReviewThreads.AsNoTracking()
                .Where(t => mentionedThreadIds.Contains(t.Id) && projIds.Contains(t.ProjectId) && t.Status == ReviewThreadStatus.Open)
                .OrderByDescending(t => t.UpdatedAt)
                .ToListAsync(ct);
            var rawById = rawThreads.ToDictionary(t => t.Id);
            foreach (var grp in rawThreads.GroupBy(t => t.ProjectId))
            {
                var p = projMap[grp.Key];
                var projected = await ProjectThreadDtosAsync(grp.Key, grp.ToList(), ct);
                mentionedThreads.AddRange(projected);
                foreach (var dto in projected)
                {
                    var rt = rawById[dto.Id];
                    mentionEntries.Add(new MyWorkMentionEntryDto(
                        p.Id,
                        p.Name,
                        p.OrganizationId,
                        dto,
                        BuildThreadNotificationTarget(p.OrganizationId, p.Id, rt)));
                }
            }
        }

        var counts = new MyWorkCountsDto(
            AssignedTotal: assignedIds.Count,
            DueSoonTotal: dueSoonIds.Count,
            OverdueTotal: overdueIds.Count,
            BlockedTotal: blockedIds.Count,
            ActionRequiredTotal: actionReqEntries.Count,
            RequestedReviewsTotal: reviewsTotal,
            MentionedDiscussionsTotal: mentionsTotal);

        return new MyWorkSummaryDto(
            assigned,
            dueSoon,
            overdue,
            blocked,
            actionReq,
            requestedReviews,
            mentionedThreads,
            counts,
            mentionEntries,
            safePage,
            safePageSize,
            HasMoreAssigned: (skip + assigned.Count) < assignedIds.Count,
            HasMoreReviews: (skip + requestedReviews.Count) < reviewsTotal,
            HasMoreMentions: (skip + mentionEntries.Count) < mentionsTotal);
    }

    // --- Delivery Policy & Delegations (Part 27) ---

    public async Task<Result<ProjectDeliveryPolicyDto>> GetDeliveryPolicyAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        return MapPolicy(policy);
    }

    public async Task<Result<ProjectDeliveryPolicyDto>> UpdateDeliveryPolicyAsync(
        Guid projectId, Guid actorId, UpdateProjectDeliveryPolicyRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.SettingsUpdate, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        if (policy.Version != request.ExpectedVersion)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Delivery policy was updated concurrently.");

        policy.Update(
            request.RequiredApprovals,
            SerializeJson(request.RequiredReviewerRoles),
            request.PreventSelfApproval,
            request.RequireResolvedDiscussions,
            request.RequireAnalysisChecks,
            request.BlockOnCriticalFindings,
            request.RequireTargetBranchProtection,
            request.InvalidateApprovalsOnPush,
            SerializeJson(request.AutoAnalyzeBranches),
            request.AutoAnalyzePullRequests,
            request.DefaultCodeAcceptancePolicyJson,
            request.DefaultNonCodeAcceptancePolicyJson,
            request.ProjectTimezone,
            request.EstimationUnit,
            request.WorkItemKeyPrefix,
            request.ExpectedVersion,
            clock.UtcNow,
            request.AllowSingleMemberSelfAcceptance,
            request.DueSoonWindowDays);

        // Synchronize supported branch protection rules to Forgejo when hosted repo is Ready and policy requires protection.
        ProviderBranchProtectionStatus? protectionSync = null;
        if (policy.RequireTargetBranchProtection)
        {
            var repo = await db.GitRepositories.AsNoTracking()
                .FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
            if (repo is { Mode: RepositoryMode.InternalHosted, GitRepositoryStatus: GitRepositoryStatus.Ready } &&
                !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured)
            {
                try
                {
                    // Because GodForge creates PRs via the single managed service account token, Forgejo natively rejects
                    // self-approvals from that service account (HTTP 422). Therefore Forgejo enforces direct-push block +
                    // exclusive service-account merge whitelist (`merge_whitelist_usernames=[godforge-service]`), while
                    // GodForge's merge gateway enforces distinct multi-user RequiredApprovals, non-self-approval,
                    // unresolved threads, and deterministic static analysis gates before invoking conditional merge.
                    protectionSync = await hostedGit.SyncBranchProtectionPolicyAsync(
                        repo.HostedRepositoryId,
                        repo.DefaultBranch,
                        new ProviderBranchProtectionPolicy(
                            RequiredApprovals: 0,
                            DismissStaleApprovals: policy.InvalidateApprovalsOnPush,
                            BlockOnRejectedReviews: true,
                            BlockDirectPush: true,
                            RestrictMergeToServiceAccount: true),
                        ct);
                }
                catch (HostedGitException ex)
                {
                    return ApplicationError.Conflict(ex.Code, $"Unable to verify Forgejo branch protection synchronization on '{repo.DefaultBranch}': {ex.Code}.");
                }
                if (!protectionSync.Verified)
                {
                    return ApplicationError.Conflict("FORGEJO_RECONCILIATION_INCOMPLETE", protectionSync.Detail);
                }
            }
        }

        await audit.WriteAuditAsync(actorId, projectId, "project.delivery_policy_updated", "project_delivery_policy", policy.Id, "succeeded",
            new
            {
                policy.RequiredApprovals,
                policy.PreventSelfApproval,
                policy.RequireTargetBranchProtection,
                policy.InvalidateApprovalsOnPush,
                policy.ProjectTimezone,
                policy.EstimationUnit,
                policy.WorkItemKeyPrefix,
                providerProtectionVerified = protectionSync?.Verified,
                providerDirectPushBlocked = protectionSync?.DirectPushBlocked,
                providerMergeWhitelistEnforced = protectionSync?.MergeWhitelistEnforced,
                providerMergeWhitelistUsernames = protectionSync?.MergeWhitelistUsernames,
                providerApplyToAdmins = protectionSync?.ApplyToAdmins,
                providerAdminExceptionNote = protectionSync?.AdminExceptionNote,
                providerRequiredApprovals = protectionSync?.RequiredApprovals,
                gatewayRequiredApprovals = policy.RequiredApprovals
            }, ct);
        await db.SaveChangesAsync(ct);

        return MapPolicy(policy);
    }

    public async Task<Result<IReadOnlyList<ProjectMemberDelegationDto>>> ListDelegationsAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var rows = await db.ProjectMemberDelegations.AsNoTracking()
            .Where(d => d.ProjectId == projectId && d.RevokedAt == null)
            .OrderByDescending(d => d.GrantedAt)
            .ToListAsync(ct);
        var names = await LoadUserNamesAsync(rows.Select(r => (Guid?)r.UserId), ct);

        return rows.Select(d => new ProjectMemberDelegationDto(
            d.Id, d.UserId, names.GetValueOrDefault(d.UserId, "Member"), d.PermissionKey, d.GrantedBy, d.GrantedAt, d.IsActive)).ToList();
    }

    public async Task<Result<ProjectMemberDelegationDto>> GrantDelegationAsync(
        Guid projectId, Guid actorId, GrantDelegationRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireActiveProjectMemberAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        // Only ProjectOwner may grant explicit planning/acceptance delegations.
        var isOwner = await db.ProjectMembers.AsNoTracking().AnyAsync(
            m => m.ProjectId == projectId && m.UserId == actorId && m.Role == ProjectRole.ProjectOwner && m.Status == MembershipStatus.Active, ct);
        if (!isOwner)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Only the ProjectOwner may grant delegated planning or acceptance authority.");

        if (!DelegatablePermissions.Contains(request.PermissionKey))
            return ApplicationError.Validation("VALIDATION_ERROR", $"Permission '{request.PermissionKey}' cannot be delegated.");
        if (!await IsActiveProjectMemberAsync(projectId, request.UserId, ct))
            return ApplicationError.Validation("VALIDATION_ERROR", "Delegation target must be an active member of this project.");

        var existing = await db.ProjectMemberDelegations.FirstOrDefaultAsync(
            d => d.ProjectId == projectId && d.UserId == request.UserId && d.PermissionKey == request.PermissionKey && d.RevokedAt == null, ct);
        if (existing is null)
        {
            existing = ProjectMemberDelegation.Grant(projectId, request.UserId, request.PermissionKey, actorId, clock.UtcNow);
            db.ProjectMemberDelegations.Add(existing);
            await audit.WriteAuditAsync(actorId, projectId, "project.delegation_granted", "delegation", existing.Id, "succeeded",
                new { request.UserId, request.PermissionKey }, ct);
            await db.SaveChangesAsync(ct);
        }

        var names = await LoadUserNamesAsync([existing.UserId], ct);
        return new ProjectMemberDelegationDto(existing.Id, existing.UserId, names.GetValueOrDefault(existing.UserId, "Member"), existing.PermissionKey, existing.GrantedBy, existing.GrantedAt, existing.IsActive);
    }

    public async Task<Result> RevokeDelegationAsync(Guid projectId, Guid actorId, Guid delegationId, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireActiveProjectMemberAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var isOwner = await db.ProjectMembers.AsNoTracking().AnyAsync(
            m => m.ProjectId == projectId && m.UserId == actorId && m.Role == ProjectRole.ProjectOwner && m.Status == MembershipStatus.Active, ct);
        if (!isOwner)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Only the ProjectOwner may revoke delegations.");

        var existing = await db.ProjectMemberDelegations.FirstOrDefaultAsync(d => d.Id == delegationId && d.ProjectId == projectId, ct);
        if (existing is null) return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Delegation was not found.");

        existing.Revoke(actorId, clock.UtcNow);
        await audit.WriteAuditAsync(actorId, projectId, "project.delegation_revoked", "delegation", existing.Id, "succeeded",
            new { existing.UserId, existing.PermissionKey }, ct);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    // --- Owner Dashboard Summary (Part 20) & Membership Revocation Impact (Part 28) ---

    public async Task<OwnerDeliveryDashboardSummaryDto> BuildOwnerDeliveryDashboardSummaryAsync(Guid projectId, CancellationToken ct = default)
    {
        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var progress = await ComputeProgressInternalAsync(projectId, ct);
        var today = progress.AsOfDate;
        var dueSoonWindow = CanonicalDeadlinePolicy.ResolveDueSoonWindowDays(policy);
        var upcomingCutoff = today.AddDays(dueSoonWindow);

        var items = await db.WorkItems.AsNoTracking()
            .Where(w => w.ProjectId == projectId && w.Status != WorkItemStatus.Done && w.Status != WorkItemStatus.Cancelled)
            .ToListAsync(ct);

        var currentMs = progress.Milestones.FirstOrDefault(m => m.Status is "active" or "awaitingacceptance")
                        ?? progress.Milestones.FirstOrDefault(m => m.Status == "planned");

        var activeSprint = await db.Sprints.AsNoTracking()
            .Where(s => s.ProjectId == projectId && s.Status == SprintStatus.Active)
            .OrderBy(s => s.StartDate)
            .FirstOrDefaultAsync(ct);
        decimal? activeSprintPct = null;
        if (activeSprint is not null)
        {
            var sprintItems = await db.WorkItems.AsNoTracking()
                .Where(w => w.ProjectId == projectId && w.SprintId == activeSprint.Id && w.Status != WorkItemStatus.Cancelled)
                .Select(w => new { w.Status, w.EstimatedEffort })
                .ToListAsync(ct);
            if (sprintItems.Count > 0)
            {
                var spTotal = sprintItems.Sum(i => i.EstimatedEffort ?? 1m);
                var spDone = sprintItems.Where(i => i.Status == WorkItemStatus.Done).Sum(i => i.EstimatedEffort ?? 1m);
                if (spTotal > 0m)
                    activeSprintPct = Math.Clamp(Math.Round((spDone / spTotal) * 100m, 1), 0m, 100m);
            }
        }

        var openPrs = await db.PullRequests.AsNoTracking().CountAsync(p => p.ProjectId == projectId && p.State == PullRequestState.Open, ct);
        var mergedCutoff = clock.UtcNow.AddDays(-14);
        var recentlyMergedPrs = await db.PullRequests.AsNoTracking()
            .CountAsync(p => p.ProjectId == projectId && p.State == PullRequestState.Merged && p.MergedAt >= mergedCutoff, ct);

        var repoDefaultBranch = await db.GitRepositories.AsNoTracking()
            .Where(r => r.ProjectId == projectId && r.DeletedAt == null)
            .Select(r => r.DefaultBranch)
            .FirstOrDefaultAsync(ct) ?? "main";

        var branchUnresolvedFindings = await db.BranchFindingStates.AsNoTracking()
            .CountAsync(b => b.ProjectId == projectId && b.BranchName == repoDefaultBranch &&
                             (b.Status == BranchFindingStatus.Open || b.Status == BranchFindingStatus.InProgress || b.Status == BranchFindingStatus.Reopened), ct);

        var unresolvedCrit = await db.FindingStates.AsNoTracking()
            .CountAsync(f => f.ProjectId == projectId && f.Priority == "critical" &&
                             (f.Status == FindingWorkflowStatus.Open || f.Status == FindingWorkflowStatus.InProgress || f.Status == FindingWorkflowStatus.Reopened), ct);

        var risks = await ComputeProjectRisksInternalAsync(projectId, ct);

        return new OwnerDeliveryDashboardSummaryDto(
            ProgressState: progress.ProgressState,
            CurrentMilestoneTitle: currentMs?.Title,
            CurrentMilestoneId: currentMs?.MilestoneId,
            CurrentMilestoneTargetDate: currentMs?.TargetDate,
            OfficialProgressPercent: progress.OfficialProgressPercent,
            PlannedProgressPercent: progress.PlannedProgressPercent,
            ScheduleVariancePercent: progress.ScheduleVariancePercent,
            UpcomingDeadlineCount: items.Count(w => w.DueDate.HasValue && w.DueDate.Value >= today && w.DueDate.Value <= upcomingCutoff),
            OverdueWorkItemCount: items.Count(w => w.DueDate.HasValue && w.DueDate.Value < today),
            BlockedWorkItemCount: items.Count(w => w.IsBlocked),
            AwaitingReviewCount: items.Count(w => w.Status == WorkItemStatus.InReview),
            AwaitingAcceptanceCount: items.Count(w => w.Status == WorkItemStatus.AwaitingAcceptance),
            NeedsReassignmentCount: items.Count(w => w.NeedsReassignment),
            OpenPullRequestCount: openPrs,
            UnresolvedCriticalFindings: unresolvedCrit,
            ActiveTeamMembersWithWork: items.Where(w => w.PrimaryAssigneeUserId.HasValue).Select(w => w.PrimaryAssigneeUserId!.Value).Distinct().Count(),
            BaselinePlannedEffort: progress.BaselinePlannedEffort,
            CurrentPlannedEffort: progress.TotalCurrentPlannedEffort,
            AcceptedEffort: progress.AcceptedPlannedEffort,
            UnapprovedBacklogCount: progress.UnapprovedBacklogCount,
            RecentlyMergedPrCount: recentlyMergedPrs,
            BranchUnresolvedFindingCount: branchUnresolvedFindings,
            RemainingEffort: progress.RemainingEffort,
            BlockedEffort: progress.BlockedEffort,
            OverdueEffort: progress.OverdueEffort,
            AddedScopeEffort: progress.AddedScopeEffort,
            RemovedScopeEffort: progress.RemovedScopeEffort,
            ActiveSprintName: activeSprint?.Name,
            ActiveSprintProgressPercent: activeSprintPct,
            ExecutionBreakdown: progress.ExecutionBreakdown,
            Risks: risks);
    }

    public async Task HandleMemberAccessRevokedAsync(Guid projectId, Guid revokedUserId, string reason, CancellationToken ct = default)
    {
        var now = clock.UtcNow;

        // 1. Flag unfinished assigned work items for reassignment (never silently reassign!).
        var unfinishedWork = await db.WorkItems
            .Where(w => w.ProjectId == projectId && w.PrimaryAssigneeUserId == revokedUserId &&
                        w.Status != WorkItemStatus.Done && w.Status != WorkItemStatus.Cancelled)
            .ToListAsync(ct);
        foreach (var wi in unfinishedWork)
            wi.FlagNeedsReassignment(reason, now);

        // 2. Flag pending PR review requests for reassignment.
        var pendingReviews = await db.PullRequestReviewers
            .Where(r => r.ProjectId == projectId && r.UserId == revokedUserId && (r.Status == PullRequestReviewerStatus.Pending || r.Status == PullRequestReviewerStatus.ChangesRequested))
            .ToListAsync(ct);
        foreach (var rev in pendingReviews)
            rev.MarkNeedsReassignment(now);

        // 3. Revoke active delegations immediately.
        var activeDelegations = await db.ProjectMemberDelegations
            .Where(d => d.ProjectId == projectId && d.UserId == revokedUserId && d.RevokedAt == null)
            .ToListAsync(ct);
        foreach (var del in activeDelegations)
            del.Revoke(Guid.Empty, now);

        // 4. Notify active managers (ProjectOwner / Maintainer) if work or reviews require reassignment.
        if (unfinishedWork.Count > 0 || pendingReviews.Count > 0)
        {
            var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
            var target = new CanonicalNotificationCatalog.NotificationTargetDto("work_item", orgId, projectId, Tab: "reassignment");
            var managers = await db.ProjectMembers.AsNoTracking()
                .Where(m => m.ProjectId == projectId && m.Status == MembershipStatus.Active && m.UserId != revokedUserId &&
                            (m.Role == ProjectRole.ProjectOwner || m.Role == ProjectRole.Maintainer))
                .Select(m => m.UserId)
                .ToListAsync(ct);

            foreach (var mgr in managers)
            {
                await SendAuthorizedNotificationAsync(
                    mgr,
                    projectId,
                    "member_access_revoked",
                    "Work reassignment needed after membership change",
                    $"{unfinishedWork.Count} unfinished work item(s) and {pendingReviews.Count} pending review request(s) require reassignment.",
                    orgId.HasValue
                        ? $"/organizations/{orgId.Value}/projects/{projectId}/work?needsReassignment=true"
                        : $"/projects/{projectId}/work?needsReassignment=true",
                    $"member_revoked:{projectId:N}:{revokedUserId:N}:{mgr:N}:{now:yyyyMMddHH}",
                    actorUserId: null,
                    payloadParams: new Dictionary<string, string>
                    {
                        ["workCount"] = unfinishedWork.Count.ToString(),
                        ["reviewCount"] = pendingReviews.Count.ToString()
                    },
                    target: target,
                    actionType: "reassign_work",
                    ct: ct);
            }
        }
    }

    // --- Notification Preferences (Part 26) ---

    public async Task<Result<IReadOnlyList<NotificationPreferenceDto>>> GetNotificationPreferencesAsync(Guid actorId, CancellationToken ct = default)
    {
        var saved = await db.NotificationPreferences.AsNoTracking()
            .Where(p => p.UserId == actorId)
            .ToDictionaryAsync(p => p.EventType, StringComparer.Ordinal, ct);

        return CanonicalNotificationCatalog.AllEvents.Select(ev =>
        {
            saved.TryGetValue(ev.EventType, out var pref);
            return new NotificationPreferenceDto(ev.EventType, pref?.InApp ?? ev.DefaultInApp, pref?.Email ?? ev.DefaultEmail);
        }).ToList();
    }

    public async Task<Result<IReadOnlyList<NotificationPreferenceDto>>> UpdateNotificationPreferencesAsync(
        Guid actorId, UpdateNotificationPreferencesRequestDto request, CancellationToken ct = default)
    {
        var existing = await db.NotificationPreferences
            .Where(p => p.UserId == actorId)
            .ToDictionaryAsync(p => p.EventType, StringComparer.Ordinal, ct);

        var now = clock.UtcNow;
        foreach (var item in request.Preferences)
        {
            if (string.IsNullOrWhiteSpace(item.EventType) || item.EventType.Length > 80) continue;
            var key = ResolvePreferenceLookupKey(item.EventType.Trim());
            if (existing.TryGetValue(key, out var pref))
            {
                pref.Update(item.InApp, item.Email, now);
            }
            else
            {
                var created = NotificationPreference.Create(actorId, key, item.InApp, item.Email, now);
                db.NotificationPreferences.Add(created);
                existing[key] = created; // Prevent duplicate insert within the same batch.
            }
        }

        await db.SaveChangesAsync(ct);
        return await GetNotificationPreferencesAsync(actorId, ct);
    }

    // --- Private Helpers ---

    private async Task<ProjectProgressCalculator.ProjectProgressDto> ComputeProgressInternalAsync(Guid projectId, CancellationToken ct)
    {
        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var plan = await db.ProjectPlans.AsNoTracking().FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        ProjectPlanVersion? baseline = null;
        if (plan?.ApprovedBaselineVersionNumber is { } bv)
        {
            baseline = await db.ProjectPlanVersions.AsNoTracking()
                .FirstOrDefaultAsync(v => v.ProjectPlanId == plan.Id && v.VersionNumber == bv, ct);
        }

        var items = await db.WorkItems.AsNoTracking().Where(w => w.ProjectId == projectId).ToListAsync(ct);
        var milestones = await db.Milestones.AsNoTracking().Where(m => m.ProjectId == projectId).ToListAsync(ct);
        var tz = plan?.ProjectTimezone ?? policy.ProjectTimezone;

        return ProjectProgressCalculator.Calculate(items, milestones, plan, baseline, policy.EstimationUnit, tz, clock.UtcNow);
    }

    private async Task<List<MilestoneDto>> ProjectMilestonesAsync(Guid projectId, IReadOnlyList<Milestone> milestones, CancellationToken ct)
    {
        if (milestones.Count == 0) return [];
        var progress = await ComputeProgressInternalAsync(projectId, ct);
        var progressById = progress.Milestones.ToDictionary(m => m.MilestoneId);

        var msIds = milestones.Select(m => m.Id).ToList();
        var records = await db.MilestoneAcceptanceRecords.AsNoTracking()
            .Where(r => msIds.Contains(r.MilestoneId))
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(ct);

        var names = await LoadUserNamesAsync(milestones.Select(m => m.OwnerUserId).Concat(records.Select(r => (Guid?)r.ActorUserId)), ct);
        var recordsByMs = records.GroupBy(r => r.MilestoneId).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<MilestoneAcceptanceDto>)g.Select(r => new MilestoneAcceptanceDto(
                r.Id, r.Action.ToString().ToLowerInvariant(), r.ActorUserId, names.GetValueOrDefault(r.ActorUserId, "Member"),
                r.EvidenceJson, r.Notes, r.CreatedAt)).ToList());

        return milestones.Select(m =>
        {
            progressById.TryGetValue(m.Id, out var mp);
            return new MilestoneDto(
                m.Id, m.ProjectId, m.Title, m.Description, m.StartDate, m.TargetDate,
                m.OwnerUserId, m.OwnerUserId.HasValue ? names.GetValueOrDefault(m.OwnerUserId.Value) : null,
                m.Status.ToString().ToLowerInvariant(), DeserializeStringList(m.DeliveryCriteriaJson),
                m.PlannedWeight, DeserializeGuidList(m.RelatedMilestoneIdsJson),
                mp?.PlannedEffort ?? 0m, mp?.AcceptedEffort ?? 0m,
                mp?.TotalItems ?? 0, mp?.AcceptedItems ?? 0, mp?.BlockedItems ?? 0, mp?.OverdueItems ?? 0,
                mp?.OfficialProgressPercent, m.AcceptedAt, m.AcceptanceNotes, m.CancelledAt, m.CancelReason,
                m.SortOrder, m.Version, recordsByMs.GetValueOrDefault(m.Id, []));
        }).ToList();
    }

    private static ProjectPlanDto MapPlan(ProjectPlan p) => new(
        p.Id, p.ProjectId, p.Title, p.Objectives, p.PlannedStartDate, p.PlannedEndDate, p.ProjectTimezone,
        DeserializePhases(p.PhasesJson), DeserializeStringList(p.DeliveryCriteriaJson), DeserializeStringList(p.AcceptanceCriteriaJson),
        p.Assumptions, p.CurrentVersionNumber, p.ApprovedBaselineVersionNumber, p.ApprovedBaselineAt, p.Version, p.UpdatedAt);

    private static ProjectDeliveryPolicyDto MapPolicy(ProjectDeliveryPolicy p) => new(
        p.ProjectId, p.RequiredApprovals, DeserializeStringList(p.RequiredReviewerRolesJson),
        p.PreventSelfApproval, p.RequireResolvedDiscussions, p.RequireAnalysisChecks,
        p.BlockOnCriticalFindings, p.RequireTargetBranchProtection, p.InvalidateApprovalsOnPush,
        DeserializeStringList(p.AutoAnalyzeBranchesJson), p.AutoAnalyzePullRequests,
        p.DefaultCodeAcceptancePolicyJson, p.DefaultNonCodeAcceptancePolicyJson,
        p.ProjectTimezone, p.EstimationUnit, p.WorkItemKeyPrefix, p.Version, p.AllowSingleMemberSelfAcceptance, p.DueSoonWindowDays);
}
