using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Delivery;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Delivery;

public sealed partial class DeliveryPlatformService
{
    public async Task<Result<AssignmentRecommendationEngine.WorkItemRecommendationsDto>> GetWorkItemRecommendationsAsync(
        Guid projectId,
        Guid actorId,
        string key,
        string? windowMode = null,
        Guid? targetId = null,
        CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var canViewRecommendations =
            await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkloadRead, ct) ||
            await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, ct) ||
            await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsSelectReviewer, ct);
        if (!canViewRecommendations)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Viewing assignment and reviewer recommendations requires workload or assignment authority.");

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");

        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var workloadRes = await BuildTeamWorkloadInternalAsync(projectId, windowMode ?? "default_week", targetId, null, null, ct);
        var workloadByUser = workloadRes.Members.ToDictionary(m => m.UserId);

        var project = await db.Projects.AsNoTracking().FirstAsync(p => p.Id == projectId, ct);
        var activeMembers = await (
            from pm in db.ProjectMembers.AsNoTracking()
            join om in db.OrganizationMembers.AsNoTracking() on new { project.OrganizationId, pm.UserId } equals new { om.OrganizationId, om.UserId }
            where pm.ProjectId == projectId && pm.Status == MembershipStatus.Active && om.Status == MembershipStatus.Active
            select pm
        ).ToListAsync(ct);

        var requiredSkills = DeserializeStringList(item.RequiredSkillsJson);
        var relatedModules = DeserializeStringList(item.RelatedModuleKeysJson);

        // Also enrich related modules from linked findings' file paths (Godot-aware evidence, never guessed).
        var linkedFindingKeys = await db.WorkItemFindingLinks.AsNoTracking()
            .Where(f => f.WorkItemId == item.Id)
            .Select(f => f.StableFindingKey)
            .ToListAsync(ct);
        if (linkedFindingKeys.Count > 0)
        {
            var findingFiles = await db.FindingStates.AsNoTracking()
                .Where(f => f.ProjectId == projectId && linkedFindingKeys.Contains(f.StableFindingKey) && f.FilePath != null)
                .Select(f => f.FilePath!)
                .ToListAsync(ct);
            var combined = new HashSet<string>(relatedModules, StringComparer.OrdinalIgnoreCase);
            foreach (var fp in findingFiles)
            {
                var dir = ExtractModulePrefix(fp);
                if (!string.IsNullOrWhiteSpace(dir)) combined.Add(dir);
            }
            relatedModules = combined.ToList();
        }

        // Compute deterministic module familiarity strictly from accepted prior work & deduplicated PR reviews
        // belonging ONLY to canonical RelatedModuleKeys (NEVER arbitrary labels, NEVER unrelated modules, NEVER LOC/commit counts).
        var acceptedInModuleByUser = new Dictionary<Guid, int>();
        var reviewsInModuleByUser = new Dictionary<Guid, int>();
        if (relatedModules.Count > 0)
        {
            var moduleSet = new HashSet<string>(relatedModules, StringComparer.OrdinalIgnoreCase);
            var acceptedItems = await db.WorkItems.AsNoTracking()
                .Where(w => w.ProjectId == projectId && w.Status == WorkItemStatus.Done)
                .Select(w => new { w.Id, w.PrimaryAssigneeUserId, w.RelatedModuleKeysJson })
                .ToListAsync(ct);

            var matchingModuleItemIds = new HashSet<Guid>();
            foreach (var wi in acceptedItems)
            {
                var wiMods = DeserializeStringList(wi.RelatedModuleKeysJson);
                if (wiMods.Any(moduleSet.Contains))
                {
                    matchingModuleItemIds.Add(wi.Id);
                    if (wi.PrimaryAssigneeUserId.HasValue)
                    {
                        var uid = wi.PrimaryAssigneeUserId.Value;
                        acceptedInModuleByUser[uid] = acceptedInModuleByUser.GetValueOrDefault(uid) + 1;
                    }
                }
            }

            if (matchingModuleItemIds.Count > 0)
            {
                var linkedPrIds = await db.WorkItemGitLinks.AsNoTracking()
                    .Where(l => l.ProjectId == projectId && l.PullRequestId != null && matchingModuleItemIds.Contains(l.WorkItemId))
                    .Select(l => l.PullRequestId!.Value)
                    .Distinct()
                    .ToListAsync(ct);
                if (linkedPrIds.Count > 0)
                {
                    // Deduplicate reviews per (ReviewerUserId, PullRequestId) so multiple review revisions on one PR do not double-count.
                    var reviews = await db.PullRequestReviews.AsNoTracking()
                        .Where(r => r.ProjectId == projectId && linkedPrIds.Contains(r.PullRequestId))
                        .GroupBy(r => r.ReviewerUserId)
                        .Select(g => new { UserId = g.Key, Count = g.Select(x => x.PullRequestId).Distinct().Count() })
                        .ToListAsync(ct);
                    foreach (var rv in reviews)
                        reviewsInModuleByUser[rv.UserId] = rv.Count;
                }
            }
        }

        var plan = await db.ProjectPlans.AsNoTracking().FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        var tz = CanonicalDeadlinePolicy.ResolveProjectTimezone(plan, policy);
        var windowDays = CanonicalDeadlinePolicy.ResolveDueSoonWindowDays(policy);
        var today = CanonicalDeadlinePolicy.ResolveProjectDate(clock.UtcNow, tz);

        var openItems = await db.WorkItems.AsNoTracking()
            .Where(w => w.ProjectId == projectId && w.Status != WorkItemStatus.Done && w.Status != WorkItemStatus.Cancelled && w.PrimaryAssigneeUserId != null)
            .Select(w => new { w.PrimaryAssigneeUserId, w.Status, w.DueDate })
            .ToListAsync(ct);

        var dueSoonByUser = openItems
            .Where(w => CanonicalDeadlinePolicy.ClassifyWorkItem(w.Status, w.DueDate, today, tz, windowDays).IsDueSoon)
            .GroupBy(w => w.PrimaryAssigneeUserId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        var profiles = new List<AssignmentRecommendationEngine.CandidateMemberProfile>(activeMembers.Count);
        foreach (var member in activeMembers)
        {
            workloadByUser.TryGetValue(member.UserId, out var wl);
            var canBeAssigned = await HasDeliveryPermissionAsync(member.UserId, projectId, Permissions.WorkItemsUpdate, ct);
            var canReview = await IsEligibleReviewerAsync(projectId, member.UserId, ct);

            profiles.Add(new AssignmentRecommendationEngine.CandidateMemberProfile(
                UserId: member.UserId,
                DisplayName: wl?.DisplayName ?? "Member",
                Role: member.Role.ToString(),
                CanBeAssigned: canBeAssigned,
                CanReview: canReview,
                CapacityConfigured: wl?.CapacityConfigured ?? false,
                EffectiveWindowCapacity: wl?.WindowCapacityEffort,
                CapacityUnit: wl?.CapacityUnit ?? policy.EstimationUnit,
                CurrentActiveEffort: wl?.ActiveEffort ?? 0m,
                ActiveItemCount: wl?.ActiveItemCount ?? 0,
                OverdueItemCount: wl?.OverdueItemCount ?? 0,
                DueSoonItemCount: dueSoonByUser.GetValueOrDefault(member.UserId, 0),
                PendingReviewCount: wl?.PendingReviewRequestCount ?? 0,
                DeclaredSkills: wl?.Skills ?? [],
                AvailabilityStatus: wl?.AvailabilityStatus ?? "available",
                AvailabilityPercent: wl?.AvailabilityPercent ?? 100m,
                AcceptedItemsInRelatedModules: acceptedInModuleByUser.GetValueOrDefault(member.UserId, 0),
                ReviewsInRelatedModules: reviewsInModuleByUser.GetValueOrDefault(member.UserId, 0)));
        }

        var context = new AssignmentRecommendationEngine.WorkItemAssignmentContext(
            WorkItemId: item.Id,
            Key: item.Key,
            EstimatedEffort: item.EstimatedEffort,
            EstimationUnit: item.EstimationUnit,
            CurrentAssigneeUserId: item.PrimaryAssigneeUserId,
            AuthorOrReporterUserId: item.ReporterUserId,
            RequiredSkills: requiredSkills,
            RelatedModuleKeys: relatedModules,
            PreventSelfApproval: policy.PreventSelfApproval);

        var label = workloadRes.WindowTargetName ?? workloadRes.WindowMode;
        return AssignmentRecommendationEngine.Recommend(context, profiles, label);
    }

    public async Task<Result<BulkAssignWorkItemsResultDto>> BulkAssignWorkItemsAsync(
        Guid projectId,
        Guid actorId,
        BulkAssignWorkItemsRequestDto request,
        string correlationId,
        CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        if (request.Items is null || request.Items.Count == 0 || request.Items.Count > 100)
            return ApplicationError.Validation("VALIDATION_ERROR", "Bulk assignment requires between 1 and 100 work items.");

        if (request.PrimaryAssigneeUserId.HasValue)
        {
            if (!await IsActiveProjectMemberAsync(projectId, request.PrimaryAssigneeUserId.Value, ct))
                return ApplicationError.Validation("VALIDATION_ERROR", "Target assignee must be an active member of this project.");
            if (!await HasDeliveryPermissionAsync(request.PrimaryAssigneeUserId.Value, projectId, Permissions.WorkItemsUpdate, ct))
                return ApplicationError.Validation("VALIDATION_ERROR", "Target assignee does not have permission to work on assigned items in this project.");
        }

        var normalizedKeys = request.Items
            .Where(i => !string.IsNullOrWhiteSpace(i.Key))
            .Select(i => i.Key.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var loaded = await db.WorkItems
            .Where(w => w.ProjectId == projectId && normalizedKeys.Contains(w.Key))
            .ToDictionaryAsync(w => w.Key, StringComparer.OrdinalIgnoreCase, ct);

        var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
        var now = clock.UtcNow;
        var results = new List<BulkAssignWorkItemResultItemDto>(request.Items.Count);
        var notifiedUsers = new HashSet<Guid>();
        var succeeded = 0;

        foreach (var entry in request.Items)
        {
            var k = (entry.Key ?? string.Empty).Trim().ToUpperInvariant();
            if (!loaded.TryGetValue(k, out var wi))
            {
                results.Add(new(k, false, "WORK_ITEM_NOT_FOUND", "Work item was not found."));
                continue;
            }
            if (wi.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            {
                results.Add(new(wi.Key, false, "WORK_ITEM_IMMUTABLE_STATE", "Completed or cancelled work items cannot be reassigned."));
                continue;
            }
            if (wi.Version != entry.ExpectedVersion)
            {
                results.Add(new(wi.Key, false, "CONCURRENCY_CONFLICT", "Work item was modified concurrently. Reload and retry."));
                continue;
            }

            var prevAssignee = wi.PrimaryAssigneeUserId;
            wi.UpdateDetails(
                title: null, description: null, type: null, priority: null, workflowMode: null,
                primaryAssigneeUserId: request.PrimaryAssigneeUserId, updateAssignee: true,
                reviewerUserId: null, updateReviewer: false,
                acceptanceOwnerUserId: null, updateAcceptanceOwner: false,
                startDate: null, updateStartDate: false,
                dueDate: null, updateDueDate: false,
                estimatedEffort: null, updateEstimatedEffort: false,
                milestoneId: null, updateMilestone: false,
                sprintId: null, updateSprint: false,
                parentWorkItemId: null, updateParent: false,
                labelsJson: null, acceptanceCriteriaJson: null, excludeFromProgress: null,
                boardColumnOrder: null, expectedVersion: entry.ExpectedVersion, now: now);

            var target = new CanonicalNotificationCatalog.NotificationTargetDto("work_item", orgId, projectId, wi.Id.ToString(), wi.Key, Tab: "overview");
            if (request.PrimaryAssigneeUserId.HasValue && request.PrimaryAssigneeUserId != prevAssignee)
            {
                var ev = prevAssignee.HasValue ? "work_item_reassigned" : "work_item_assigned";
                var queued = await SendAuthorizedNotificationAsync(
                    request.PrimaryAssigneeUserId.Value,
                    projectId,
                    ev,
                    $"{wi.Key}: {wi.Title}",
                    wi.Title,
                    CanonicalNotificationCatalog.BuildCanonicalLink(target) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(wi.Key)}",
                    $"wi_assign:{wi.Id:N}:{request.PrimaryAssigneeUserId.Value:N}:{wi.Version}",
                    actorId,
                    new Dictionary<string, string> { ["key"] = wi.Key, ["title"] = wi.Title },
                    target,
                    "start_work_item",
                    ct: ct);
                if (queued) notifiedUsers.Add(request.PrimaryAssigneeUserId.Value);
            }
            if (prevAssignee.HasValue && prevAssignee != request.PrimaryAssigneeUserId)
            {
                var queued = await SendAuthorizedNotificationAsync(
                    prevAssignee.Value,
                    projectId,
                    "work_item_unassigned",
                    $"{wi.Key}: {wi.Title}",
                    wi.Title,
                    CanonicalNotificationCatalog.BuildCanonicalLink(target) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(wi.Key)}",
                    $"wi_unassign:{wi.Id:N}:{prevAssignee.Value:N}:{wi.Version}",
                    actorId,
                    new Dictionary<string, string> { ["key"] = wi.Key, ["title"] = wi.Title },
                    target,
                    ct: ct);
                if (queued) notifiedUsers.Add(prevAssignee.Value);
            }

            succeeded++;
            results.Add(new(wi.Key, true, NewVersion: wi.Version));
        }

        if (succeeded > 0)
        {
            await audit.WriteAuditAsync(actorId, projectId, "work_item.bulk_assigned", "project", projectId, "succeeded",
                new { count = succeeded, targetAssignee = request.PrimaryAssigneeUserId, request.ChangeReason }, ct);
            await activity.WriteAsync(projectId, actorId, ActivityActions.WorkItemUpdated, "project", projectId.ToString("D"), ActivityStatus.Succeeded, correlationId, null, ct);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "One or more work items were updated concurrently. Reload and retry.");
            }

            foreach (var uid in notifiedUsers)
                await PublishRealtimeAsync("notification.created", projectId: projectId, userId: uid, ct: ct);
            await PublishRealtimeAsync("work_item.updated", projectId: projectId, ct: ct);
        }

        return new BulkAssignWorkItemsResultDto(succeeded, results.Count - succeeded, results);
    }

    public async Task<Result<CriticalPathCalculator.TaskDependencyGraphDto>> GetWorkItemDependencyGraphAsync(
        Guid projectId,
        Guid actorId,
        CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        return await ComputeDependencyGraphInternalAsync(projectId, ct);
    }

    public async Task<Result<CriticalPathCalculator.ScheduleImpactPreviewDto>> PreviewScheduleImpactAsync(
        Guid projectId,
        Guid actorId,
        ScheduleImpactPreviewRequestDto request,
        CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var targetItem = await FindWorkItemAsync(projectId, request.WorkItemKey, ct);
        if (targetItem is null)
            return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");

        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var plan = await db.ProjectPlans.AsNoTracking().FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        var tz = CanonicalDeadlinePolicy.ResolveProjectTimezone(plan, policy);
        var today = CanonicalDeadlinePolicy.ResolveProjectDate(clock.UtcNow, tz);
        var anchor = plan?.PlannedStartDate ?? today;

        var items = await db.WorkItems.AsNoTracking().Where(w => w.ProjectId == projectId).ToListAsync(ct);
        var deps = await db.WorkItemDependencies.AsNoTracking().Where(d => d.ProjectId == projectId).ToListAsync(ct);
        var milestones = await db.Milestones.AsNoTracking().Where(m => m.ProjectId == projectId).ToListAsync(ct);

        try
        {
            return CriticalPathCalculator.SimulateDelay(items, deps, milestones, targetItem.Id, request.DelayDays, request.SimulatedDurationDays, anchor);
        }
        catch (ArgumentException ex)
        {
            return ApplicationError.Validation("VALIDATION_ERROR", ex.Message);
        }
    }

    public async Task<Result<IReadOnlyList<ProjectRiskAnalyzer.ProjectRiskItemDto>>> GetProjectRisksAsync(
        Guid projectId,
        Guid actorId,
        CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        return Result<IReadOnlyList<ProjectRiskAnalyzer.ProjectRiskItemDto>>.Success(
            await ComputeProjectRisksInternalAsync(projectId, ct));
    }

    private async Task<CriticalPathCalculator.TaskDependencyGraphDto> ComputeDependencyGraphInternalAsync(Guid projectId, CancellationToken ct)
    {
        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var plan = await db.ProjectPlans.AsNoTracking().FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        var tz = CanonicalDeadlinePolicy.ResolveProjectTimezone(plan, policy);
        var today = CanonicalDeadlinePolicy.ResolveProjectDate(clock.UtcNow, tz);
        var anchor = plan?.PlannedStartDate ?? today;

        var items = await db.WorkItems.AsNoTracking().Where(w => w.ProjectId == projectId).ToListAsync(ct);
        var deps = await db.WorkItemDependencies.AsNoTracking().Where(d => d.ProjectId == projectId).ToListAsync(ct);
        var milestones = await db.Milestones.AsNoTracking().Where(m => m.ProjectId == projectId).ToListAsync(ct);
        var names = await LoadUserNamesAsync(items.Select(i => i.PrimaryAssigneeUserId), ct);

        return CriticalPathCalculator.Compute(items, deps, milestones, anchor, names, cancellationToken: ct);
    }

    private async Task<IReadOnlyList<ProjectRiskAnalyzer.ProjectRiskItemDto>> ComputeProjectRisksInternalAsync(Guid projectId, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId && p.DeletedAt == null, ct);
        if (project is null) return [];

        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var plan = await db.ProjectPlans.AsNoTracking().FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        var tz = CanonicalDeadlinePolicy.ResolveProjectTimezone(plan, policy);
        var today = CanonicalDeadlinePolicy.ResolveProjectDate(clock.UtcNow, tz);

        var items = await db.WorkItems.AsNoTracking().Where(w => w.ProjectId == projectId).ToListAsync(ct);
        var deps = await db.WorkItemDependencies.AsNoTracking().Where(d => d.ProjectId == projectId).ToListAsync(ct);
        var milestones = await db.Milestones.AsNoTracking().Where(m => m.ProjectId == projectId).ToListAsync(ct);
        var names = await LoadUserNamesAsync(
            items.Select(i => i.PrimaryAssigneeUserId).Concat(milestones.Select(m => m.OwnerUserId)), ct);

        var cpm = CriticalPathCalculator.Compute(items, deps, milestones, plan?.PlannedStartDate ?? today, names, cancellationToken: ct);
        // Never emit certain critical-path flags when CPM is unreliable (missing durations or cycle).
        var criticalIds = cpm.IsCpmReliable
            ? cpm.Nodes.Where(n => n.IsCritical).Select(n => n.WorkItemId).ToHashSet()
            : new HashSet<Guid>();
        var msById = milestones.ToDictionary(m => m.Id);

        // 1. Verified branch-scoped critical technical findings (NEVER stamp defaultBranch onto unverified global rows).
        var branchCritRows = await (
            from bf in db.BranchFindingStates.AsNoTracking()
            join fs in db.FindingStates.AsNoTracking()
                on new { bf.ProjectId, bf.StableFindingKey } equals new { fs.ProjectId, fs.StableFindingKey } into fsJoin
            from fs in fsJoin.DefaultIfEmpty()
            where bf.ProjectId == projectId &&
                  (bf.Status == BranchFindingStatus.Open || bf.Status == BranchFindingStatus.InProgress || bf.Status == BranchFindingStatus.Reopened) &&
                  (fs != null && fs.Priority == "critical")
            orderby bf.UpdatedAt descending
            select new
            {
                bf.StableFindingKey,
                bf.BranchName,
                bf.LastObservedCommitSha,
                RuleCode = fs != null ? fs.RuleCode : bf.StableFindingKey,
                FilePath = fs != null ? fs.FilePath : null,
                AssigneeUserId = fs != null ? fs.AssigneeUserId : (Guid?)null
            })
            .Take(10)
            .ToListAsync(ct);

        var findingOwnerNames = await LoadUserNamesAsync(branchCritRows.Select(f => f.AssigneeUserId), ct);
        var critFindingInputs = branchCritRows.Select(f => new ProjectRiskAnalyzer.CriticalFindingRiskInput(
            f.StableFindingKey, f.RuleCode, f.FilePath, f.BranchName, f.AssigneeUserId,
            f.AssigneeUserId.HasValue ? findingOwnerNames.GetValueOrDefault(f.AssigneeUserId.Value) : null,
            f.LastObservedCommitSha)).ToList();

        // 2. Blocked work items (prioritizing critical path ONLY when CPM is reliable; Done/Cancelled excluded).
        var blockedInputs = items
            .Where(w => w.IsBlocked && w.Status != WorkItemStatus.Done && w.Status != WorkItemStatus.Cancelled)
            .Select(w => new ProjectRiskAnalyzer.BlockedWorkRiskInput(
                w.Id, w.Key, w.Title, w.BlockedReason, criticalIds.Contains(w.Id),
                w.MilestoneId.HasValue && msById.TryGetValue(w.MilestoneId.Value, out var ms) ? ms.Title : null,
                w.PrimaryAssigneeUserId,
                w.PrimaryAssigneeUserId.HasValue ? names.GetValueOrDefault(w.PrimaryAssigneeUserId.Value) : null))
            .ToList();

        // 3. Overdue milestones (factual calendar overdue) or CPM-slipping milestones (ONLY when CPM is reliable!).
        var msSchedById = cpm.MilestoneSchedules.ToDictionary(m => m.MilestoneId);
        var overdueMsInputs = new List<ProjectRiskAnalyzer.OverdueMilestoneRiskInput>();
        foreach (var ms in milestones.Where(m => m.Status != MilestoneStatus.Accepted && m.Status != MilestoneStatus.Cancelled))
        {
            if (ms.TargetDate.HasValue && ms.TargetDate.Value < today)
            {
                overdueMsInputs.Add(new(ms.Id, ms.Title, ms.TargetDate, today.DayNumber - ms.TargetDate.Value.DayNumber, false,
                    ms.OwnerUserId, ms.OwnerUserId.HasValue ? names.GetValueOrDefault(ms.OwnerUserId.Value) : null));
            }
            else if (cpm.IsCpmReliable && msSchedById.TryGetValue(ms.Id, out var sched) && sched.IsAtRisk && sched.SlipDays is > 0)
            {
                overdueMsInputs.Add(new(ms.Id, ms.Title, ms.TargetDate, sched.SlipDays.Value, true,
                    ms.OwnerUserId, ms.OwnerUserId.HasValue ? names.GetValueOrDefault(ms.OwnerUserId.Value) : null));
            }
        }

        // 4. Unassigned or needs-reassignment approved work
        var unassignedInputs = items
            .Where(w => w.Status != WorkItemStatus.Done && w.Status != WorkItemStatus.Cancelled && w.IsInApprovedPlan &&
                (w.PrimaryAssigneeUserId is null || w.NeedsReassignment))
            .OrderByDescending(w => w.NeedsReassignment)
            .ThenBy(w => w.DueDate == null)
            .ThenBy(w => w.DueDate)
            .Take(10)
            .Select(w => new ProjectRiskAnalyzer.UnassignedWorkRiskInput(
                w.Id, w.Key, w.Title, w.NeedsReassignment,
                w.MilestoneId.HasValue && msById.TryGetValue(w.MilestoneId.Value, out var ms) ? ms.Title : null,
                w.DueDate))
            .ToList();

        // 5. Overallocated members
        var workload = await BuildTeamWorkloadInternalAsync(projectId, "default_week", null, null, null, ct);
        var overallocatedInputs = workload.Members
            .Where(m => m.CapacityState == "overallocated" && m.WindowCapacityEffort.HasValue)
            .Select(m => new ProjectRiskAnalyzer.OverallocatedMemberRiskInput(
                m.UserId, m.DisplayName, m.ActiveEffort, m.WindowCapacityEffort!.Value, m.CapacityUnit))
            .ToList();

        // 6 & 7. Open PR risks (stale reviews, missing analysis or approval)
        var openPrs = await db.PullRequests.AsNoTracking()
            .Where(p => p.ProjectId == projectId && p.State == PullRequestState.Open && !p.IsDraft)
            .OrderBy(p => p.UpdatedAt)
            .Take(25)
            .ToListAsync(ct);

        var prInputs = new List<ProjectRiskAnalyzer.PullRequestRiskInput>();
        if (openPrs.Count > 0)
        {
            var prAuthorNames = await LoadUserNamesAsync(openPrs.Select(p => p.AuthorUserId), ct);
            var canonicalReviews = await EvaluateCanonicalPullRequestReviewsAsync(projectId, policy, openPrs, null, ct);

            var headShas = openPrs.Select(p => p.HeadCommitSha).Distinct().ToList();
            var analyzedShas = (await (
                from run in db.AnalysisRuns.AsNoTracking()
                join snap in db.RepositorySnapshots.AsNoTracking() on run.SnapshotId equals snap.Id
                where run.ProjectId == projectId && run.Status == RunStatus.Completed && headShas.Contains(snap.CommitHash)
                select snap.CommitHash
            ).Distinct().ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var staleCutoff = clock.UtcNow.AddHours(-48);
            foreach (var pr in openPrs)
            {
                var eval = canonicalReviews.GetValueOrDefault(pr.Id) ?? new CanonicalPrReviewEvaluation(0, 0, []);
                var approvals = eval.ValidApprovals;
                var missingApproval = (policy.RequiredApprovals > 0 && approvals < policy.RequiredApprovals) || eval.ActiveChangeRequests > 0;
                var missingAnalysis = policy.RequireAnalysisChecks && !analyzedShas.Contains(pr.HeadCommitSha);
                var isStale = pr.UpdatedAt <= staleCutoff && approvals == 0;
                if (isStale || missingApproval || missingAnalysis)
                {
                    prInputs.Add(new ProjectRiskAnalyzer.PullRequestRiskInput(
                        pr.Id, pr.ProviderPrNumber, pr.Title, pr.UpdatedAt, isStale, missingAnalysis, missingApproval,
                        pr.AuthorUserId, pr.AuthorUserId.HasValue ? prAuthorNames.GetValueOrDefault(pr.AuthorUserId.Value) : null));
                }
            }
        }

        // 8. Work items awaiting acceptance with incomplete evidence
        var awaitingItems = items
            .Where(w => w.Status == WorkItemStatus.AwaitingAcceptance)
            .Take(10)
            .ToList();
        var missingEvInputs = new List<ProjectRiskAnalyzer.MissingEvidenceRiskInput>();
        foreach (var wi in awaitingItems)
        {
            var eval = await EvaluateAcceptanceInternalAsync(projectId, wi, null, null, null, ct);
            var failing = eval.Gates.Where(g => g.Required && !g.Satisfied).ToList();
            if (failing.Count > 0)
            {
                missingEvInputs.Add(new ProjectRiskAnalyzer.MissingEvidenceRiskInput(
                    wi.Id, wi.Key, wi.Title, failing[0].Gate, wi.PrimaryAssigneeUserId,
                    wi.PrimaryAssigneeUserId.HasValue ? names.GetValueOrDefault(wi.PrimaryAssigneeUserId.Value) : null));
            }
        }

        return ProjectRiskAnalyzer.Analyze(new ProjectRiskAnalyzer.RiskInput(
            project.OrganizationId,
            projectId,
            today,
            clock.UtcNow,
            critFindingInputs,
            blockedInputs,
            overdueMsInputs,
            unassignedInputs,
            overallocatedInputs,
            prInputs,
            missingEvInputs));
    }

    private static string? ExtractModulePrefix(string filePath)
    {
        var normalized = filePath.Replace('\\', '/').TrimStart('/');
        var idx = normalized.LastIndexOf('/');
        return idx > 0 ? normalized[..idx] : normalized;
    }
}
