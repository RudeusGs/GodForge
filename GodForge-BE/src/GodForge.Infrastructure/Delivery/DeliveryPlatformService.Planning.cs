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
        foreach (var memberId in activeMembers)
        {
            await SendAuthorizedNotificationAsync(
                memberId, projectId, "milestone_completed",
                $"Milestone accepted: {ms.Title}",
                request.Notes ?? "All milestone work items and delivery criteria have been accepted.",
                $"/projects/{projectId}/planning",
                $"ms_accepted:{ms.Id:N}:{memberId:N}", ct);
        }

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.MilestoneAccepted, "milestone", ms.Id, "succeeded", new { ms.Title, request.Notes }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.MilestoneAccepted, "milestone", ms.Title, ActivityStatus.Succeeded, correlationId, null, ct);
        await db.SaveChangesAsync(ct);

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

    public async Task<Result<TeamWorkloadDto>> GetTeamWorkloadAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkloadRead, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var today = ProjectProgressCalculator.ResolveProjectDate(clock.UtcNow, policy.ProjectTimezone);

        var members = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.Status == MembershipStatus.Active)
            .ToListAsync(ct);
        var names = await LoadUserNamesAsync(members.Select(m => (Guid?)m.UserId), ct);

        var capacities = await db.ProjectMemberCapacities.AsNoTracking()
            .Where(c => c.ProjectId == projectId)
            .ToDictionaryAsync(c => c.UserId, ct);

        var items = await db.WorkItems.AsNoTracking()
            .Where(w => w.ProjectId == projectId && w.Status != WorkItemStatus.Cancelled)
            .ToListAsync(ct);

        var pendingReviews = await db.PullRequestReviewers.AsNoTracking()
            .Where(r => r.ProjectId == projectId && r.Status == PullRequestReviewerStatus.Pending)
            .GroupBy(r => r.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UserId, x => x.Count, ct);

        var memberRows = members.Select(m =>
        {
            var assigned = items.Where(w => w.PrimaryAssigneeUserId == m.UserId).ToList();
            decimal Weight(WorkItem w) => w.EstimatedEffort ?? (policy.EstimationUnit == "count" ? 1m : 0m);
            capacities.TryGetValue(m.UserId, out var cap);

            return new MemberWorkloadDto(
                m.UserId,
                names.GetValueOrDefault(m.UserId, "Member"),
                m.Role.ToString(),
                cap?.WeeklyCapacityEffort,
                cap?.Unit ?? policy.EstimationUnit,
                cap is not null,
                ActiveEffort: assigned.Where(w => w.Status is WorkItemStatus.Ready or WorkItemStatus.InProgress or WorkItemStatus.ChangesRequested).Sum(Weight),
                CompletedEffort: assigned.Where(w => w.Status == WorkItemStatus.Done).Sum(Weight),
                PendingReviewEffort: assigned.Where(w => w.Status is WorkItemStatus.InReview or WorkItemStatus.AwaitingAcceptance).Sum(Weight),
                BlockedEffort: assigned.Where(w => w.IsBlocked && w.Status != WorkItemStatus.Done).Sum(Weight),
                ActiveItemCount: assigned.Count(w => w.Status != WorkItemStatus.Done),
                OverdueItemCount: assigned.Count(w => w.DueDate.HasValue && w.DueDate.Value < today && w.Status != WorkItemStatus.Done),
                PendingReviewRequestCount: pendingReviews.GetValueOrDefault(m.UserId, 0));
        }).OrderBy(r => r.DisplayName).ToList();

        var configuredCount = memberRows.Count(r => r.CapacityConfigured);
        var disclosure = configuredCount == 0
            ? "Team member capacities are not configured yet. Displaying assigned estimated effort only (never commit or LOC metrics)."
            : $"{configuredCount} of {memberRows.Count} active member(s) have configured capacity. Workload reflects assigned effort only, not employee performance.";

        return new TeamWorkloadDto(projectId, policy.EstimationUnit, disclosure, memberRows);
    }

    public async Task<Result<MemberWorkloadDto>> SetMemberCapacityAsync(
        Guid projectId, Guid actorId, Guid targetUserId, SetMemberCapacityRequestDto request, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;
        if (!await IsActiveProjectMemberAsync(projectId, targetUserId, ct))
            return ApplicationError.NotFound("MEMBERSHIP_NOT_FOUND", "Target user is not an active project member.");

        var existing = await db.ProjectMemberCapacities.FirstOrDefaultAsync(c => c.ProjectId == projectId && c.UserId == targetUserId, ct);
        if (existing is null)
            db.ProjectMemberCapacities.Add(ProjectMemberCapacity.Create(projectId, targetUserId, request.WeeklyCapacityEffort, request.Unit, actorId, clock.UtcNow));
        else
            existing.Update(request.WeeklyCapacityEffort, request.Unit, actorId, clock.UtcNow);

        await db.SaveChangesAsync(ct);
        var workload = await GetTeamWorkloadAsync(projectId, actorId, ct);
        return workload.Value.Members.First(m => m.UserId == targetUserId);
    }

    public async Task<Result<MyWorkSummaryDto>> GetMyWorkAsync(Guid actorId, Guid? projectId = null, CancellationToken ct = default)
    {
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
            return new MyWorkSummaryDto([], [], [], [], [], [], []);

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var soonCutoff = today.AddDays(5);

        var rawItems = await db.WorkItems.AsNoTracking()
            .Where(w => projIds.Contains(w.ProjectId) &&
                        w.Status != WorkItemStatus.Done && w.Status != WorkItemStatus.Cancelled &&
                        (w.PrimaryAssigneeUserId == actorId || w.ReviewerUserId == actorId || w.AcceptanceOwnerUserId == actorId))
            .OrderBy(w => w.DueDate == null).ThenBy(w => w.DueDate).ThenByDescending(w => w.UpdatedAt)
            .Take(200)
            .ToListAsync(ct);

        var summariesById = new Dictionary<Guid, WorkItemSummaryDto>();
        foreach (var grp in rawItems.GroupBy(w => w.ProjectId))
        {
            var dtos = await ProjectWorkItemSummariesAsync(grp.Key, grp.ToList(), ct);
            foreach (var d in dtos) summariesById[d.Id] = d;
        }

        var assigned = new List<MyWorkItemEntryDto>();
        var dueSoon = new List<MyWorkItemEntryDto>();
        var overdue = new List<MyWorkItemEntryDto>();
        var blocked = new List<MyWorkItemEntryDto>();
        var actionReq = new List<MyWorkItemEntryDto>();

        foreach (var wi in rawItems)
        {
            if (!summariesById.TryGetValue(wi.Id, out var dto) || !projMap.TryGetValue(wi.ProjectId, out var p)) continue;
            if (wi.PrimaryAssigneeUserId == actorId)
            {
                assigned.Add(new(p.Id, p.Name, p.OrganizationId, dto, "Assigned"));
                if (wi.IsBlocked) blocked.Add(new(p.Id, p.Name, p.OrganizationId, dto, wi.BlockedReason ?? "Blocked"));
                if (wi.DueDate.HasValue && wi.DueDate.Value < today) overdue.Add(new(p.Id, p.Name, p.OrganizationId, dto, "Overdue"));
                else if (wi.DueDate.HasValue && wi.DueDate.Value <= soonCutoff) dueSoon.Add(new(p.Id, p.Name, p.OrganizationId, dto, "Due soon"));
                if (wi.Status == WorkItemStatus.ChangesRequested) actionReq.Add(new(p.Id, p.Name, p.OrganizationId, dto, "Changes requested"));
            }
            if (wi.AcceptanceOwnerUserId == actorId && wi.Status == WorkItemStatus.AwaitingAcceptance)
                actionReq.Add(new(p.Id, p.Name, p.OrganizationId, dto, "Awaiting your acceptance"));
            if (wi.ReviewerUserId == actorId && wi.Status == WorkItemStatus.InReview)
                actionReq.Add(new(p.Id, p.Name, p.OrganizationId, dto, "Awaiting your review"));
        }

        var pendingReviewRows = await (
            from rev in db.PullRequestReviewers.AsNoTracking()
            join pr in db.PullRequests.AsNoTracking() on rev.PullRequestId equals pr.Id
            where projIds.Contains(pr.ProjectId) && rev.UserId == actorId && pr.State == PullRequestState.Open && rev.Status == PullRequestReviewerStatus.Pending
            orderby pr.UpdatedAt descending
            select new { pr, Status = rev.Status }
        ).Take(50).ToListAsync(ct);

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

        // Mentioned open threads across accessible projects:
        // Use PostgreSQL native JSONB containment (`@>`) when running on Npgsql so no
        // mentioned thread is ever silently missed beyond an arbitrary in-memory scan cap.
        List<Guid> mentionedThreadIds;
        if (db.Database.IsNpgsql())
        {
            var actorJsonArray = $"[\"{actorId:D}\"]";
            mentionedThreadIds = await (
                from c in db.ReviewThreadComments.AsNoTracking()
                join t in db.ReviewThreads.AsNoTracking() on c.ThreadId equals t.Id
                where !c.IsDeleted
                    && t.Status == ReviewThreadStatus.Open
                    && projIds.Contains(t.ProjectId)
                    && c.MentionedUserIdsJson != null
                    && EF.Functions.JsonContains(c.MentionedUserIdsJson, actorJsonArray)
                orderby c.CreatedAt descending
                select c.ThreadId
            ).Distinct().Take(30).ToListAsync(ct);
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
                orderby c.CreatedAt descending
                select new { c.ThreadId, c.MentionedUserIdsJson }
            ).ToListAsync(ct);

            mentionedThreadIds = openProjectComments
                .Where(c => DeserializeGuidList(c.MentionedUserIdsJson).Contains(actorId))
                .Select(c => c.ThreadId)
                .Distinct()
                .Take(30)
                .ToList();
        }

        var mentionedThreads = new List<ReviewThreadDto>();
        if (mentionedThreadIds.Count > 0)
        {
            var rawThreads = await db.ReviewThreads.AsNoTracking()
                .Where(t => mentionedThreadIds.Contains(t.Id) && projIds.Contains(t.ProjectId) && t.Status == ReviewThreadStatus.Open)
                .OrderByDescending(t => t.UpdatedAt)
                .ToListAsync(ct);
            foreach (var grp in rawThreads.GroupBy(t => t.ProjectId))
                mentionedThreads.AddRange(await ProjectThreadDtosAsync(grp.Key, grp.ToList(), ct));
        }

        return new MyWorkSummaryDto(assigned, dueSoon, overdue, blocked, actionReq, requestedReviews, mentionedThreads);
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
            request.AllowSingleMemberSelfAcceptance);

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
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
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
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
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
        var progress = await ComputeProgressInternalAsync(projectId, ct);
        var today = progress.AsOfDate;
        var upcomingCutoff = today.AddDays(7);

        var items = await db.WorkItems.AsNoTracking()
            .Where(w => w.ProjectId == projectId && w.Status != WorkItemStatus.Done && w.Status != WorkItemStatus.Cancelled)
            .ToListAsync(ct);

        var currentMs = progress.Milestones.FirstOrDefault(m => m.Status is "active" or "awaitingacceptance")
                        ?? progress.Milestones.FirstOrDefault(m => m.Status == "planned");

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
            BranchUnresolvedFindingCount: branchUnresolvedFindings);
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
                    "member_reassignment_required",
                    "Work reassignment needed after membership change",
                    $"{unfinishedWork.Count} unfinished work item(s) and {pendingReviews.Count} pending review request(s) require reassignment.",
                    $"/projects/{projectId}/work?needsReassignment=true",
                    $"member_revoked:{projectId:N}:{revokedUserId:N}:{mgr:N}:{now:yyyyMMddHH}",
                    ct);
            }
        }
    }

    // --- Notification Preferences (Part 26) ---

    private static readonly string[] CanonicalNotificationEvents =
    [
        "work_item_assigned",
        "work_item_reassigned",
        "discussion_mention",
        "discussion_reply",
        "review_requested",
        "review_submitted",
        "changes_requested",
        "deadline_upcoming",
        "work_item_overdue",
        "dependency_resolved",
        "pr_merged",
        "analysis_completed",
        "critical_finding_detected",
        "acceptance_requested",
        "work_item_accepted",
        "milestone_completed",
        "member_reassignment_required"
    ];

    public async Task<Result<IReadOnlyList<NotificationPreferenceDto>>> GetNotificationPreferencesAsync(Guid actorId, CancellationToken ct = default)
    {
        var saved = await db.NotificationPreferences.AsNoTracking()
            .Where(p => p.UserId == actorId)
            .ToDictionaryAsync(p => p.EventType, StringComparer.Ordinal, ct);

        return CanonicalNotificationEvents.Select(ev =>
        {
            saved.TryGetValue(ev, out var pref);
            return new NotificationPreferenceDto(ev, pref?.InApp ?? true, pref?.Email ?? false);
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
            var key = item.EventType.Trim();
            if (existing.TryGetValue(key, out var pref))
                pref.Update(item.InApp, item.Email, now);
            else
                db.NotificationPreferences.Add(NotificationPreference.Create(actorId, key, item.InApp, item.Email, now));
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
        p.ProjectTimezone, p.EstimationUnit, p.WorkItemKeyPrefix, p.Version, p.AllowSingleMemberSelfAcceptance);
}
