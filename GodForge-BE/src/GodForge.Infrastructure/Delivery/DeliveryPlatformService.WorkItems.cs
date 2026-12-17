using System.Text.Json;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Delivery;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Application.Features.Repositories;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Delivery;

public sealed partial class DeliveryPlatformService
{
    public async Task<Result<PagedResult<WorkItemSummaryDto>>> ListWorkItemsAsync(
        Guid projectId, Guid actorId, string? status, string? type, string? priority, Guid? assigneeId,
        Guid? milestoneId, Guid? sprintId, bool? blocked, bool? needsReassignment, string? search,
        string? sort, int page, int pageSize, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var query = db.WorkItems.AsNoTracking().Where(w => w.ProjectId == projectId);

        if (!string.IsNullOrWhiteSpace(status))
        {
            try { var st = WorkItem.ParseStatus(status); query = query.Where(w => w.Status == st); }
            catch (ArgumentException) { return new PagedResult<WorkItemSummaryDto>([], page, pageSize, 0); }
        }
        if (!string.IsNullOrWhiteSpace(type))
        {
            try { var tp = WorkItem.ParseType(type); query = query.Where(w => w.Type == tp); }
            catch (ArgumentException) { return new PagedResult<WorkItemSummaryDto>([], page, pageSize, 0); }
        }
        if (!string.IsNullOrWhiteSpace(priority))
        {
            var pr = WorkItem.NormalizePriority(priority);
            query = query.Where(w => w.Priority == pr);
        }
        if (assigneeId.HasValue) query = query.Where(w => w.PrimaryAssigneeUserId == assigneeId.Value);
        if (milestoneId.HasValue) query = query.Where(w => w.MilestoneId == milestoneId.Value);
        if (sprintId.HasValue) query = query.Where(w => w.SprintId == sprintId.Value);
        if (blocked.HasValue) query = query.Where(w => w.IsBlocked == blocked.Value);
        if (needsReassignment.HasValue) query = query.Where(w => w.NeedsReassignment == needsReassignment.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(w => w.Key.ToLower().Contains(term) || w.Title.ToLower().Contains(term) || w.Description.ToLower().Contains(term));
        }

        query = (sort ?? "updated").Trim().ToLowerInvariant() switch
        {
            "key" => query.OrderBy(w => w.SequenceNumber),
            "due_date" => query.OrderBy(w => w.DueDate == null).ThenBy(w => w.DueDate).ThenBy(w => w.SequenceNumber),
            "priority" => query.OrderByDescending(w => w.Priority == "critical").ThenByDescending(w => w.Priority == "high").ThenByDescending(w => w.UpdatedAt),
            "board" => query.OrderBy(w => w.BoardColumnOrder).ThenBy(w => w.SequenceNumber),
            _ => query.OrderByDescending(w => w.UpdatedAt).ThenBy(w => w.SequenceNumber)
        };

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        var total = await query.CountAsync(ct);
        var rows = await query.Skip((safePage - 1) * safeSize).Take(safeSize).ToListAsync(ct);

        var items = await ProjectWorkItemSummariesAsync(projectId, rows, ct);
        return new PagedResult<WorkItemSummaryDto>(items, safePage, safeSize, total);
    }

    public async Task<Result<WorkItemDetailDto>> GetWorkItemDetailAsync(Guid projectId, Guid actorId, string key, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");

        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDetailDto>> CreateWorkItemAsync(
        Guid projectId, Guid actorId, CreateWorkItemRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsCreate, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > 300)
            return ApplicationError.Validation("VALIDATION_ERROR", "Work item title is required (1-300 chars).");

        WorkItemType type;
        try { type = WorkItem.ParseType(request.Type); }
        catch (ArgumentException ex) { return ApplicationError.Validation("VALIDATION_ERROR", ex.Message); }

        WorkItemWorkflowMode? mode = null;
        if (!string.IsNullOrWhiteSpace(request.WorkflowMode))
        {
            mode = request.WorkflowMode.Trim().ToLowerInvariant() switch
            {
                "lightweight" => WorkItemWorkflowMode.Lightweight,
                "code_review" or "codereview" => WorkItemWorkflowMode.CodeReview,
                _ => null
            };
            if (mode is null) return ApplicationError.Validation("VALIDATION_ERROR", "WorkflowMode must be code_review or lightweight.");
        }

        // Field-level authorization on work item creation (Section 2 & Section 8).
        var canAssign = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, ct);
        var canSelectReviewer = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsSelectReviewer, ct);
        var canSelectAcceptanceOwner = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsSelectAcceptanceOwner, ct);
        var canManageEstimates = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageEstimates, ct) ||
                                 await HasDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, ct);
        var canManagePlanScope = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManagePlanScope, ct) ||
                                 await HasDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, ct);
        var canManageGovernance = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, ct);

        if (request.PrimaryAssigneeUserId.HasValue && request.PrimaryAssigneeUserId.Value != actorId && !canAssign)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to assign work items to other members.");

        if (request.ReviewerUserId.HasValue && !canSelectReviewer)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to select reviewers.");

        if (request.AcceptanceOwnerUserId.HasValue && !canSelectAcceptanceOwner)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to select acceptance owners.");

        if (request.EstimatedEffort.HasValue && !canManageEstimates)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to set official planned effort estimates.");

        if ((request.MilestoneId.HasValue || request.SprintId.HasValue || request.ParentWorkItemId.HasValue ||
             request.StartDate.HasValue || request.DueDate.HasValue || request.IsInApprovedPlan == true) && !canManagePlanScope)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to assign work items to official plan scope, milestones, or planned dates.");

        var isCodeType = type is not (WorkItemType.Asset or WorkItemType.Documentation);
        if (mode == WorkItemWorkflowMode.Lightweight && isCodeType && !canManageGovernance)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Only maintainers or project owners may configure lightweight workflow for code work item types.");

        if (request.AcceptanceCriteria is { Count: > 0 } && !canManageGovernance)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to define official acceptance criteria.");

        // Validate assignees/reviewers/acceptance owners eligibility and same-project references.
        if (request.PrimaryAssigneeUserId.HasValue && !await IsActiveProjectMemberAsync(projectId, request.PrimaryAssigneeUserId.Value, ct))
            return ApplicationError.Validation("VALIDATION_ERROR", "Primary assignee must be an active member of this project.");
        if (request.ReviewerUserId.HasValue && !await IsEligibleReviewerAsync(projectId, request.ReviewerUserId.Value, ct))
            return ApplicationError.Validation("VALIDATION_ERROR", "Reviewer must be an active project member with review permission.");
        if (request.AcceptanceOwnerUserId.HasValue && !await IsEligibleAcceptanceOwnerAsync(projectId, request.AcceptanceOwnerUserId.Value, ct))
            return ApplicationError.Validation("VALIDATION_ERROR", "Acceptance owner must be an active project member with acceptance authority.");
        if (request.MilestoneId.HasValue && !await db.Milestones.AsNoTracking().AnyAsync(m => m.Id == request.MilestoneId.Value && m.ProjectId == projectId, ct))
            return ApplicationError.Validation("MILESTONE_NOT_FOUND", "Specified milestone does not belong to this project.");
        if (request.SprintId.HasValue && !await db.Sprints.AsNoTracking().AnyAsync(s => s.Id == request.SprintId.Value && s.ProjectId == projectId, ct))
            return ApplicationError.Validation("SPRINT_NOT_FOUND", "Specified sprint does not belong to this project.");
        if (request.ParentWorkItemId.HasValue && !await db.WorkItems.AsNoTracking().AnyAsync(w => w.Id == request.ParentWorkItemId.Value && w.ProjectId == projectId, ct))
            return ApplicationError.Validation("WORK_ITEM_NOT_FOUND", "Parent work item does not belong to this project.");

        var isInApprovedPlan = request.IsInApprovedPlan ?? canManagePlanScope;

        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var now = clock.UtcNow;

        // Allocate project-scoped sequential key safely.
        var seq = await db.ProjectWorkItemSequences.FirstOrDefaultAsync(s => s.ProjectId == projectId, ct);
        if (seq is null)
        {
            seq = ProjectWorkItemSequence.Create(projectId, policy.WorkItemKeyPrefix, now);
            db.ProjectWorkItemSequences.Add(seq);
        }
        else if (!string.Equals(seq.Prefix, policy.WorkItemKeyPrefix, StringComparison.Ordinal))
        {
            seq.UpdatePrefix(policy.WorkItemKeyPrefix, now);
        }

        var (num, itemKey) = seq.AllocateNext(now);

        WorkItem workItem;
        try
        {
            workItem = WorkItem.Create(
                projectId, num, itemKey, request.Title, request.Description, type, request.Priority, mode,
                actorId, request.PrimaryAssigneeUserId, request.ReviewerUserId, request.AcceptanceOwnerUserId,
                request.StartDate, request.DueDate, request.EstimatedEffort, request.EstimationUnit ?? policy.EstimationUnit,
                request.MilestoneId, request.SprintId, request.ParentWorkItemId,
                SerializeJson(request.Labels ?? []),
                SerializeJson(request.AcceptanceCriteria ?? []),
                now,
                isInApprovedPlan,
                request.EstimatedDurationDays,
                SerializeJson(request.RequiredSkills ?? []),
                SerializeJson(request.RelatedModuleKeys ?? []));
        }
        catch (ArgumentException ex)
        {
            return ApplicationError.Validation("VALIDATION_ERROR", ex.Message);
        }

        db.WorkItems.Add(workItem);
        db.WorkItemStatusHistories.Add(WorkItemStatusHistory.Create(workItem.Id, projectId, "created", WorkItem.ToApiStatus(workItem.Status), actorId, "Created", now));

        var assignedNotified = false;
        if (workItem.PrimaryAssigneeUserId.HasValue && workItem.PrimaryAssigneeUserId.Value != actorId)
        {
            var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
            var target = new CanonicalNotificationCatalog.NotificationTargetDto("work_item", orgId, projectId, workItem.Id.ToString(), workItem.Key, Tab: "overview");
            assignedNotified = await SendAuthorizedNotificationAsync(
                workItem.PrimaryAssigneeUserId.Value,
                projectId,
                "work_item_assigned",
                $"Assigned {workItem.Key}: {workItem.Title}",
                "You were assigned a new work item.",
                CanonicalNotificationCatalog.BuildCanonicalLink(target) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(workItem.Key)}",
                $"wi_assign:{workItem.Id:N}:{workItem.PrimaryAssigneeUserId.Value:N}",
                actorId,
                new Dictionary<string, string> { ["key"] = workItem.Key, ["title"] = workItem.Title },
                target,
                "start_work_item",
                ct: ct);
        }

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.WorkItemCreated, "work_item", workItem.Id, "succeeded",
            new { workItem.Key, workItem.Title, type = WorkItem.ToApiType(workItem.Type), workItem.EstimatedEffort, workItem.EstimatedDurationDays }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.WorkItemCreated, "work_item", workItem.Key, ActivityStatus.Succeeded, correlationId, null, ct);

        await db.SaveChangesAsync(ct);

        if (assignedNotified && workItem.PrimaryAssigneeUserId.HasValue)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: workItem.PrimaryAssigneeUserId.Value, ct: ct);
        await PublishRealtimeAsync("work_item.updated", projectId: projectId, ct: ct);

        return await BuildWorkItemDetailAsync(projectId, workItem, ct);
    }

    public async Task<Result<WorkItemDetailDto>> UpdateWorkItemAsync(
        Guid projectId, Guid actorId, string key, UpdateWorkItemRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsUpdate, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return ApplicationError.Conflict("WORK_ITEM_IMMUTABLE_STATE", "Completed or cancelled work items cannot be edited until reopened.");
        if (item.Version != request.ExpectedVersion)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated by another user. Reload and retry.");

        var canAssign = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, ct);
        var canSelectReviewer = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsSelectReviewer, ct);
        var canSelectAcceptanceOwner = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsSelectAcceptanceOwner, ct);
        var canManageEstimates = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageEstimates, ct) ||
                                 await HasDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, ct);
        var canManagePlanScope = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManagePlanScope, ct) ||
                                 await HasDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, ct);
        var canManageGovernance = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, ct);

        // Prevent assignment takeover: non-managers may only edit execution fields on their own assigned/reported or unassigned work.
        if (!canAssign && item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId.Value != actorId)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You cannot modify a work item assigned to another member without assignment authority.");

        var wantsUpdateAssignee = request.UpdateAssignee || request.PrimaryAssigneeUserId.HasValue;
        var wantsUpdateReviewer = request.UpdateReviewer || request.ReviewerUserId.HasValue;
        var wantsUpdateAcceptanceOwner = request.UpdateAcceptanceOwner || request.AcceptanceOwnerUserId.HasValue;
        var wantsUpdateEstimatedEffort = request.UpdateEstimatedEffort || request.EstimatedEffort.HasValue;
        var wantsUpdateMilestone = request.UpdateMilestone || request.MilestoneId.HasValue;
        var wantsUpdateSprint = request.UpdateSprint || request.SprintId.HasValue;
        var wantsUpdateStartDate = request.UpdateStartDate || request.StartDate.HasValue;
        var wantsUpdateDueDate = request.UpdateDueDate || request.DueDate.HasValue;
        var wantsUpdateParent = request.UpdateParent || request.ParentWorkItemId.HasValue;

        if (wantsUpdateAssignee && request.PrimaryAssigneeUserId != item.PrimaryAssigneeUserId)
        {
            // Developers may only self-assign an unassigned item or unassign themselves; changing another member's assignment requires WorkItemsAssign.
            var isAllowedSelfToggle =
                (item.PrimaryAssigneeUserId is null && request.PrimaryAssigneeUserId == actorId) ||
                (item.PrimaryAssigneeUserId == actorId && request.PrimaryAssigneeUserId is null);
            if (!canAssign && !isAllowedSelfToggle)
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to assign or reassign work items for other members.");
            if (request.PrimaryAssigneeUserId.HasValue && !await IsActiveProjectMemberAsync(projectId, request.PrimaryAssigneeUserId.Value, ct))
                return ApplicationError.Validation("VALIDATION_ERROR", "Assignee must be an active member of this project.");
        }

        if (wantsUpdateReviewer && request.ReviewerUserId != item.ReviewerUserId)
        {
            if (!canSelectReviewer)
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to select or change reviewers.");
            if (request.ReviewerUserId.HasValue && !await IsEligibleReviewerAsync(projectId, request.ReviewerUserId.Value, ct))
                return ApplicationError.Validation("VALIDATION_ERROR", "Reviewer must be an active project member with review permission.");
        }

        if (wantsUpdateAcceptanceOwner && request.AcceptanceOwnerUserId != item.AcceptanceOwnerUserId)
        {
            if (!canSelectAcceptanceOwner)
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to select or change the acceptance owner.");
            if (request.AcceptanceOwnerUserId.HasValue && !await IsEligibleAcceptanceOwnerAsync(projectId, request.AcceptanceOwnerUserId.Value, ct))
                return ApplicationError.Validation("VALIDATION_ERROR", "Acceptance owner must be an active project member with acceptance authority.");
        }

        WorkItemType? parsedType = null;
        if (!string.IsNullOrWhiteSpace(request.Type))
        {
            try { parsedType = WorkItem.ParseType(request.Type); }
            catch (ArgumentException ex) { return ApplicationError.Validation("VALIDATION_ERROR", ex.Message); }
            if (parsedType.Value != item.Type && !canManageGovernance)
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to change work item type.");
        }

        WorkItemWorkflowMode? parsedMode = null;
        if (!string.IsNullOrWhiteSpace(request.WorkflowMode))
        {
            parsedMode = request.WorkflowMode.Trim().ToLowerInvariant() switch
            {
                "lightweight" => WorkItemWorkflowMode.Lightweight,
                "code_review" or "codereview" => WorkItemWorkflowMode.CodeReview,
                _ => null
            };
            if (parsedMode is null)
                return ApplicationError.Validation("VALIDATION_ERROR", "WorkflowMode must be code_review or lightweight.");
            if (parsedMode.Value != item.WorkflowMode && !canManageGovernance)
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to change work item workflow mode.");
        }

        if (request.AcceptanceCriteria is not null && !canManageGovernance)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to modify official acceptance criteria.");

        if (wantsUpdateEstimatedEffort && request.EstimatedEffort != item.EstimatedEffort && !canManageEstimates)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to modify official planned effort estimates.");

        var wantsUpdateDuration = request.UpdateEstimatedDurationDays || request.EstimatedDurationDays.HasValue;
        var durationMutated = wantsUpdateDuration && request.EstimatedDurationDays != item.EstimatedDurationDays;
        if (durationMutated && !canManageEstimates && !canManagePlanScope)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to modify planned duration estimates.");

        var planScopeMutation =
            (request.ExcludeFromProgress.HasValue && request.ExcludeFromProgress.Value != item.ExcludeFromProgress) ||
            (request.IsInApprovedPlan.HasValue && request.IsInApprovedPlan.Value != item.IsInApprovedPlan) ||
            (wantsUpdateMilestone && request.MilestoneId != item.MilestoneId) ||
            (wantsUpdateSprint && request.SprintId != item.SprintId) ||
            (wantsUpdateStartDate && request.StartDate != item.StartDate) ||
            (wantsUpdateDueDate && request.DueDate != item.DueDate) ||
            (wantsUpdateParent && request.ParentWorkItemId != item.ParentWorkItemId);

        if (planScopeMutation && !canManagePlanScope)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to modify planned scope, milestones, dates, parent hierarchy, or progress exclusions.");

        // Validate cross-project foreign key ownership on update (Section 8).
        if (wantsUpdateMilestone && request.MilestoneId.HasValue &&
            !await db.Milestones.AsNoTracking().AnyAsync(m => m.Id == request.MilestoneId.Value && m.ProjectId == projectId, ct))
            return ApplicationError.Validation("MILESTONE_NOT_FOUND", "Specified milestone does not belong to this project.");
        if (wantsUpdateSprint && request.SprintId.HasValue &&
            !await db.Sprints.AsNoTracking().AnyAsync(s => s.Id == request.SprintId.Value && s.ProjectId == projectId, ct))
            return ApplicationError.Validation("SPRINT_NOT_FOUND", "Specified sprint does not belong to this project.");
        if (wantsUpdateParent && request.ParentWorkItemId.HasValue)
        {
            if (request.ParentWorkItemId.Value == item.Id)
                return ApplicationError.Conflict("WORK_ITEM_DEPENDENCY_CYCLE", "A work item cannot be its own parent.");
            if (!await db.WorkItems.AsNoTracking().AnyAsync(w => w.Id == request.ParentWorkItemId.Value && w.ProjectId == projectId, ct))
                return ApplicationError.Validation("WORK_ITEM_NOT_FOUND", "Parent work item does not belong to this project.");
            if (await WouldCreateParentCycleAsync(projectId, item.Id, request.ParentWorkItemId.Value, ct))
                return ApplicationError.Conflict("WORK_ITEM_DEPENDENCY_CYCLE", "Setting this parent would create a circular parent-child hierarchy.");
        }

        // Require documented change reason when altering official scope/estimates/dates on a baselined plan.
        var altersBaselinedScope = planScopeMutation ||
            (wantsUpdateEstimatedEffort && request.EstimatedEffort != item.EstimatedEffort) ||
            durationMutated;
        if (altersBaselinedScope && string.IsNullOrWhiteSpace(request.ChangeReason))
        {
            var hasApprovedBaseline = await db.ProjectPlans.AsNoTracking()
                .AnyAsync(p => p.ProjectId == projectId && p.ApprovedBaselineVersionNumber != null, ct);
            if (hasApprovedBaseline)
                return ApplicationError.Validation("PLAN_CHANGE_REASON_REQUIRED", "A documented change reason is required when modifying planned scope, estimates, or dates after a baseline is approved.");
        }

        var prevAssignee = item.PrimaryAssigneeUserId;
        var prevDueDate = item.DueDate;
        var prevSnapshot = new
        {
            item.WorkflowMode,
            item.PrimaryAssigneeUserId,
            item.ReviewerUserId,
            item.AcceptanceOwnerUserId,
            item.EstimatedEffort,
            item.EstimatedDurationDays,
            item.ExcludeFromProgress,
            item.IsInApprovedPlan,
            item.MilestoneId,
            item.StartDate,
            item.DueDate
        };
        var now = clock.UtcNow;
        try
        {
            item.UpdateDetails(
                request.Title, request.Description, parsedType, request.Priority, parsedMode,
                request.PrimaryAssigneeUserId, wantsUpdateAssignee,
                request.ReviewerUserId, wantsUpdateReviewer,
                request.AcceptanceOwnerUserId, wantsUpdateAcceptanceOwner,
                request.StartDate, wantsUpdateStartDate,
                request.DueDate, wantsUpdateDueDate,
                request.EstimatedEffort, wantsUpdateEstimatedEffort,
                request.MilestoneId, wantsUpdateMilestone,
                request.SprintId, wantsUpdateSprint,
                request.ParentWorkItemId, wantsUpdateParent,
                request.Labels is not null ? SerializeJson(request.Labels) : null,
                request.AcceptanceCriteria is not null ? SerializeJson(request.AcceptanceCriteria) : null,
                request.ExcludeFromProgress,
                request.BoardColumnOrder,
                request.ExpectedVersion,
                now,
                request.IsInApprovedPlan,
                request.EstimatedDurationDays,
                wantsUpdateDuration,
                request.RequiredSkills is not null ? SerializeJson(request.RequiredSkills) : null,
                request.RelatedModuleKeys is not null ? SerializeJson(request.RelatedModuleKeys) : null);
        }
        catch (ArgumentException ex)
        {
            return ApplicationError.Validation("VALIDATION_ERROR", ex.Message);
        }

        // Supersede stale deadline reminders whenever DueDate changes.
        if (wantsUpdateDueDate && item.DueDate != prevDueDate)
            await SupersedeStaleDeadlineRemindersAsync(projectId, item.Id, ct);

        var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
        var wiTarget = new CanonicalNotificationCatalog.NotificationTargetDto("work_item", orgId, projectId, item.Id.ToString(), item.Key, Tab: "overview");
        var notifiedUsers = new List<Guid>();
        if (wantsUpdateAssignee && item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId != prevAssignee && item.PrimaryAssigneeUserId != actorId)
        {
            var ev = prevAssignee.HasValue ? "work_item_reassigned" : "work_item_assigned";
            if (await SendAuthorizedNotificationAsync(
                item.PrimaryAssigneeUserId.Value,
                projectId,
                ev,
                $"{(prevAssignee.HasValue ? "Reassigned" : "Assigned")} {item.Key}: {item.Title}",
                "You are now the primary assignee for this work item.",
                CanonicalNotificationCatalog.BuildCanonicalLink(wiTarget) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(item.Key)}",
                $"wi_assign:{item.Id:N}:{item.PrimaryAssigneeUserId.Value:N}:{item.Version}",
                actorId,
                new Dictionary<string, string> { ["key"] = item.Key, ["title"] = item.Title },
                wiTarget,
                "start_work_item",
                ct: ct))
            {
                notifiedUsers.Add(item.PrimaryAssigneeUserId.Value);
            }
        }
        if (wantsUpdateAssignee && prevAssignee.HasValue && prevAssignee != item.PrimaryAssigneeUserId && prevAssignee != actorId)
        {
            if (await SendAuthorizedNotificationAsync(
                prevAssignee.Value,
                projectId,
                "work_item_unassigned",
                $"Unassigned {item.Key}: {item.Title}",
                "You are no longer assigned to this work item.",
                CanonicalNotificationCatalog.BuildCanonicalLink(wiTarget) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(item.Key)}",
                $"wi_unassign:{item.Id:N}:{prevAssignee.Value:N}:{item.Version}",
                actorId,
                new Dictionary<string, string> { ["key"] = item.Key, ["title"] = item.Title },
                wiTarget,
                ct: ct))
            {
                notifiedUsers.Add(prevAssignee.Value);
            }
        }

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.WorkItemUpdated, "work_item", item.Id, "succeeded",
            new
            {
                item.Key,
                request.ChangeReason,
                before = prevSnapshot,
                after = new
                {
                    item.WorkflowMode,
                    item.PrimaryAssigneeUserId,
                    item.ReviewerUserId,
                    item.AcceptanceOwnerUserId,
                    item.EstimatedEffort,
                    item.EstimatedDurationDays,
                    item.ExcludeFromProgress,
                    item.IsInApprovedPlan,
                    item.MilestoneId,
                    item.StartDate,
                    item.DueDate
                }
            }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.WorkItemUpdated, "work_item", item.Key, ActivityStatus.Succeeded, correlationId, null, ct);

        await db.SaveChangesAsync(ct);

        foreach (var uid in notifiedUsers.Distinct())
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: uid, ct: ct);
        await PublishRealtimeAsync("work_item.updated", projectId: projectId, ct: ct);

        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDetailDto>> TransitionWorkItemAsync(
        Guid projectId, Guid actorId, string key, TransitionWorkItemRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsTransition, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (item.Version != request.ExpectedVersion)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item version is stale. Reload and retry.");

        WorkItemStatus target;
        try { target = WorkItem.ParseStatus(request.ToStatus); }
        catch (ArgumentException ex) { return ApplicationError.Validation("WORK_ITEM_TRANSITION_INVALID", ex.Message); }

        // Enforce explicit role/gate boundaries (Sections 2 & 3):
        // - Moving to Done MUST use the canonical acceptance endpoint (never a Kanban transition bypass!).
        if (target == WorkItemStatus.Done)
        {
            return ApplicationError.Conflict(
                "WORK_ITEM_ACCEPTANCE_REQUIRED",
                "Moving a work item to Done requires the canonical acceptance operation with verified delivery evidence.");
        }

        // - Cancelling planned work requires explicit cancel or planning permission plus a documented reason.
        if (target == WorkItemStatus.Cancelled)
        {
            var canCancel = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsCancel, ct) ||
                            await HasDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, ct);
            if (!canCancel)
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to cancel planned work items.");
            if (string.IsNullOrWhiteSpace(request.Reason))
                return ApplicationError.Validation("VALIDATION_ERROR", "A documented reason is required when cancelling a work item.");
        }

        // - Reopening Done/Cancelled work via transition requires acceptance or management authority plus a reason.
        if (item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
        {
            var canReopen = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAccept, ct) ||
                            await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsCancel, ct);
            if (!canReopen)
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Reopening accepted or cancelled work requires acceptance or management authority.");
            if (string.IsNullOrWhiteSpace(request.Reason))
                return ApplicationError.Validation("VALIDATION_ERROR", "A documented reason is required to reopen accepted or cancelled work.");
        }

        // - Prevent non-managers from transitioning another member's actively assigned work (except Reviewer requesting changes / moving review).
        var canAssign = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, ct);
        var isReviewerAction = (target is WorkItemStatus.ChangesRequested or WorkItemStatus.AwaitingAcceptance) &&
                               await HasDeliveryPermissionAsync(actorId, projectId, Permissions.ReviewsApprove, ct);
        if (!canAssign && !isReviewerAction && item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId.Value != actorId)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You cannot transition a work item assigned to another member.");

        // Prevent moving blocked work into InReview / AwaitingAcceptance without resolving blockers.
        if (item.IsBlocked && target is WorkItemStatus.InReview or WorkItemStatus.AwaitingAcceptance)
        {
            return ApplicationError.Conflict("WORK_ITEM_TRANSITION_INVALID", $"Work item is blocked: {item.BlockedReason ?? "Resolve blocking dependencies first."}");
        }

        var now = clock.UtcNow;
        WorkItemStatus previous;
        try
        {
            previous = item.TransitionTo(target, request.ExpectedVersion, now, null);
        }
        catch (InvalidOperationException ex)
        {
            return ApplicationError.Conflict("WORK_ITEM_TRANSITION_INVALID", ex.Message);
        }

        if (request.BoardColumnOrder.HasValue)
        {
            // Keep explicit board ordering when dragged in Kanban.
            item.UpdateDetails(null, null, null, null, null, null, false, null, false, null, false,
                null, false, null, false, null, false, null, false, null, false, null, false,
                null, null, null, request.BoardColumnOrder.Value, item.Version, now);
        }

        db.WorkItemStatusHistories.Add(WorkItemStatusHistory.Create(
            item.Id, projectId, WorkItem.ToApiStatus(previous), WorkItem.ToApiStatus(target), actorId, request.Reason, now));

        if (previous == WorkItemStatus.Done)
        {
            db.WorkItemAcceptances.Add(WorkItemAcceptance.Create(
                projectId, item.Id, AcceptanceAction.Reopened, actorId, null, null, "{}", request.Reason ?? "Reopened", now));
        }

        if (target == WorkItemStatus.Cancelled)
            await SupersedeStaleDeadlineRemindersAsync(projectId, item.Id, ct);

        // Notify relevant roles on key workflow gates.
        var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
        var wiTarget = new CanonicalNotificationCatalog.NotificationTargetDto(
            "work_item", orgId, projectId, item.Id.ToString(), item.Key,
            Tab: target == WorkItemStatus.AwaitingAcceptance ? "acceptance" : "overview");
        var notifiedUsers = new List<Guid>();
        if (target == WorkItemStatus.AwaitingAcceptance)
        {
            var targetOwner = item.AcceptanceOwnerUserId ?? await db.ProjectMembers.AsNoTracking()
                .Where(m => m.ProjectId == projectId && m.Role == ProjectRole.ProjectOwner && m.Status == MembershipStatus.Active)
                .Select(m => (Guid?)m.UserId).FirstOrDefaultAsync(ct);
            if (targetOwner.HasValue && targetOwner.Value != actorId)
            {
                if (await SendAuthorizedNotificationAsync(
                    targetOwner.Value, projectId, "work_item_awaiting_acceptance",
                    $"Acceptance requested: {item.Key}",
                    item.Title,
                    CanonicalNotificationCatalog.BuildCanonicalLink(wiTarget) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(item.Key)}",
                    $"wi_accept_req:{item.Id:N}:{item.Version}",
                    actorId,
                    new Dictionary<string, string> { ["key"] = item.Key, ["title"] = item.Title },
                    wiTarget,
                    "accept_work_item",
                    ct: ct))
                {
                    notifiedUsers.Add(targetOwner.Value);
                }
            }
        }
        else if (target == WorkItemStatus.ChangesRequested && item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId != actorId)
        {
            if (await SendAuthorizedNotificationAsync(
                item.PrimaryAssigneeUserId.Value, projectId, "work_item_changes_requested",
                $"Changes requested on {item.Key}",
                request.Reason ?? item.Title,
                CanonicalNotificationCatalog.BuildCanonicalLink(wiTarget) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(item.Key)}",
                $"wi_changes:{item.Id:N}:{item.Version}",
                actorId,
                new Dictionary<string, string> { ["key"] = item.Key, ["title"] = item.Title },
                wiTarget,
                "address_changes",
                ct: ct))
            {
                notifiedUsers.Add(item.PrimaryAssigneeUserId.Value);
            }
        }

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.WorkItemTransitioned, "work_item", item.Id, "succeeded",
            new { item.Key, from = WorkItem.ToApiStatus(previous), to = WorkItem.ToApiStatus(target), request.Reason }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.WorkItemTransitioned, "work_item", item.Key, ActivityStatus.Succeeded, correlationId, null, ct);

        await db.SaveChangesAsync(ct);

        // Automatically recalculate readiness of dependent tasks when a blocking task completes (Part 12).
        var unblockedAssignees = await RecalculateDependentBlockedStatesAsync(projectId, item.Id, ct);
        notifiedUsers.AddRange(unblockedAssignees);

        foreach (var uid in notifiedUsers.Distinct())
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: uid, ct: ct);
        await PublishRealtimeAsync("work_item.updated", projectId: projectId, ct: ct);

        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDetailDto>> AddWorkItemDependencyAsync(
        Guid projectId, Guid actorId, string key, AddWorkItemDependencyRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsUpdate, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var source = await FindWorkItemAsync(projectId, key, ct);
        var target = await FindWorkItemAsync(projectId, request.TargetWorkItemKey, ct);
        if (source is null || target is null)
            return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found in this project.");
        if (source.Id == target.Id)
            return ApplicationError.Conflict("WORK_ITEM_DEPENDENCY_CYCLE", "A work item cannot depend on itself.");
        if (source.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled || target.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return ApplicationError.Conflict("WORK_ITEM_IMMUTABLE_STATE", "Dependencies cannot be modified on completed or cancelled work items.");

        var canGovern = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, ct) ||
                        await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManagePlanScope, ct) ||
                        await HasDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, ct);
        var canAssign = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, ct);
        if (!canGovern && !canAssign &&
            ((source.PrimaryAssigneeUserId.HasValue && source.PrimaryAssigneeUserId.Value != actorId) ||
             (target.PrimaryAssigneeUserId.HasValue && target.PrimaryAssigneeUserId.Value != actorId)))
        {
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You cannot modify dependencies on work items assigned to another member without governance or assignment authority.");
        }

        if (request.ExpectedVersion.HasValue && source.Version != request.ExpectedVersion.Value)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");

        var relType = (request.RelationType ?? string.Empty).Trim().ToLowerInvariant().Replace("-", "_") switch
        {
            "blocks" => WorkItemDependencyType.Blocks,
            "relates_to" or "relatesto" => WorkItemDependencyType.RelatesTo,
            "duplicates" => WorkItemDependencyType.Duplicates,
            _ => (WorkItemDependencyType?)null
        };
        if (relType is null)
            return ApplicationError.Validation("VALIDATION_ERROR", "RelationType must be blocks, relates_to, or duplicates.");

        var exists = await db.WorkItemDependencies.AsNoTracking().AnyAsync(
            d => d.SourceWorkItemId == source.Id && d.TargetWorkItemId == target.Id && d.RelationType == relType.Value, ct);
        if (exists)
            return await BuildWorkItemDetailAsync(projectId, source, ct);

        if (relType == WorkItemDependencyType.Blocks && await WouldCreateBlockingCycleAsync(projectId, source.Id, target.Id, ct))
            return ApplicationError.Conflict("WORK_ITEM_DEPENDENCY_CYCLE", $"Adding '{source.Key} blocks {target.Key}' would create a cyclic blocking dependency.");

        var now = clock.UtcNow;
        db.WorkItemDependencies.Add(WorkItemDependency.Create(projectId, source.Id, target.Id, relType.Value, actorId, now));
        source.TouchVersion(now);
        if (relType == WorkItemDependencyType.Blocks)
        {
            target.TouchVersion(now);
            target.UpdateBlockedState(true, $"Blocked by {source.Key}", now);
        }

        await audit.WriteAuditAsync(actorId, projectId, "work_item.dependency_added", "work_item", source.Id, "succeeded",
            new { sourceKey = source.Key, targetKey = target.Key, relationType = relType.Value.ToString(), request.Reason }, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");
        }

        if (relType == WorkItemDependencyType.Blocks)
        {
            await RecalculateSingleBlockedStateAsync(projectId, target, ct);
            await db.SaveChangesAsync(ct);
        }

        await PublishRealtimeAsync("work_item.updated", projectId: projectId, ct: ct);
        return await BuildWorkItemDetailAsync(projectId, source, ct);
    }

    public async Task<Result<WorkItemDetailDto>> RemoveWorkItemDependencyAsync(
        Guid projectId, Guid actorId, string key, Guid dependencyId, string correlationId, string? reason = null, int? expectedVersion = null, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsUpdate, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return ApplicationError.Conflict("WORK_ITEM_IMMUTABLE_STATE", "Dependencies cannot be modified on completed or cancelled work items.");
        if (expectedVersion.HasValue && item.Version != expectedVersion.Value)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");

        var dep = await db.WorkItemDependencies.FirstOrDefaultAsync(
            d => d.Id == dependencyId && d.ProjectId == projectId && (d.SourceWorkItemId == item.Id || d.TargetWorkItemId == item.Id), ct);
        if (dep is null) return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Dependency was not found.");

        var canGovern = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, ct) ||
                        await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManagePlanScope, ct) ||
                        await HasDeliveryPermissionAsync(actorId, projectId, Permissions.PlansManage, ct);
        var canAssign = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, ct);

        // Removing a blocking dependency directly relaxes acceptance gates: requires governance/plan-scope authority and documented reason.
        if (dep.RelationType == WorkItemDependencyType.Blocks)
        {
            if (!canGovern)
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Removing blocking dependencies requires governance or plan-scope authority.");
            if (string.IsNullOrWhiteSpace(reason))
                return ApplicationError.Validation("CHANGE_REASON_REQUIRED", "A documented reason is required when removing a blocking dependency.");
        }
        else if (!canGovern && !canAssign && item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId.Value != actorId)
        {
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You cannot modify dependencies on another member's work item.");
        }

        var affectedTargetId = dep.TargetWorkItemId;
        var affectedTarget = await db.WorkItems.FirstOrDefaultAsync(w => w.Id == affectedTargetId && w.ProjectId == projectId, ct);
        if (affectedTarget?.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return ApplicationError.Conflict("WORK_ITEM_IMMUTABLE_STATE", "Dependencies cannot be modified on completed or cancelled work items.");

        var now = clock.UtcNow;
        db.WorkItemDependencies.Remove(dep);
        item.TouchVersion(now);
        if (affectedTarget is not null && affectedTarget.Id != item.Id)
            affectedTarget.TouchVersion(now);

        await audit.WriteAuditAsync(actorId, projectId, "work_item.dependency_removed", "work_item", item.Id, "succeeded",
            new { item.Key, dependencyId, dep.SourceWorkItemId, dep.TargetWorkItemId, relationType = dep.RelationType.ToString(), reason }, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");
        }

        if (affectedTarget is not null)
        {
            await RecalculateSingleBlockedStateAsync(projectId, affectedTarget, ct);
            await db.SaveChangesAsync(ct);
        }

        await PublishRealtimeAsync("work_item.updated", projectId: projectId, ct: ct);
        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDetailDto>> AddChecklistItemAsync(Guid projectId, Guid actorId, string key, AddWorkItemChecklistRequestDto request, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsUpdate, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > 300)
            return ApplicationError.Validation("VALIDATION_ERROR", "Checklist title is required (1-300 chars).");

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return ApplicationError.Conflict("WORK_ITEM_IMMUTABLE_STATE", "Checklist items cannot be modified on completed or cancelled work items.");

        var canGovern = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, ct) ||
                        await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAccept, ct);
        var canAssign = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, ct);
        if (!canGovern && !canAssign && item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId.Value != actorId)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You cannot modify checklist entries on another member's assigned work item.");

        if (request.ExpectedVersion.HasValue && item.Version != request.ExpectedVersion.Value)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");

        var now = clock.UtcNow;
        var maxOrder = await db.WorkItemChecklistItems.Where(c => c.WorkItemId == item.Id).Select(c => (int?)c.SortOrder).MaxAsync(ct) ?? 0;
        var entry = WorkItemChecklistItem.Create(item.Id, request.Title, maxOrder + 1);
        db.WorkItemChecklistItems.Add(entry);
        item.TouchVersion(now);

        await audit.WriteAuditAsync(actorId, projectId, "work_item.checklist_added", "work_item", item.Id, "succeeded",
            new { item.Key, checklistItemId = entry.Id, entry.Title, request.Reason }, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");
        }

        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDetailDto>> UpdateChecklistItemAsync(Guid projectId, Guid actorId, string key, Guid checklistItemId, UpdateWorkItemChecklistRequestDto request, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsUpdate, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return ApplicationError.Conflict("WORK_ITEM_IMMUTABLE_STATE", "Checklist items cannot be modified on completed or cancelled work items.");

        var entry = await db.WorkItemChecklistItems.FirstOrDefaultAsync(c => c.Id == checklistItemId && c.WorkItemId == item.Id, ct);
        if (entry is null) return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Checklist item was not found.");

        var canGovern = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, ct) ||
                        await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAccept, ct);
        var canAssign = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, ct);

        if (!canGovern && !canAssign && item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId.Value != actorId)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You cannot modify checklist entries on another member's assigned work item.");

        var wantsRename = !string.IsNullOrWhiteSpace(request.Title) && !string.Equals(request.Title.Trim(), entry.Title, StringComparison.Ordinal);
        if (wantsRename)
        {
            if (!canGovern)
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Renaming mandatory acceptance checklist requirements requires governance authority.");
            if (string.IsNullOrWhiteSpace(request.Reason))
                return ApplicationError.Validation("CHANGE_REASON_REQUIRED", "A documented reason is required when modifying checklist requirement text.");
        }

        if (request.ExpectedVersion.HasValue && item.Version != request.ExpectedVersion.Value)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");

        var prevTitle = entry.Title;
        var prevCompleted = entry.IsCompleted;
        var now = clock.UtcNow;
        if (wantsRename) entry.Rename(request.Title!);
        if (request.IsCompleted.HasValue) entry.Toggle(request.IsCompleted.Value, actorId, now);
        item.TouchVersion(now);

        await audit.WriteAuditAsync(actorId, projectId, "work_item.checklist_updated", "work_item", item.Id, "succeeded",
            new { item.Key, checklistItemId, prevTitle, newTitle = entry.Title, prevCompleted, newCompleted = entry.IsCompleted, request.Reason }, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");
        }

        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDetailDto>> DeleteChecklistItemAsync(Guid projectId, Guid actorId, string key, Guid checklistItemId, string? reason = null, int? expectedVersion = null, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        if (string.IsNullOrWhiteSpace(reason))
            return ApplicationError.Validation("CHANGE_REASON_REQUIRED", "A documented reason is required when deleting a mandatory acceptance checklist item.");

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return ApplicationError.Conflict("WORK_ITEM_IMMUTABLE_STATE", "Checklist items cannot be deleted on completed or cancelled work items.");
        if (expectedVersion.HasValue && item.Version != expectedVersion.Value)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");

        var entry = await db.WorkItemChecklistItems.FirstOrDefaultAsync(c => c.Id == checklistItemId && c.WorkItemId == item.Id, ct);
        if (entry is null) return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Checklist item was not found.");

        var now = clock.UtcNow;
        var deletedTitle = entry.Title;
        db.WorkItemChecklistItems.Remove(entry);
        item.TouchVersion(now);

        await audit.WriteAuditAsync(actorId, projectId, "work_item.checklist_deleted", "work_item", item.Id, "succeeded",
            new { item.Key, checklistItemId, deletedTitle, reason = reason.Trim() }, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");
        }

        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDetailDto>> LogWorkItemEffortAsync(Guid projectId, Guid actorId, string key, LogWorkItemEffortRequestDto request, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsUpdate, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;
        if (request.Amount <= 0 || request.Amount > 1000)
            return ApplicationError.Validation("VALIDATION_ERROR", "Effort amount must be > 0 and <= 1000.");

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return ApplicationError.Conflict("WORK_ITEM_IMMUTABLE_STATE", "Effort cannot be logged on completed or cancelled work items.");

        var now = clock.UtcNow;
        var logDate = request.LoggedDate ?? DateOnly.FromDateTime(now.UtcDateTime);
        db.WorkItemEffortLogs.Add(WorkItemEffortLog.Create(item.Id, projectId, actorId, request.Amount, request.Unit, logDate, request.Notes, now));
        await db.SaveChangesAsync(ct);
        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDetailDto>> AddWorkItemGitLinkAsync(
        Guid projectId, Guid actorId, string key, AddWorkItemGitLinkRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsUpdate, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return ApplicationError.Conflict("WORK_ITEM_IMMUTABLE_STATE", "Git links cannot be modified on completed or cancelled work items.");

        var canGovern = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, ct) ||
                        await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAccept, ct);
        var canAssign = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, ct);
        if (!canGovern && !canAssign && item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId.Value != actorId)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You cannot modify delivery evidence on another member's assigned work item.");

        if (request.ExpectedVersion.HasValue && item.Version != request.ExpectedVersion.Value)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");

        var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
        if (repo is null) return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is not connected.");

        var targetType = (request.TargetType ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "branch" => WorkItemGitLinkTargetType.Branch,
            "commit" => WorkItemGitLinkTargetType.Commit,
            "pull_request" or "pr" => WorkItemGitLinkTargetType.PullRequest,
            _ => (WorkItemGitLinkTargetType?)null
        };
        if (targetType is null)
            return ApplicationError.Validation("VALIDATION_ERROR", "TargetType must be branch, commit, or pull_request.");

        string? normalizedBranch = string.IsNullOrWhiteSpace(request.BranchName) ? null : request.BranchName.Trim();
        string? normalizedSha = string.IsNullOrWhiteSpace(request.CommitSha) ? null : request.CommitSha.Trim().ToLowerInvariant();
        Guid? validatedPrId = null;

        // Server-side validation of every manually linked Git artifact and its relationship to the work item.
        if (targetType == WorkItemGitLinkTargetType.PullRequest)
        {
            if (!request.PullRequestId.HasValue)
                return ApplicationError.Validation("VALIDATION_ERROR", "PullRequestId is required when linking a pull request.");
            var pr = await db.PullRequests.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == request.PullRequestId.Value && p.ProjectId == projectId && p.RepositoryId == repo.Id, ct);
            if (pr is null)
                return ApplicationError.NotFound("PULL_REQUEST_NOT_FOUND", "Pull request was not found in this project's repository.");

            // Validate relationship between the work item and the pull request for non-governance proposers.
            if (!canGovern)
            {
                var mentionsKey =
                    pr.Title.Contains(item.Key, StringComparison.OrdinalIgnoreCase) ||
                    (pr.Description?.Contains(item.Key, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    pr.SourceBranch.Contains(item.Key, StringComparison.OrdinalIgnoreCase);
                var sharesLinkedBranch = await db.WorkItemGitLinks.AsNoTracking().AnyAsync(
                    l => l.WorkItemId == item.Id && l.RepositoryId == repo.Id && l.BranchName == pr.SourceBranch, ct);
                var authoredByParticipant =
                    pr.AuthorUserId.HasValue &&
                    (pr.AuthorUserId.Value == actorId || (item.PrimaryAssigneeUserId.HasValue && pr.AuthorUserId.Value == item.PrimaryAssigneeUserId.Value));

                if (!mentionsKey && !sharesLinkedBranch && !authoredByParticipant)
                    return ApplicationError.Validation("VALIDATION_ERROR",
                        $"Pull request #{pr.ProviderPrNumber} has no verified relationship to {item.Key}. Reference {item.Key} in the branch/PR or have a governance owner link it with a documented reason.");
            }

            validatedPrId = pr.Id;
            normalizedBranch ??= pr.SourceBranch;
            normalizedSha ??= pr.MergeCommitSha ?? pr.HeadCommitSha;
        }
        else if (targetType == WorkItemGitLinkTargetType.Commit)
        {
            if (string.IsNullOrWhiteSpace(normalizedSha) || !RepositoryInput.ValidSha(normalizedSha))
                return ApplicationError.Validation("REPOSITORY_REF_INVALID", "CommitSha must be a valid 40-character hexadecimal SHA.");
            if (!await CommitExistsInRepositoryAsync(repo, normalizedSha, ct))
                return ApplicationError.NotFound("COMMIT_NOT_FOUND", "Specified commit SHA does not exist in this project's repository.");

            if (!canGovern)
            {
                var commitRow = await db.GitCommits.AsNoTracking()
                    .FirstOrDefaultAsync(c => c.RepositoryId == repo.Id && c.Hash == normalizedSha, ct);
                var mentionsKey = commitRow?.Message?.Contains(item.Key, StringComparison.OrdinalIgnoreCase) ?? false;
                var linkedBranchNames = await db.WorkItemGitLinks.AsNoTracking()
                    .Where(l => l.WorkItemId == item.Id && l.RepositoryId == repo.Id && l.BranchName != null)
                    .Select(l => l.BranchName!)
                    .Distinct()
                    .ToListAsync(ct);
                var candidatePrs = await db.PullRequests.AsNoTracking()
                    .Where(p => p.ProjectId == projectId && p.RepositoryId == repo.Id &&
                                (p.HeadCommitSha == normalizedSha || p.MergeCommitSha == normalizedSha))
                    .Select(p => new { p.SourceBranch, p.Title, p.AuthorUserId })
                    .ToListAsync(ct);
                var linkedPrMatches = candidatePrs.Any(p =>
                    linkedBranchNames.Contains(p.SourceBranch) ||
                    p.Title.Contains(item.Key, StringComparison.OrdinalIgnoreCase) ||
                    (p.AuthorUserId.HasValue && (p.AuthorUserId.Value == actorId || p.AuthorUserId == item.PrimaryAssigneeUserId)));

                if (!mentionsKey && !linkedPrMatches && (normalizedBranch is null || !linkedBranchNames.Contains(normalizedBranch)))
                    return ApplicationError.Validation("VALIDATION_ERROR",
                        $"Commit {normalizedSha[..8]} has no verified relationship to {item.Key}. Reference {item.Key} in the commit message or associate it with a linked branch/PR.");
            }
        }
        else if (targetType == WorkItemGitLinkTargetType.Branch)
        {
            if (string.IsNullOrWhiteSpace(normalizedBranch) || !RepositoryInput.ValidBranch(normalizedBranch))
                return ApplicationError.Validation("REPOSITORY_REF_INVALID", "BranchName is invalid.");
            if (!await BranchExistsInRepositoryAsync(repo, normalizedBranch, ct))
                return ApplicationError.NotFound("BRANCH_NOT_FOUND", "Specified branch does not exist in this project's repository.");

            if (!canGovern)
            {
                var mentionsKey = normalizedBranch.Contains(item.Key, StringComparison.OrdinalIgnoreCase);
                var branchPrs = await db.PullRequests.AsNoTracking()
                    .Where(p => p.ProjectId == projectId && p.RepositoryId == repo.Id && p.SourceBranch == normalizedBranch)
                    .Select(p => new { p.Title, p.AuthorUserId })
                    .ToListAsync(ct);
                var matchesLinkedPr = branchPrs.Any(p =>
                    p.Title.Contains(item.Key, StringComparison.OrdinalIgnoreCase) ||
                    (p.AuthorUserId.HasValue && (p.AuthorUserId.Value == actorId || p.AuthorUserId == item.PrimaryAssigneeUserId)));
                if (!mentionsKey && !matchesLinkedPr)
                    return ApplicationError.Validation("VALIDATION_ERROR",
                        $"Branch '{normalizedBranch}' has no verified relationship to {item.Key}. Include {item.Key} in the branch name or create it from the work item.");
            }
        }

        // Only governance / acceptance roles may designate or change mandatory delivery evidence.
        // Developers may propose Git/PR links as informational (IsDeliveryEvidence = false) for governance approval.
        if (request.IsDeliveryEvidence && !canGovern)
        {
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN",
                "Designating mandatory delivery evidence requires governance authority. Submit proposed evidence with isDeliveryEvidence=false for governance approval.");
        }

        var existingLink = targetType == WorkItemGitLinkTargetType.PullRequest && validatedPrId.HasValue
            ? await db.WorkItemGitLinks.FirstOrDefaultAsync(l =>
                l.WorkItemId == item.Id && l.RepositoryId == repo.Id &&
                l.TargetType == WorkItemGitLinkTargetType.PullRequest && l.PullRequestId == validatedPrId.Value, ct)
            : await db.WorkItemGitLinks.FirstOrDefaultAsync(l =>
                l.WorkItemId == item.Id && l.RepositoryId == repo.Id && l.TargetType == targetType.Value &&
                l.BranchName == normalizedBranch && l.CommitSha == normalizedSha && l.PullRequestId == validatedPrId, ct);

        if (existingLink is not null)
        {
            if (existingLink.IsDeliveryEvidence == request.IsDeliveryEvidence)
                return await BuildWorkItemDetailAsync(projectId, item, ct);

            if (!canGovern)
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Changing delivery evidence status requires governance authority.");
            if (string.IsNullOrWhiteSpace(request.Reason))
                return ApplicationError.Validation("CHANGE_REASON_REQUIRED", "A documented reason is required when promoting or demoting delivery evidence.");

            var nowPromote = clock.UtcNow;
            var wasDeliveryEvidence = existingLink.IsDeliveryEvidence;
            existingLink.SetDeliveryEvidence(
                request.IsDeliveryEvidence,
                request.IsDeliveryEvidence
                    ? $"Promoted to required delivery evidence: {request.Reason.Trim()}"
                    : $"Demoted to informational reference: {request.Reason.Trim()}");
            item.TouchVersion(nowPromote);

            var auditAction = request.IsDeliveryEvidence ? "work_item.git_link_promoted" : "work_item.git_link_demoted";
            await audit.WriteAuditAsync(actorId, projectId, auditAction, "work_item", item.Id, "succeeded",
                new
                {
                    item.Key,
                    linkId = existingLink.Id,
                    targetType = targetType.Value.ToString(),
                    existingLink.BranchName,
                    existingLink.CommitSha,
                    existingLink.PullRequestId,
                    previousIsDeliveryEvidence = wasDeliveryEvidence,
                    newIsDeliveryEvidence = request.IsDeliveryEvidence,
                    reason = request.Reason.Trim()
                }, ct);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");
            }

            return await BuildWorkItemDetailAsync(projectId, item, ct);
        }

        {
            var now = clock.UtcNow;
            var link = WorkItemGitLink.Create(
                projectId, item.Id, repo.Id, targetType.Value, normalizedBranch, normalizedSha,
                validatedPrId, WorkItemGitLinkMethod.Manual,
                request.IsDeliveryEvidence
                    ? (string.IsNullOrWhiteSpace(request.Reason) ? "Governance-approved delivery evidence" : $"Governance-approved delivery evidence: {request.Reason.Trim()}")
                    : "Proposed/informational Git evidence (pending governance approval for mandatory delivery)",
                actorId, now, request.IsDeliveryEvidence);
            db.WorkItemGitLinks.Add(link);
            item.TouchVersion(now);

            await audit.WriteAuditAsync(actorId, projectId, "work_item.git_link_added", "work_item", item.Id, "succeeded",
                new { item.Key, linkId = link.Id, targetType = targetType.Value.ToString(), normalizedBranch, normalizedSha, validatedPrId, request.IsDeliveryEvidence, reason = request.Reason?.Trim() }, ct);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");
            }
        }

        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDetailDto>> RemoveWorkItemGitLinkAsync(Guid projectId, Guid actorId, string key, Guid linkId, string? reason = null, int? expectedVersion = null, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsUpdate, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return ApplicationError.Conflict("WORK_ITEM_IMMUTABLE_STATE", "Git links cannot be removed on completed or cancelled work items.");
        if (expectedVersion.HasValue && item.Version != expectedVersion.Value)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");

        var link = await db.WorkItemGitLinks.FirstOrDefaultAsync(l => l.Id == linkId && l.WorkItemId == item.Id, ct);
        if (link is null) return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Git link was not found.");

        var canGovern = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, ct) ||
                        await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAccept, ct);

        if (link.IsDeliveryEvidence)
        {
            if (!canGovern)
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Removing required delivery evidence requires governance authority.");
            if (string.IsNullOrWhiteSpace(reason))
                return ApplicationError.Validation("CHANGE_REASON_REQUIRED", "A documented reason is required when removing required delivery evidence.");
        }
        else if (!canGovern && (link.LinkedByUserId != actorId || (item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId.Value != actorId)))
        {
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You cannot remove another member's linked Git reference.");
        }

        var now = clock.UtcNow;
        db.WorkItemGitLinks.Remove(link);
        item.TouchVersion(now);

        await audit.WriteAuditAsync(actorId, projectId, "work_item.git_link_removed", "work_item", item.Id, "succeeded",
            new { item.Key, linkId, targetType = link.TargetType.ToString(), link.BranchName, link.CommitSha, link.PullRequestId, link.IsDeliveryEvidence, reason = reason?.Trim() }, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");
        }

        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDevelopmentPanelDto>> GetWorkItemDevelopmentPanelAsync(Guid projectId, Guid actorId, string key, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");

        var detail = await BuildWorkItemDetailAsync(projectId, item, ct);
        var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
        var canCreateBranch = repo is { Mode: RepositoryMode.InternalHosted } && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured &&
            await HasDeliveryPermissionAsync(actorId, projectId, Permissions.BranchesCreate, ct);

        var prIds = detail.GitLinks.Where(l => l.PullRequestId.HasValue).Select(l => l.PullRequestId!.Value).Distinct().ToList();
        var prs = prIds.Count == 0
            ? new List<PullRequestSummaryDto>()
            : await ProjectPullRequestSummariesAsync(projectId, await db.PullRequests.AsNoTracking().Where(p => prIds.Contains(p.Id)).ToListAsync(ct), ct);

        var suggested = GitWorkItemKeyParser.BuildSuggestedBranchName(item.Key, item.Title, WorkItem.ToApiType(item.Type));
        var ready = detail.AcceptanceGates.Where(g => g.Required).All(g => g.Satisfied);

        return new WorkItemDevelopmentPanelDto(
            item.Key,
            suggested,
            canCreateBranch,
            detail.GitLinks.Where(l => l.TargetType == "branch").ToList(),
            detail.GitLinks.Where(l => l.TargetType == "commit").ToList(),
            prs,
            detail.FindingLinks,
            detail.Discussions,
            detail.AcceptanceGates,
            ready);
    }

    public async Task<Result<RepositoryBranchDto>> CreateBranchFromWorkItemAsync(
        Guid projectId, Guid actorId, string key, CreateTaskBranchRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.BranchesCreate, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");

        var branchName = string.IsNullOrWhiteSpace(request.BranchName)
            ? GitWorkItemKeyParser.BuildSuggestedBranchName(item.Key, item.Title, WorkItem.ToApiType(item.Type))
            : request.BranchName.Trim();

        return await CreateBranchAsync(projectId, actorId, new CreateBranchRequestDto(branchName, request.BaseBranch, item.Key), correlationId, ct);
    }

    public async Task<Result<WorkItemDetailDto>> AcceptWorkItemAsync(
        Guid projectId, Guid actorId, string key, WorkItemAcceptanceRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var readErr = await RequireProjectReadAsync(actorId, projectId, "WORK_ITEM_NOT_FOUND", ct);
        if (readErr is not null) return readErr;

        // Block mutations on archived/inactive projects.
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId && p.DeletedAt == null, ct);
        if (project is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (project.Status != ProjectStatus.Active)
            return ApplicationError.Conflict("PROJECT_ARCHIVED", "Archived or inactive projects are read-only.");

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");

        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var authCheck = await CheckAcceptanceAuthorityAsync(projectId, actorId, item, policy, ct);
        if (!authCheck.Allowed)
            return ApplicationError.Forbidden(authCheck.ErrorCode ?? "SECURITY_FORBIDDEN", authCheck.ErrorMessage ?? "You do not have acceptance authority for this work item.");

        // Idempotent replay handling: if a retried request carries an already-recorded IdempotencyKey, return without duplicating records.
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        if (idempotencyKey is not null)
        {
            if (idempotencyKey.Length > 128)
                return ApplicationError.Validation("VALIDATION_ERROR", "IdempotencyKey must be <= 128 characters.");
            var priorIdempotent = await db.WorkItemAcceptances.AsNoTracking()
                .AnyAsync(a => a.ProjectId == projectId && a.WorkItemId == item.Id && a.Action == AcceptanceAction.Accepted && a.IdempotencyKey == idempotencyKey, ct);
            if (priorIdempotent)
                return await BuildWorkItemDetailAsync(projectId, item, ct);
        }

        if (request.ExpectedVersion.HasValue && item.Version != request.ExpectedVersion.Value)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");

        if (item.Status == WorkItemStatus.Done)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item is already accepted and marked Done.");

        if (item.Status != WorkItemStatus.AwaitingAcceptance)
            return ApplicationError.Conflict("WORK_ITEM_TRANSITION_INVALID", $"Work item in '{WorkItem.ToApiStatus(item.Status)}' must be in 'awaiting_acceptance' before canonical acceptance.");

        // Validate supplied PullRequestId and TargetCommitSha against project/repo/work-item evidence before gate evaluation.
        var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
        string? normalizedCommit = string.IsNullOrWhiteSpace(request.TargetCommitSha) ? null : request.TargetCommitSha.Trim().ToLowerInvariant();
        if (request.PullRequestId.HasValue)
        {
            if (repo is null)
                return ApplicationError.NotFound("PULL_REQUEST_NOT_FOUND", "Repository is not connected for pull request evidence.");
            var prRow = await db.PullRequests.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == request.PullRequestId.Value && p.ProjectId == projectId && p.RepositoryId == repo.Id, ct);
            if (prRow is null)
                return ApplicationError.NotFound("PULL_REQUEST_NOT_FOUND", "Supplied pull request does not belong to this project's repository.");
            var isLinkedDeliveryPr = await db.WorkItemGitLinks.AsNoTracking()
                .AnyAsync(l => l.WorkItemId == item.Id && l.ProjectId == projectId && l.RepositoryId == repo.Id &&
                               l.PullRequestId == prRow.Id && l.IsDeliveryEvidence, ct);
            if (!isLinkedDeliveryPr)
                return ApplicationError.Conflict("WORK_ITEM_ACCEPTANCE_BLOCKED", "Supplied pull request is not linked as delivery evidence for this work item.");
        }

        if (normalizedCommit is not null)
        {
            if (!RepositoryInput.ValidSha(normalizedCommit))
                return ApplicationError.Validation("REPOSITORY_REF_INVALID", "TargetCommitSha must be a valid 40-character hexadecimal SHA.");
            if (repo is null || !await CommitExistsInRepositoryAsync(repo, normalizedCommit, ct))
                return ApplicationError.NotFound("COMMIT_NOT_FOUND", "Supplied TargetCommitSha does not exist in this project's repository.");

            var linkedToItem = await db.WorkItemGitLinks.AsNoTracking()
                .AnyAsync(l => l.WorkItemId == item.Id && l.ProjectId == projectId && l.RepositoryId == repo.Id && l.CommitSha == normalizedCommit, ct);
            var matchesLinkedPr = await (
                from link in db.WorkItemGitLinks.AsNoTracking()
                join pr in db.PullRequests.AsNoTracking() on link.PullRequestId equals pr.Id
                where link.WorkItemId == item.Id && link.ProjectId == projectId && link.IsDeliveryEvidence &&
                      (pr.HeadCommitSha == normalizedCommit || pr.MergeCommitSha == normalizedCommit)
                select pr.Id
            ).AnyAsync(ct);

            if (!linkedToItem && !matchesLinkedPr)
                return ApplicationError.Conflict("WORK_ITEM_ACCEPTANCE_BLOCKED", "Supplied TargetCommitSha is not associated with this work item's linked delivery artifacts.");
        }

        var eval = await EvaluateAcceptanceInternalAsync(projectId, item, request.PullRequestId, request.TestingEvidence, request.DeliverablesSummary, ct);
        var gates = eval.Gates;
        var failing = gates.Where(g => g.Required && !g.Satisfied).ToList();
        if (failing.Count > 0)
            return ApplicationError.Conflict("WORK_ITEM_ACCEPTANCE_BLOCKED", "Acceptance blocked: " + string.Join("; ", failing.Select(f => f.Detail)));

        var now = clock.UtcNow;
        var prev = item.Status;
        item.TransitionTo(WorkItemStatus.Done, item.Version, now, actorId);

        // Always persist exact verified PRs, commit SHAs, and analysis run identities even when caller omitted them.
        var primaryVerified = eval.VerifiedPrs.FirstOrDefault(p => !request.PullRequestId.HasValue || p.PullRequestId == request.PullRequestId.Value)
                              ?? eval.VerifiedPrs.FirstOrDefault();
        var recordedCommitSha = normalizedCommit ?? primaryVerified?.MergeCommitSha ?? primaryVerified?.HeadCommitSha;
        var recordedPrId = request.PullRequestId ?? primaryVerified?.PullRequestId;

        var evidence = SerializeJson(new
        {
            gates,
            verifiedPullRequests = eval.VerifiedPrs,
            verifiedCommitShas = eval.VerifiedPrs
                .SelectMany(p => new[] { p.MergeCommitSha, p.HeadCommitSha })
                .Concat(recordedCommitSha is null ? [] : [recordedCommitSha])
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            verifiedAnalysisRunIds = eval.VerifiedPrs
                .Where(p => p.AnalysisRunId.HasValue)
                .Select(p => p.AnalysisRunId!.Value)
                .Distinct()
                .ToList(),
            request.TestingEvidence,
            request.DeliverablesSummary,
            targetCommitSha = recordedCommitSha,
            pullRequestId = recordedPrId,
            selfAcceptanceSingleMemberException = authCheck.UsedSingleMemberException
        });

        db.WorkItemAcceptances.Add(WorkItemAcceptance.Create(
            projectId, item.Id, AcceptanceAction.Accepted, actorId, recordedCommitSha, recordedPrId, evidence, request.Notes, now, idempotencyKey));
        db.WorkItemStatusHistories.Add(WorkItemStatusHistory.Create(item.Id, projectId, WorkItem.ToApiStatus(prev), "done", actorId, request.Notes ?? "Accepted", now));

        await SupersedeStaleDeadlineRemindersAsync(projectId, item.Id, ct);

        var acceptedNotified = false;
        if (item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId.Value != actorId)
        {
            var orgId = project.OrganizationId;
            var wiTarget = new CanonicalNotificationCatalog.NotificationTargetDto("work_item", orgId, projectId, item.Id.ToString(), item.Key, Tab: "acceptance");
            acceptedNotified = await SendAuthorizedNotificationAsync(
                item.PrimaryAssigneeUserId.Value, projectId, "work_item_accepted",
                $"Accepted: {item.Key}",
                item.Title,
                CanonicalNotificationCatalog.BuildCanonicalLink(wiTarget) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(item.Key)}",
                $"wi_accepted:{item.Id:N}:{now:yyyyMMddHHmm}",
                actorId,
                new Dictionary<string, string> { ["key"] = item.Key, ["title"] = item.Title },
                wiTarget,
                ct: ct);
        }

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.WorkItemAccepted, "work_item", item.Id, "succeeded",
            new
            {
                item.Key,
                targetCommitSha = recordedCommitSha,
                pullRequestId = recordedPrId,
                verifiedPrCount = eval.VerifiedPrs.Count,
                verifiedAnalysisRunIds = eval.VerifiedPrs.Where(p => p.AnalysisRunId.HasValue).Select(p => p.AnalysisRunId!.Value).ToList(),
                authCheck.UsedSingleMemberException
            }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.WorkItemAccepted, "work_item", item.Key, ActivityStatus.Succeeded, correlationId, null, ct);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was accepted or updated concurrently. Reload and verify state.");
        }
        catch (DbUpdateException) when (idempotencyKey is not null)
        {
            // Concurrent duplicate with same IdempotencyKey hit ux_work_item_acceptances_idempotency.
            db.ChangeTracker.Clear();
            var fresh = await FindWorkItemAsync(projectId, key, ct);
            if (fresh is not null)
                return await BuildWorkItemDetailAsync(projectId, fresh, ct);
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item acceptance was already processed.");
        }

        var unblocked = await RecalculateDependentBlockedStatesAsync(projectId, item.Id, ct);
        foreach (var uid in unblocked) await PublishRealtimeAsync("notification.created", projectId: projectId, userId: uid, ct: ct);
        if (acceptedNotified && item.PrimaryAssigneeUserId.HasValue)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: item.PrimaryAssigneeUserId.Value, ct: ct);
        await PublishRealtimeAsync("work_item.updated", projectId: projectId, ct: ct);

        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDetailDto>> RejectWorkItemAsync(
        Guid projectId, Guid actorId, string key, WorkItemAcceptanceRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId && p.DeletedAt == null, ct);
        if (project is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (project.Status != ProjectStatus.Active)
            return ApplicationError.Conflict("PROJECT_ARCHIVED", "Archived or inactive projects are read-only.");

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");

        if (!await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAccept, ct) &&
            !(item.AcceptanceOwnerUserId == actorId && await IsEligibleAcceptanceOwnerAsync(projectId, actorId, ct)))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have acceptance authority for this work item.");
        if (string.IsNullOrWhiteSpace(request.Notes))
            return ApplicationError.Validation("VALIDATION_ERROR", "A rejection reason is required.");

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        if (idempotencyKey is not null &&
            await db.WorkItemAcceptances.AsNoTracking().AnyAsync(a => a.ProjectId == projectId && a.WorkItemId == item.Id && a.Action == AcceptanceAction.Rejected && a.IdempotencyKey == idempotencyKey, ct))
        {
            return await BuildWorkItemDetailAsync(projectId, item, ct);
        }

        if (request.ExpectedVersion.HasValue && item.Version != request.ExpectedVersion.Value)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item version is stale. Reload and retry.");

        var now = clock.UtcNow;
        WorkItemStatus prev;
        try { prev = item.TransitionTo(WorkItemStatus.ChangesRequested, item.Version, now); }
        catch (InvalidOperationException ex) { return ApplicationError.Conflict("WORK_ITEM_TRANSITION_INVALID", ex.Message); }

        db.WorkItemAcceptances.Add(WorkItemAcceptance.Create(projectId, item.Id, AcceptanceAction.Rejected, actorId, request.TargetCommitSha, request.PullRequestId, "{}", request.Notes, now, idempotencyKey));
        db.WorkItemStatusHistories.Add(WorkItemStatusHistory.Create(item.Id, projectId, WorkItem.ToApiStatus(prev), "changes_requested", actorId, request.Notes, now));

        var rejectNotified = false;
        if (item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId.Value != actorId)
        {
            var wiTarget = new CanonicalNotificationCatalog.NotificationTargetDto("work_item", project.OrganizationId, projectId, item.Id.ToString(), item.Key, Tab: "acceptance");
            rejectNotified = await SendAuthorizedNotificationAsync(
                item.PrimaryAssigneeUserId.Value, projectId, "work_item_rejected",
                $"Acceptance rejected: {item.Key}",
                request.Notes,
                CanonicalNotificationCatalog.BuildCanonicalLink(wiTarget) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(item.Key)}",
                $"wi_rejected:{item.Id:N}:{now:yyyyMMddHHmm}",
                actorId,
                new Dictionary<string, string> { ["key"] = item.Key, ["title"] = item.Title, ["reason"] = request.Notes },
                wiTarget,
                "address_changes",
                ct: ct);
        }

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently."); }

        if (rejectNotified && item.PrimaryAssigneeUserId.HasValue)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: item.PrimaryAssigneeUserId.Value, ct: ct);
        await PublishRealtimeAsync("work_item.updated", projectId: projectId, ct: ct);
        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<WorkItemDetailDto>> ReopenWorkItemAsync(
        Guid projectId, Guid actorId, string key, WorkItemAcceptanceRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "WORK_ITEM_NOT_FOUND", ct);
        if (err is not null) return err;

        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId && p.DeletedAt == null, ct);
        if (project is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (project.Status != ProjectStatus.Active)
            return ApplicationError.Conflict("PROJECT_ARCHIVED", "Archived or inactive projects are read-only.");

        var item = await FindWorkItemAsync(projectId, key, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");

        if (!await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAccept, ct) &&
            !await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsCancel, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Reopening accepted work requires acceptance or management authority.");

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        if (idempotencyKey is not null &&
            await db.WorkItemAcceptances.AsNoTracking().AnyAsync(a => a.ProjectId == projectId && a.WorkItemId == item.Id && a.Action == AcceptanceAction.Reopened && a.IdempotencyKey == idempotencyKey, ct))
        {
            return await BuildWorkItemDetailAsync(projectId, item, ct);
        }

        if (request.ExpectedVersion.HasValue && item.Version != request.ExpectedVersion.Value)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item version is stale. Reload and retry.");

        if (item.Status is not (WorkItemStatus.Done or WorkItemStatus.Cancelled))
            return ApplicationError.Conflict("WORK_ITEM_TRANSITION_INVALID", "Only Done or Cancelled work items can be reopened.");
        if (string.IsNullOrWhiteSpace(request.Notes))
            return ApplicationError.Validation("VALIDATION_ERROR", "A reason is required to reopen accepted or cancelled work.");

        var now = clock.UtcNow;
        var targetStatus = item.Status == WorkItemStatus.Cancelled ? WorkItemStatus.Backlog : WorkItemStatus.InProgress;
        var prev = item.TransitionTo(targetStatus, item.Version, now);
        db.WorkItemAcceptances.Add(WorkItemAcceptance.Create(projectId, item.Id, AcceptanceAction.Reopened, actorId, request.TargetCommitSha, request.PullRequestId, "{}", request.Notes, now, idempotencyKey));
        db.WorkItemStatusHistories.Add(WorkItemStatusHistory.Create(item.Id, projectId, WorkItem.ToApiStatus(prev), WorkItem.ToApiStatus(targetStatus), actorId, request.Notes, now));

        var reopenNotified = false;
        if (item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId.Value != actorId)
        {
            var wiTarget = new CanonicalNotificationCatalog.NotificationTargetDto("work_item", project.OrganizationId, projectId, item.Id.ToString(), item.Key, Tab: "overview");
            reopenNotified = await SendAuthorizedNotificationAsync(
                item.PrimaryAssigneeUserId.Value, projectId, "work_item_reopened",
                $"Reopened: {item.Key}",
                request.Notes,
                CanonicalNotificationCatalog.BuildCanonicalLink(wiTarget) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(item.Key)}",
                $"wi_reopened:{item.Id:N}:{now:yyyyMMddHHmm}",
                actorId,
                new Dictionary<string, string> { ["key"] = item.Key, ["title"] = item.Title },
                wiTarget,
                ct: ct);
        }

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.WorkItemReopened, "work_item", item.Id, "succeeded", new { item.Key, request.Notes }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.WorkItemReopened, "work_item", item.Key, ActivityStatus.Succeeded, correlationId, null, ct);

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently."); }

        // Recalculate downstream blocked state without revoking any already-accepted downstream work item.
        var affectedDownstream = await RecalculateDependentBlockedStatesAsync(projectId, item.Id, ct);
        foreach (var uid in affectedDownstream)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: uid, ct: ct);
        if (reopenNotified && item.PrimaryAssigneeUserId.HasValue)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: item.PrimaryAssigneeUserId.Value, ct: ct);
        await PublishRealtimeAsync("work_item.updated", projectId: projectId, ct: ct);
        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    public async Task<Result<IReadOnlyList<WorkItemSavedFilterDto>>> ListSavedFiltersAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var rows = await db.WorkItemSavedFilters.AsNoTracking()
            .Where(f => f.ProjectId == projectId && (f.OwnerUserId == actorId || f.IsShared))
            .OrderBy(f => f.Name)
            .Select(f => new WorkItemSavedFilterDto(f.Id, f.Name, f.IsShared, f.FilterJson, f.OwnerUserId, f.UpdatedAt))
            .ToListAsync(ct);
        return rows;
    }

    public async Task<Result<WorkItemSavedFilterDto>> CreateSavedFilterAsync(Guid projectId, Guid actorId, CreateSavedFilterRequestDto request, CancellationToken ct = default)
    {
        var err = await RequireActiveProjectMemberAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 120)
            return ApplicationError.Validation("VALIDATION_ERROR", "Saved filter name is required (1-120 chars).");

        var entity = WorkItemSavedFilter.Create(projectId, actorId, request.Name, request.IsShared, request.FilterJson, clock.UtcNow);
        db.WorkItemSavedFilters.Add(entity);
        await db.SaveChangesAsync(ct);
        return new WorkItemSavedFilterDto(entity.Id, entity.Name, entity.IsShared, entity.FilterJson, entity.OwnerUserId, entity.UpdatedAt);
    }

    public async Task<Result> DeleteSavedFilterAsync(Guid projectId, Guid actorId, Guid filterId, CancellationToken ct = default)
    {
        var err = await RequireActiveProjectMemberAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var entity = await db.WorkItemSavedFilters.FirstOrDefaultAsync(f => f.Id == filterId && f.ProjectId == projectId, ct);
        if (entity is null) return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Saved filter was not found.");
        if (entity.OwnerUserId != actorId && !await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsDelete, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Only the owner or maintainer can delete this saved filter.");

        db.WorkItemSavedFilters.Remove(entity);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task AutoLinkGitArtifactAsync(
        Guid projectId, Guid repositoryId, string targetType, string? branchName, string? commitSha,
        Guid? pullRequestId, string linkMethod, string textToScan, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(textToScan)) return;

        var policy = await db.ProjectDeliveryPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        var seqPrefix = policy?.WorkItemKeyPrefix
                        ?? await db.ProjectWorkItemSequences.AsNoTracking().Where(s => s.ProjectId == projectId).Select(s => s.Prefix).FirstOrDefaultAsync(ct)
                        ?? "GF";
        var matches = GitWorkItemKeyParser.ExtractForPrefix(textToScan, seqPrefix);
        if (matches.Count == 0) return;

        var keys = matches.Select(m => m.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Never auto-mutate completed or cancelled work items; auto-linking must not bypass delivery evidence governance.
        var matchingItems = await db.WorkItems.AsNoTracking()
            .Where(w => w.ProjectId == projectId && keys.Contains(w.Key) &&
                        w.Status != WorkItemStatus.Done && w.Status != WorkItemStatus.Cancelled)
            .ToListAsync(ct);
        if (matchingItems.Count == 0) return;

        var targetEnum = targetType switch
        {
            "branch" => WorkItemGitLinkTargetType.Branch,
            "commit" => WorkItemGitLinkTargetType.Commit,
            _ => WorkItemGitLinkTargetType.PullRequest
        };
        var methodEnum = linkMethod switch
        {
            "branch_name" => WorkItemGitLinkMethod.BranchName,
            "commit_message" => WorkItemGitLinkMethod.CommitMessage,
            "pr_title" => WorkItemGitLinkMethod.PullRequestTitle,
            "pr_description" => WorkItemGitLinkMethod.PullRequestDescription,
            _ => WorkItemGitLinkMethod.Manual
        };

        var now = clock.UtcNow;
        var addedAny = false;
        foreach (var wi in matchingItems)
        {
            var match = matches.First(m => string.Equals(m.Key, wi.Key, StringComparison.OrdinalIgnoreCase));
            var exists = targetEnum == WorkItemGitLinkTargetType.PullRequest && pullRequestId.HasValue
                ? await db.WorkItemGitLinks.AsNoTracking().AnyAsync(l =>
                    l.WorkItemId == wi.Id && l.RepositoryId == repositoryId &&
                    l.TargetType == WorkItemGitLinkTargetType.PullRequest && l.PullRequestId == pullRequestId, ct)
                : await db.WorkItemGitLinks.AsNoTracking().AnyAsync(l =>
                    l.WorkItemId == wi.Id && l.RepositoryId == repositoryId && l.TargetType == targetEnum &&
                    l.BranchName == branchName && l.CommitSha == commitSha && l.PullRequestId == pullRequestId, ct);
            if (exists) continue;

            // Automatic Git linking creates proposed/informational links only (IsDeliveryEvidence = false).
            // Mandatory delivery evidence requires explicit governance promotion; closing keywords never bypass acceptance.
            var provenance = match.HasClosingKeyword
                ? $"{match.MatchedExcerpt} (auto-linked proposed reference; closing keyword noted; requires governance promotion & normal acceptance)"
                : $"{match.MatchedExcerpt} (auto-linked proposed reference; requires governance promotion for mandatory delivery evidence)";

            db.WorkItemGitLinks.Add(WorkItemGitLink.Create(
                projectId, wi.Id, repositoryId, targetEnum, branchName, commitSha, pullRequestId, methodEnum, provenance, null, now,
                isDeliveryEvidence: false));
            addedAny = true;
        }

        if (addedAny) await db.SaveChangesAsync(ct);
    }

    // --- Branch-Aware Findings & Remediation (Parts 9 & 10) ---

    public async Task<Result<FindingBranchesSummaryDto>> GetFindingBranchesAsync(Guid projectId, Guid actorId, string findingKey, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "FINDING_NOT_FOUND", ct);
        if (err is not null) return err;

        var normalizedKey = findingKey.Trim();
        var branches = await db.BranchFindingStates.AsNoTracking()
            .Where(b => b.ProjectId == projectId && b.StableFindingKey == normalizedKey)
            .OrderByDescending(b => b.UpdatedAt)
            .Select(b => new BranchFindingStateDto(
                b.Id, b.BranchName, b.StableFindingKey, b.Status.ToString().ToLowerInvariant(),
                b.FirstObservedCommitSha, b.LastObservedCommitSha, b.LastEvaluatedCommitSha,
                b.VerifiedFixedCommitSha, b.VerifiedRuleSetVersion, b.FixCommitSha,
                b.LinkedPullRequestId, b.SuppressionScope, b.Reason, b.ReappearanceCount, b.UpdatedAt))
            .ToListAsync(ct);

        var occurrences = await db.FindingOccurrences.AsNoTracking()
            .Where(o => o.ProjectId == projectId && o.StableFindingKey == normalizedKey)
            .OrderByDescending(o => o.ObservedAt)
            .Take(50)
            .Select(o => new FindingOccurrenceDto(
                o.Id, o.CommitSha, o.BranchName, o.RuleCode, o.RuleVersion, o.RuleSetVersion,
                o.Severity, o.Category, o.FilePath, o.NodePath, o.LineNumber, o.Message, o.IsSuppressed, o.ObservedAt))
            .ToListAsync(ct);

        var linkedIds = await db.WorkItemFindingLinks.AsNoTracking()
            .Where(l => l.ProjectId == projectId && l.StableFindingKey == normalizedKey)
            .Select(l => l.WorkItemId)
            .Distinct()
            .ToListAsync(ct);
        var linkedItems = linkedIds.Count == 0
            ? new List<WorkItemSummaryDto>()
            : await ProjectWorkItemSummariesAsync(projectId, await db.WorkItems.AsNoTracking().Where(w => linkedIds.Contains(w.Id)).ToListAsync(ct), ct);

        return new FindingBranchesSummaryDto(normalizedKey, branches, occurrences, linkedItems);
    }

    public async Task<Result<WorkItemDetailDto>> ConvertFindingToWorkItemAsync(
        Guid projectId, Guid actorId, string findingKey, ConvertFindingToWorkItemRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsCreate, "FINDING_NOT_FOUND", ct);
        if (err is not null) return err;

        var normalizedKey = findingKey.Trim();
        var findingState = await db.FindingStates.AsNoTracking()
            .FirstOrDefaultAsync(f => f.ProjectId == projectId && f.StableFindingKey == normalizedKey, ct);
        if (findingState is null)
            return ApplicationError.NotFound("FINDING_NOT_FOUND", "Finding was not found.");

        // Prevent creating duplicate active remediation tasks for the same finding and branch scope (Part 10).
        var duplicateExists = await (
            from link in db.WorkItemFindingLinks.AsNoTracking()
            join wi in db.WorkItems.AsNoTracking() on link.WorkItemId equals wi.Id
            where link.ProjectId == projectId && link.StableFindingKey == normalizedKey &&
                  link.BranchName == request.BranchName &&
                  wi.Status != WorkItemStatus.Done && wi.Status != WorkItemStatus.Cancelled
            select wi.Key
        ).FirstOrDefaultAsync(ct);

        if (duplicateExists is not null)
            return ApplicationError.Conflict("FINDING_WORK_ITEM_DUPLICATE", $"Active remediation work item '{duplicateExists}' is already linked to finding '{normalizedKey}'.");

        var title = string.IsNullOrWhiteSpace(request.Title)
            ? $"Fix {findingState.RuleCode} in {findingState.FilePath ?? "project"}"
            : request.Title.Trim();

        var desc = $"Remediation task created from deterministic static analysis finding `{findingState.StableFindingKey}`.\n\n" +
                   $"- Rule: `{findingState.RuleCode}`\n" +
                   $"- File: `{findingState.FilePath ?? "N/A"}`\n" +
                   $"- Node: `{findingState.NodePath ?? "N/A"}`\n" +
                   $"- First Seen Commit: `{findingState.FirstSeenCommitSha ?? "N/A"}`\n" +
                   $"- Last Seen Commit: `{findingState.LastSeenCommitSha ?? "N/A"}`";

        var canAssign = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, ct);
        var canManageGovernance = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, ct);
        var effectiveAssignee = request.AssigneeUserId
            ?? (findingState.AssigneeUserId.HasValue && (canAssign || findingState.AssigneeUserId.Value == actorId)
                ? findingState.AssigneeUserId
                : null);

        var created = await CreateWorkItemAsync(projectId, actorId, new CreateWorkItemRequestDto(
            Title: title,
            Description: desc,
            Type: "bug",
            Priority: request.Priority ?? findingState.Priority,
            WorkflowMode: "code_review",
            PrimaryAssigneeUserId: effectiveAssignee,
            MilestoneId: request.MilestoneId,
            EstimatedEffort: request.EstimatedEffort,
            Labels: ["static-analysis", findingState.RuleCode],
            AcceptanceCriteria: canManageGovernance
                ? [$"Deterministic analysis confirms finding '{findingState.StableFindingKey}' is resolved on the target branch."]
                : null),
            correlationId, ct);

        if (!created.IsSuccess) return created;

        db.WorkItemFindingLinks.Add(WorkItemFindingLink.Create(
            projectId, created.Value.WorkItem.Id, findingState.Id, findingState.StableFindingKey, request.BranchName, actorId, clock.UtcNow));
        await db.SaveChangesAsync(ct);

        return await GetWorkItemDetailAsync(projectId, actorId, created.Value.WorkItem.Key, ct);
    }

    public async Task<Result<WorkItemDetailDto>> LinkFindingToWorkItemAsync(
        Guid projectId, Guid actorId, string findingKey, string workItemKey, string? branchName, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsUpdate, "FINDING_NOT_FOUND", ct);
        if (err is not null) return err;

        var normalizedKey = findingKey.Trim();
        var findingState = await db.FindingStates.AsNoTracking()
            .FirstOrDefaultAsync(f => f.ProjectId == projectId && f.StableFindingKey == normalizedKey, ct);
        var branchFindingExists = findingState is not null || await db.BranchFindingStates.AsNoTracking()
            .AnyAsync(b => b.ProjectId == projectId && b.StableFindingKey == normalizedKey, ct);
        if (!branchFindingExists) return ApplicationError.NotFound("FINDING_NOT_FOUND", "Finding was not found.");

        var item = await FindWorkItemAsync(projectId, workItemKey, ct);
        if (item is null) return ApplicationError.NotFound("WORK_ITEM_NOT_FOUND", "Work item was not found.");
        if (item.Status is WorkItemStatus.Done or WorkItemStatus.Cancelled)
            return ApplicationError.Conflict("WORK_ITEM_IMMUTABLE_STATE", "Finding links cannot be modified on completed or cancelled work items.");

        var canGovern = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, ct) ||
                        await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAccept, ct);
        var canAssign = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAssign, ct);
        if (!canGovern && !canAssign && item.PrimaryAssigneeUserId.HasValue && item.PrimaryAssigneeUserId.Value != actorId)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You cannot link findings to another member's assigned work item without governance or assignment authority.");

        var exists = await db.WorkItemFindingLinks.AsNoTracking()
            .AnyAsync(l => l.WorkItemId == item.Id && l.StableFindingKey == normalizedKey, ct);
        if (!exists)
        {
            var now = clock.UtcNow;
            db.WorkItemFindingLinks.Add(WorkItemFindingLink.Create(
                projectId, item.Id, findingState?.Id, normalizedKey, branchName, actorId, now));
            item.TouchVersion(now);
            await audit.WriteAuditAsync(actorId, projectId, "work_item.finding_linked", "work_item", item.Id, "succeeded",
                new { item.Key, stableFindingKey = normalizedKey, branchName }, ct);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Work item was updated concurrently. Reload and retry.");
            }
        }

        return await BuildWorkItemDetailAsync(projectId, item, ct);
    }

    // --- Helpers ---

    private Task<WorkItem?> FindWorkItemAsync(Guid projectId, string keyOrId, CancellationToken ct)
    {
        var trimmed = (keyOrId ?? string.Empty).Trim();
        if (Guid.TryParse(trimmed, out var id))
            return db.WorkItems.FirstOrDefaultAsync(w => w.ProjectId == projectId && w.Id == id, ct);
        var upper = trimmed.ToUpperInvariant();
        return db.WorkItems.FirstOrDefaultAsync(w => w.ProjectId == projectId && w.Key == upper, ct);
    }

    private async Task<bool> WouldCreateParentCycleAsync(Guid projectId, Guid itemId, Guid proposedParentId, CancellationToken ct)
    {
        var parents = await db.WorkItems.AsNoTracking()
            .Where(w => w.ProjectId == projectId && w.ParentWorkItemId != null)
            .ToDictionaryAsync(w => w.Id, w => w.ParentWorkItemId!.Value, ct);

        Guid? current = proposedParentId;
        var visited = new HashSet<Guid> { itemId };
        while (current.HasValue)
        {
            if (!visited.Add(current.Value)) return true;
            current = parents.TryGetValue(current.Value, out var next) ? next : null;
        }
        return false;
    }

    private async Task<bool> WouldCreateBlockingCycleAsync(Guid projectId, Guid sourceId, Guid targetId, CancellationToken ct)
    {
        // Adding edge source -> target creates a cycle iff target can already reach source via `blocks` edges.
        var edges = await db.WorkItemDependencies.AsNoTracking()
            .Where(d => d.ProjectId == projectId && d.RelationType == WorkItemDependencyType.Blocks)
            .Select(d => new { d.SourceWorkItemId, d.TargetWorkItemId })
            .ToListAsync(ct);

        var adj = edges.GroupBy(e => e.SourceWorkItemId).ToDictionary(g => g.Key, g => g.Select(x => x.TargetWorkItemId).ToList());
        var queue = new Queue<Guid>();
        var visited = new HashSet<Guid> { targetId };
        queue.Enqueue(targetId);

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (cur == sourceId) return true;
            if (!adj.TryGetValue(cur, out var nexts)) continue;
            foreach (var n in nexts)
            {
                if (visited.Add(n)) queue.Enqueue(n);
            }
        }
        return false;
    }

    private async Task<List<Guid>> RecalculateDependentBlockedStatesAsync(Guid projectId, Guid changedWorkItemId, CancellationToken ct)
    {
        var dependentIds = await db.WorkItemDependencies.AsNoTracking()
            .Where(d => d.ProjectId == projectId && d.SourceWorkItemId == changedWorkItemId && d.RelationType == WorkItemDependencyType.Blocks)
            .Select(d => d.TargetWorkItemId)
            .Distinct()
            .ToListAsync(ct);

        var notified = new List<Guid>();
        if (dependentIds.Count == 0) return notified;

        var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
        var dependents = await db.WorkItems.Where(w => dependentIds.Contains(w.Id)).ToListAsync(ct);
        foreach (var dep in dependents)
        {
            // Never revoke historical acceptance of an already Done downstream work item.
            if (dep.Status == WorkItemStatus.Done) continue;

            var wasBlocked = dep.IsBlocked;
            await RecalculateSingleBlockedStateAsync(projectId, dep, ct);
            var depTarget = new CanonicalNotificationCatalog.NotificationTargetDto("work_item", orgId, projectId, dep.Id.ToString(), dep.Key, Tab: "dependencies");
            if (wasBlocked && !dep.IsBlocked && dep.PrimaryAssigneeUserId.HasValue)
            {
                if (await SendAuthorizedNotificationAsync(
                    dep.PrimaryAssigneeUserId.Value,
                    projectId,
                    "dependency_resolved",
                    $"Unblocked: {dep.Key}",
                    $"All blocking dependencies for '{dep.Title}' are now resolved.",
                    CanonicalNotificationCatalog.BuildCanonicalLink(depTarget) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(dep.Key)}",
                    $"wi_unblocked:{dep.Id:N}:{clock.UtcNow:yyyyMMddHH}",
                    actorUserId: null,
                    payloadParams: new Dictionary<string, string> { ["key"] = dep.Key, ["title"] = dep.Title },
                    target: depTarget,
                    actionType: "start_work_item",
                    ct: ct))
                {
                    notified.Add(dep.PrimaryAssigneeUserId.Value);
                }
            }
            else if (!wasBlocked && dep.IsBlocked && dep.PrimaryAssigneeUserId.HasValue)
            {
                if (await SendAuthorizedNotificationAsync(
                    dep.PrimaryAssigneeUserId.Value,
                    projectId,
                    "work_item_blocked",
                    $"Blocked: {dep.Key}",
                    dep.BlockedReason ?? dep.Title,
                    CanonicalNotificationCatalog.BuildCanonicalLink(depTarget) ?? $"/projects/{projectId}/work?item={Uri.EscapeDataString(dep.Key)}",
                    $"wi_blocked:{dep.Id:N}:{clock.UtcNow:yyyyMMddHH}",
                    actorUserId: null,
                    payloadParams: new Dictionary<string, string> { ["key"] = dep.Key, ["title"] = dep.Title, ["reason"] = dep.BlockedReason ?? "-" },
                    target: depTarget,
                    actionType: "resolve_blocker",
                    ct: ct))
                {
                    notified.Add(dep.PrimaryAssigneeUserId.Value);
                }
            }
        }

        await db.SaveChangesAsync(ct);
        return notified;
    }

    private async Task RecalculateSingleBlockedStateAsync(Guid projectId, WorkItem item, CancellationToken ct)
    {
        var activeBlockers = await (
            from dep in db.WorkItemDependencies.AsNoTracking()
            join blocker in db.WorkItems.AsNoTracking() on dep.SourceWorkItemId equals blocker.Id
            where dep.ProjectId == projectId && dep.TargetWorkItemId == item.Id && dep.RelationType == WorkItemDependencyType.Blocks &&
                  blocker.Status != WorkItemStatus.Done && blocker.Status != WorkItemStatus.Cancelled
            select blocker.Key
        ).ToListAsync(ct);

        if (activeBlockers.Count > 0)
            item.UpdateBlockedState(true, $"Blocked by {string.Join(", ", activeBlockers)}", clock.UtcNow);
        else
            item.UpdateBlockedState(false, null, clock.UtcNow);
    }

    private async Task<bool> CommitExistsInRepositoryAsync(Domain.Entities.Repo.GitRepository repo, string sha, CancellationToken ct)
    {
        if (await db.GitCommits.AsNoTracking().AnyAsync(c => c.RepositoryId == repo.Id && c.Hash == sha, ct))
            return true;
        if (await db.RepositorySnapshots.AsNoTracking().AnyAsync(s => s.RepositoryId == repo.Id && s.CommitHash == sha, ct))
            return true;
        if (await db.PullRequests.AsNoTracking().AnyAsync(p => p.RepositoryId == repo.Id && (p.HeadCommitSha == sha || p.BaseCommitSha == sha || p.MergeCommitSha == sha), ct))
            return true;
        if (repo.Mode == RepositoryMode.InternalHosted && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured)
        {
            try
            {
                var tree = await hostedGit.TreeAsync(repo.HostedRepositoryId, sha, string.Empty, ct);
                return tree is not null;
            }
            catch (HostedGitException) { return false; }
        }
        return false;
    }

    private async Task<bool> BranchExistsInRepositoryAsync(Domain.Entities.Repo.GitRepository repo, string branchName, CancellationToken ct)
    {
        if (await db.GitRefs.AsNoTracking().AnyAsync(r => r.RepositoryId == repo.Id && r.Type == "branch" && r.Name == branchName, ct))
            return true;
        if (string.Equals(repo.DefaultBranch, branchName, StringComparison.Ordinal))
            return true;
        if (repo.Mode == RepositoryMode.InternalHosted && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured)
        {
            try
            {
                var branches = await hostedGit.BranchesAsync(repo.HostedRepositoryId, 1, 100, ct);
                return branches.Any(b => string.Equals(b.Name, branchName, StringComparison.Ordinal));
            }
            catch (HostedGitException) { return false; }
        }
        return false;
    }

    private sealed record VerifiedPrEvidence(
        Guid PullRequestId,
        long ProviderPrNumber,
        string SourceBranch,
        string TargetBranch,
        string HeadCommitSha,
        string? MergeCommitSha,
        Guid? AnalysisRunId,
        Guid? SnapshotId,
        string? RuleSetVersion,
        int? HealthScore);

    private sealed record AcceptanceEvaluationResult(
        List<WorkItemAcceptanceGateCheckDto> Gates,
        List<VerifiedPrEvidence> VerifiedPrs);

    private async Task<List<WorkItemAcceptanceGateCheckDto>> EvaluateAcceptanceGatesAsync(
        Guid projectId, WorkItem item, Guid? explicitPrId, string? testingEvidence, string? deliverablesSummary, CancellationToken ct)
        => (await EvaluateAcceptanceInternalAsync(projectId, item, explicitPrId, testingEvidence, deliverablesSummary, ct)).Gates;

    private async Task<AcceptanceEvaluationResult> EvaluateAcceptanceInternalAsync(
        Guid projectId, WorkItem item, Guid? explicitPrId, string? testingEvidence, string? deliverablesSummary, CancellationToken ct)
    {
        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var isCode = item.WorkflowMode == WorkItemWorkflowMode.CodeReview;
        var gates = new List<WorkItemAcceptanceGateCheckDto>();
        var verifiedPrs = new List<VerifiedPrEvidence>();

        bool ReadPolicyBool(string json, string prop, bool fallback)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty(prop, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? el.GetBoolean()
                    : fallback;
            }
            catch { return fallback; }
        }

        static bool AreRuleSetVersionsCompatible(string? observedVersion, string currentVersion)
        {
            if (string.IsNullOrWhiteSpace(observedVersion) || string.IsNullOrWhiteSpace(currentVersion))
                return false;
            var obsMajor = observedVersion.Trim().Split('.')[0];
            var curMajor = currentVersion.Trim().Split('.')[0];
            return string.Equals(obsMajor, curMajor, StringComparison.Ordinal);
        }

        // 1. Blocking dependencies gate (always required).
        var openBlockers = await (
            from dep in db.WorkItemDependencies.AsNoTracking()
            join blocker in db.WorkItems.AsNoTracking() on dep.SourceWorkItemId equals blocker.Id
            where dep.ProjectId == projectId && dep.TargetWorkItemId == item.Id && dep.RelationType == WorkItemDependencyType.Blocks &&
                  blocker.Status != WorkItemStatus.Done && blocker.Status != WorkItemStatus.Cancelled
            select blocker.Key
        ).ToListAsync(ct);
        gates.Add(new("blocking_dependencies", true, openBlockers.Count == 0 && !item.IsBlocked,
            openBlockers.Count == 0 && !item.IsBlocked
                ? "No unresolved blocking dependencies."
                : $"Blocked by unresolved work item(s): {string.Join(", ", openBlockers)}."));

        // 2. Checklist gate.
        var checklist = await db.WorkItemChecklistItems.AsNoTracking().Where(c => c.WorkItemId == item.Id).ToListAsync(ct);
        var checklistReq = ReadPolicyBool(isCode ? policy.DefaultCodeAcceptancePolicyJson : policy.DefaultNonCodeAcceptancePolicyJson, "requireChecklistCompleted", true);
        var checklistOk = checklist.Count == 0 || checklist.All(c => c.IsCompleted);
        gates.Add(new("checklist", checklistReq, checklistOk, checklist.Count == 0 ? "No checklist entries." : $"{checklist.Count(c => c.IsCompleted)}/{checklist.Count} checklist item(s) completed."));

        var criteria = DeserializeStringList(item.AcceptanceCriteriaJson);
        gates.Add(new("acceptance_criteria", false, criteria.Count > 0, criteria.Count > 0 ? $"{criteria.Count} acceptance criterion/criteria documented." : "No explicit acceptance criteria defined."));

        if (isCode)
        {
            var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
            var hasRepo = repo is not null;

            // Load ALL required delivery-evidence PR links scoped to this project, repository, and work item.
            // Informational references (IsDeliveryEvidence == false) are excluded from required delivery gates.
            var deliveryPrIds = repo is null
                ? new List<Guid>()
                : await db.WorkItemGitLinks.AsNoTracking()
                    .Where(l => l.WorkItemId == item.Id && l.ProjectId == projectId && l.RepositoryId == repo.Id &&
                                l.PullRequestId != null && l.IsDeliveryEvidence)
                    .Select(l => l.PullRequestId!.Value)
                    .Distinct()
                    .ToListAsync(ct);

            // An explicit PullRequestId is validated against delivery evidence but NEVER narrows the required delivery set!
            var explicitPrValid = !explicitPrId.HasValue || deliveryPrIds.Contains(explicitPrId.Value);

            var linkedDeliveryPrs = deliveryPrIds.Count == 0 || repo is null
                ? new List<PullRequestProjection>()
                : await db.PullRequests.AsNoTracking()
                    .Where(p => p.ProjectId == projectId && p.RepositoryId == repo.Id && deliveryPrIds.Contains(p.Id))
                    .OrderBy(p => p.ProviderPrNumber)
                    .ToListAsync(ct);

            var prMergedReq = ReadPolicyBool(policy.DefaultCodeAcceptancePolicyJson, "requirePrMerged", true) && hasRepo;
            var reviewReq = ReadPolicyBool(policy.DefaultCodeAcceptancePolicyJson, "requireReviewApproval", true) && hasRepo;
            var analysisReq = ReadPolicyBool(policy.DefaultCodeAcceptancePolicyJson, "requireAnalysisCompleted", true) && hasRepo && policy.RequireAnalysisChecks;
            var postMergeAnalysisReq = ReadPolicyBool(policy.DefaultCodeAcceptancePolicyJson, "requirePostMergeAnalysis", true) && analysisReq;

            var reviewEvaluations = await EvaluateCanonicalPullRequestReviewsAsync(projectId, policy, linkedDeliveryPrs, null, ct);

            var requiredTargetBranch = repo?.DefaultBranch;
            var mergeBlockers = new List<string>();
            var reviewBlockers = new List<string>();
            var analysisBlockers = new List<string>();

            var mergedOkCount = 0;
            var reviewOkCount = 0;
            var analysisOkCount = 0;

            foreach (var pr in linkedDeliveryPrs)
            {
                // Closed-unmerged PRs NEVER satisfy delivery!
                var isMerged = pr.State == PullRequestState.Merged && !string.IsNullOrWhiteSpace(pr.MergeCommitSha);
                var targetMatches = string.IsNullOrWhiteSpace(requiredTargetBranch) ||
                                    string.Equals(pr.TargetBranch, requiredTargetBranch, StringComparison.Ordinal);

                if (isMerged && targetMatches)
                {
                    mergedOkCount++;
                }
                else
                {
                    var why = !isMerged
                        ? (pr.State == PullRequestState.Closed ? "closed without merge" : $"state={pr.State.ToString().ToLowerInvariant()}")
                        : $"target={pr.TargetBranch} (expected {requiredTargetBranch})";
                    mergeBlockers.Add($"PR #{pr.ProviderPrNumber}: {why}");
                }

                var reviewEval = reviewEvaluations.GetValueOrDefault(pr.Id) ?? new CanonicalPrReviewEvaluation(0, 0, []);
                var validApprovals = reviewEval.ValidApprovals;
                var openChangeRequests = reviewEval.ActiveChangeRequests;
                var requiredApprovals = Math.Max(1, policy.RequiredApprovals);
                var prApproved = validApprovals >= requiredApprovals && openChangeRequests == 0;

                if (prApproved)
                    reviewOkCount++;
                else
                    reviewBlockers.Add($"PR #{pr.ProviderPrNumber}: approvals={validApprovals}/{requiredApprovals}, changeRequests={openChangeRequests}");

                // Post-merge analysis verification:
                // When post-merge analysis is required (default true), strictly verify the MERGED commit on the REQUIRED TARGET BRANCH.
                // Never substitute a feature-branch HeadCommitSha report for the merged revision on the target branch!
                Guid? verifiedRunId = null;
                Guid? verifiedSnapId = null;
                string? verifiedRuleSet = null;
                int? verifiedScore = null;
                string? analysisFailureReason = null;

                if (repo is not null)
                {
                    var expectedTarget = string.IsNullOrWhiteSpace(requiredTargetBranch) ? pr.TargetBranch : requiredTargetBranch;
                    var requiredCommitShas = postMergeAnalysisReq
                        ? (string.IsNullOrWhiteSpace(pr.MergeCommitSha) ? new List<string>() : new List<string> { pr.MergeCommitSha })
                        : new[] { pr.MergeCommitSha, pr.HeadCommitSha }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                    if (requiredCommitShas.Count == 0)
                    {
                        analysisFailureReason = "missing merged target-branch commit SHA";
                    }
                    else
                    {
                        var candidates = await (
                            from s in db.RepositorySnapshots.AsNoTracking()
                            join run in db.AnalysisRuns.AsNoTracking() on s.Id equals run.SnapshotId
                            join hr in db.HealthReports.AsNoTracking() on run.Id equals hr.AnalysisRunId
                            where s.RepositoryId == repo.Id && s.Status == ProcessingStatus.Ready &&
                                  run.ProjectId == projectId && run.Status == RunStatus.Completed &&
                                  hr.ProjectId == projectId &&
                                  requiredCommitShas.Contains(s.CommitHash)
                            orderby run.CompletedAt descending, hr.CreatedAt descending
                            select new
                            {
                                SnapshotId = s.Id,
                                s.CommitHash,
                                s.BranchName,
                                RunId = run.Id,
                                run.MetadataRunId,
                                run.RuleSetVersion,
                                hr.Score,
                                hr.CriticalCount
                            }).ToListAsync(ct);

                        // Also check if a target branch GitRef points to a candidate commit (fast-forward / multi-branch immutable commit).
                        var targetRefSha = await db.GitRefs.AsNoTracking()
                            .Where(r => r.RepositoryId == repo.Id && r.Type == "branch" && r.Name == expectedTarget)
                            .Select(r => r.CommitHash)
                            .FirstOrDefaultAsync(ct);

                        var matchedCandidate = candidates.FirstOrDefault(c =>
                            !postMergeAnalysisReq ||
                            string.Equals(c.BranchName, expectedTarget, StringComparison.Ordinal) ||
                            (!string.IsNullOrWhiteSpace(targetRefSha) && string.Equals(c.CommitHash, targetRefSha, StringComparison.OrdinalIgnoreCase)));

                        if (matchedCandidate is null)
                        {
                            analysisFailureReason = postMergeAnalysisReq
                                ? $"completed deterministic analysis on merged revision '{pr.MergeCommitSha?[..Math.Min(8, pr.MergeCommitSha.Length)]}' for target branch '{expectedTarget}' is required (feature-branch analysis cannot substitute)"
                                : "completed deterministic analysis is missing";
                        }
                        else if (!AreRuleSetVersionsCompatible(matchedCandidate.RuleSetVersion, GodForge.Infrastructure.Analysis.DeterministicHealthEngine.CurrentRuleSetVersion))
                        {
                            analysisFailureReason = $"incompatible rule set version '{matchedCandidate.RuleSetVersion}' (expected {GodForge.Infrastructure.Analysis.DeterministicHealthEngine.CurrentRuleSetVersion})";
                        }
                        else
                        {
                            var hasIncompleteDiagnostics = await db.ParserDiagnostics.AsNoTracking().AnyAsync(d =>
                                d.SnapshotId == matchedCandidate.SnapshotId &&
                                (d.Code == "GODOT_PROJECT_FILE_MISSING" ||
                                 d.Code.Contains("TRUNCATED") ||
                                 d.Code.Contains("LIMIT") ||
                                 d.Code.Contains("INCOMPLETE")), ct);

                            var metadataFailed = matchedCandidate.MetadataRunId.HasValue && await db.MetadataRuns.AsNoTracking()
                                .AnyAsync(m => m.Id == matchedCandidate.MetadataRunId.Value && m.Status != RunStatus.Completed, ct);

                            if (hasIncompleteDiagnostics || metadataFailed)
                            {
                                analysisFailureReason = "analysis coverage incomplete or truncated";
                            }
                            else if (policy.BlockOnCriticalFindings && matchedCandidate.CriticalCount > 0)
                            {
                                analysisFailureReason = $"{matchedCandidate.CriticalCount} critical finding(s) on merged target revision";
                            }
                            else
                            {
                                verifiedRunId = matchedCandidate.RunId;
                                verifiedSnapId = matchedCandidate.SnapshotId;
                                verifiedRuleSet = matchedCandidate.RuleSetVersion;
                                verifiedScore = matchedCandidate.Score;
                            }
                        }
                    }
                }

                if (verifiedRunId.HasValue)
                    analysisOkCount++;
                else if (analysisReq)
                    analysisBlockers.Add($"PR #{pr.ProviderPrNumber}: {analysisFailureReason ?? "deterministic analysis missing"}");

                if (isMerged && targetMatches && (!reviewReq || prApproved) && (!analysisReq || verifiedRunId.HasValue))
                {
                    verifiedPrs.Add(new VerifiedPrEvidence(
                        pr.Id, pr.ProviderPrNumber, pr.SourceBranch, pr.TargetBranch,
                        pr.HeadCommitSha, pr.MergeCommitSha, verifiedRunId, verifiedSnapId, verifiedRuleSet, verifiedScore));
                }
            }

            var hasRequiredPrs = linkedDeliveryPrs.Count > 0;
            var allPrsMerged = explicitPrValid && hasRequiredPrs && mergedOkCount == linkedDeliveryPrs.Count;
            var allPrsApproved = explicitPrValid && hasRequiredPrs && reviewOkCount == linkedDeliveryPrs.Count;
            var allPrsAnalyzed = explicitPrValid && hasRequiredPrs && analysisOkCount == linkedDeliveryPrs.Count;
            var allDeliveryPrsCoherent = explicitPrValid && hasRequiredPrs && verifiedPrs.Count == linkedDeliveryPrs.Count;

            gates.Add(new("pull_request_merged", prMergedReq, allPrsMerged && allDeliveryPrsCoherent,
                !explicitPrValid
                    ? "Supplied PullRequestId is not a valid linked delivery PR for this work item."
                    : !hasRequiredPrs
                        ? "No required delivery pull request is linked to this code work item."
                        : allPrsMerged && allDeliveryPrsCoherent
                            ? $"All {verifiedPrs.Count} required delivery PR(s) merged into '{requiredTargetBranch ?? verifiedPrs[0].TargetBranch}': {string.Join(", ", verifiedPrs.Select(p => $"#{p.ProviderPrNumber}"))}."
                            : "Required delivery PR(s) not merged: " + string.Join("; ", mergeBlockers.Count > 0 ? mergeBlockers : reviewBlockers.Concat(analysisBlockers))));

            gates.Add(new("review_approval", reviewReq, allPrsApproved && allDeliveryPrsCoherent,
                !hasRequiredPrs
                    ? "No required delivery PR linked for code review verification."
                    : allPrsApproved && allDeliveryPrsCoherent
                        ? $"Non-stale authorized review approvals verified on all {verifiedPrs.Count} required delivery PR(s)."
                        : "Review approval missing on required delivery PR(s): " + string.Join("; ", reviewBlockers.Count > 0 ? reviewBlockers : mergeBlockers.Concat(analysisBlockers))));

            gates.Add(new("deterministic_analysis", analysisReq, allPrsAnalyzed && allDeliveryPrsCoherent,
                !hasRequiredPrs
                    ? "No required delivery PR linked for deterministic analysis verification."
                    : allPrsAnalyzed && allDeliveryPrsCoherent
                        ? $"Completed deterministic post-merge analysis verified on all {verifiedPrs.Count} required delivery PR(s)."
                        : "Deterministic analysis gate failed: " + string.Join("; ", analysisBlockers.Count > 0 ? analysisBlockers : mergeBlockers)));

            var testReq = ReadPolicyBool(policy.DefaultCodeAcceptancePolicyJson, "requireTestingEvidence", false);
            var hasTestEvidence = !string.IsNullOrWhiteSpace(testingEvidence);
            gates.Add(new("testing_evidence", testReq, hasTestEvidence,
                hasTestEvidence ? "Testing evidence provided by actor." : "No automated or manual test evidence attached."));
        }
        else
        {
            var delivReq = ReadPolicyBool(policy.DefaultNonCodeAcceptancePolicyJson, "requireDeliverables", false);
            var attachmentCount = await db.WorkItemAttachments.AsNoTracking().CountAsync(a => a.WorkItemId == item.Id, ct);
            var hasDeliv = attachmentCount > 0 || !string.IsNullOrWhiteSpace(deliverablesSummary);
            gates.Add(new("deliverables", delivReq, hasDeliv,
                hasDeliv ? $"{attachmentCount} attachment(s) / deliverable summary present." : "No deliverable attachment or summary provided yet."));
        }

        // Branch-aware findings remediation gate applies to ANY work item linked to static analysis findings.
        var linkedFindings = await db.WorkItemFindingLinks.AsNoTracking().Where(f => f.WorkItemId == item.Id).ToListAsync(ct);
        if (linkedFindings.Count > 0)
        {
            var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
            var defaultTarget = repo?.DefaultBranch ?? "main";
            var unresolvedBranchFindings = new List<string>();
            foreach (var lf in linkedFindings)
            {
                var targetBranch = !string.IsNullOrWhiteSpace(lf.BranchName) ? lf.BranchName.Trim() : defaultTarget;

                var branchState = await db.BranchFindingStates.AsNoTracking()
                    .FirstOrDefaultAsync(b => b.ProjectId == projectId && b.BranchName == targetBranch && b.StableFindingKey == lf.StableFindingKey, ct);

                var verifiedFixedWithCompatibleRule =
                    branchState is not null &&
                    branchState.Status == BranchFindingStatus.VerifiedFixed &&
                    !string.IsNullOrWhiteSpace(branchState.VerifiedFixedCommitSha) &&
                    AreRuleSetVersionsCompatible(branchState.VerifiedRuleSetVersion, GodForge.Infrastructure.Analysis.DeterministicHealthEngine.CurrentRuleSetVersion);

                var resolvedOnTargetBranch = branchState is not null &&
                    (verifiedFixedWithCompatibleRule ||
                     branchState.Status is BranchFindingStatus.Suppressed or BranchFindingStatus.Ignored or BranchFindingStatus.FalsePositive);

                if (!resolvedOnTargetBranch)
                {
                    var st = branchState is null ? "not_evaluated" : branchState.Status.ToString().ToLowerInvariant();
                    unresolvedBranchFindings.Add($"{lf.StableFindingKey} on '{targetBranch}' ({st})");
                }
            }

            var findingsReq = ReadPolicyBool(policy.DefaultCodeAcceptancePolicyJson, "requireFindingsAddressed", true);
            gates.Add(new("findings_addressed", findingsReq, unresolvedBranchFindings.Count == 0,
                unresolvedBranchFindings.Count == 0
                    ? "All linked findings are verified fixed (with compatible rules) or dispositioned on the required target branch."
                    : "Unresolved branch findings: " + string.Join("; ", unresolvedBranchFindings)));
        }

        return new AcceptanceEvaluationResult(gates, verifiedPrs);
    }

    private async Task<List<WorkItemSummaryDto>> ProjectWorkItemSummariesAsync(Guid projectId, IReadOnlyList<WorkItem> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Select(r => r.Id).ToList();
        var keys = rows.Select(r => r.Key).ToList();

        var userIds = rows.Select(r => (Guid?)r.ReporterUserId)
            .Concat(rows.Select(r => r.PrimaryAssigneeUserId))
            .Concat(rows.Select(r => r.ReviewerUserId));
        var names = await LoadUserNamesAsync(userIds, ct);

        var milestoneIds = rows.Where(r => r.MilestoneId.HasValue).Select(r => r.MilestoneId!.Value).Distinct().ToList();
        var milestones = milestoneIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Milestones.AsNoTracking().Where(m => milestoneIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Title, ct);

        var parentIds = rows.Where(r => r.ParentWorkItemId.HasValue).Select(r => r.ParentWorkItemId!.Value).Distinct().ToList();
        var parentKeys = parentIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.WorkItems.AsNoTracking().Where(w => parentIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Key, ct);

        var checklistStats = await db.WorkItemChecklistItems.AsNoTracking()
            .Where(c => ids.Contains(c.WorkItemId))
            .GroupBy(c => c.WorkItemId)
            .Select(g => new { Id = g.Key, Total = g.Count(), Done = g.Count(x => x.IsCompleted) })
            .ToDictionaryAsync(x => x.Id, ct);

        var prCounts = await db.WorkItemGitLinks.AsNoTracking()
            .Where(l => ids.Contains(l.WorkItemId) && l.PullRequestId != null)
            .GroupBy(l => l.WorkItemId)
            .Select(g => new { Id = g.Key, Count = g.Select(x => x.PullRequestId).Distinct().Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);

        var findingCounts = await db.WorkItemFindingLinks.AsNoTracking()
            .Where(f => ids.Contains(f.WorkItemId))
            .GroupBy(f => f.WorkItemId)
            .Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);

        var discussionCounts = await db.ReviewThreads.AsNoTracking()
            .Where(t => t.ProjectId == projectId && t.ContextType == ReviewContextType.WorkItem && keys.Contains(t.TargetId))
            .GroupBy(t => t.TargetId)
            .Select(g => new { Key = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, StringComparer.OrdinalIgnoreCase, ct);

        var subtaskStats = await db.WorkItems.AsNoTracking()
            .Where(w => w.ProjectId == projectId && w.ParentWorkItemId != null && ids.Contains(w.ParentWorkItemId.Value) && w.Status != WorkItemStatus.Cancelled)
            .GroupBy(w => w.ParentWorkItemId!.Value)
            .Select(g => new { ParentId = g.Key, Total = g.Count(), Done = g.Count(x => x.Status == WorkItemStatus.Done) })
            .ToDictionaryAsync(x => x.ParentId, ct);

        var linkedPrStatusRows = await (
            from l in db.WorkItemGitLinks.AsNoTracking()
            join pr in db.PullRequests.AsNoTracking() on l.PullRequestId equals pr.Id
            where ids.Contains(l.WorkItemId) && l.PullRequestId != null
            orderby pr.UpdatedAt descending
            select new { l.WorkItemId, pr.State }
        ).ToListAsync(ct);
        var prStatusByItem = linkedPrStatusRows
            .GroupBy(x => x.WorkItemId)
            .ToDictionary(g => g.Key, g => g.First().State.ToString().ToLowerInvariant());

        var policy = await db.ProjectDeliveryPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        var plan = await db.ProjectPlans.AsNoTracking().FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        var tz = CanonicalDeadlinePolicy.ResolveProjectTimezone(plan, policy);
        var dueSoonWindow = CanonicalDeadlinePolicy.ResolveDueSoonWindowDays(policy);
        var today = CanonicalDeadlinePolicy.ResolveProjectDate(clock.UtcNow, tz);

        return rows.Select(w =>
        {
            checklistStats.TryGetValue(w.Id, out var cs);
            subtaskStats.TryGetValue(w.Id, out var st);
            var dl = CanonicalDeadlinePolicy.ClassifyWorkItem(w.Status, w.DueDate, today, tz, dueSoonWindow);
            return new WorkItemSummaryDto(
                w.Id, w.ProjectId, w.Key, w.Title, WorkItem.ToApiType(w.Type), WorkItem.ToApiStatus(w.Status),
                w.Priority, w.WorkflowMode == WorkItemWorkflowMode.Lightweight ? "lightweight" : "code_review",
                w.ReporterUserId, names.GetValueOrDefault(w.ReporterUserId, "Member"),
                w.PrimaryAssigneeUserId, w.PrimaryAssigneeUserId.HasValue ? names.GetValueOrDefault(w.PrimaryAssigneeUserId.Value) : null,
                w.ReviewerUserId, w.ReviewerUserId.HasValue ? names.GetValueOrDefault(w.ReviewerUserId.Value) : null,
                w.AcceptanceOwnerUserId, w.NeedsReassignment, w.ReassignmentReason,
                w.StartDate, w.DueDate, w.EstimatedEffort, w.EstimationUnit,
                w.MilestoneId, w.MilestoneId.HasValue ? milestones.GetValueOrDefault(w.MilestoneId.Value) : null,
                w.SprintId, w.ParentWorkItemId, w.ParentWorkItemId.HasValue ? parentKeys.GetValueOrDefault(w.ParentWorkItemId.Value) : null,
                DeserializeStringList(w.LabelsJson), w.IsBlocked, w.BlockedReason, w.ExcludeFromProgress,
                cs?.Done ?? 0, cs?.Total ?? 0,
                prCounts.GetValueOrDefault(w.Id, 0),
                findingCounts.GetValueOrDefault(w.Id, 0),
                discussionCounts.GetValueOrDefault(w.Key, 0),
                w.BoardColumnOrder, w.Version, w.UpdatedAt, w.IsInApprovedPlan,
                w.EstimatedDurationDays,
                DeserializeStringList(w.RequiredSkillsJson),
                DeserializeStringList(w.RelatedModuleKeysJson),
                st?.Total ?? 0,
                st?.Done ?? 0,
                prStatusByItem.GetValueOrDefault(w.Id),
                dl.Bucket,
                dl.DaysUntilDue);
        }).ToList();
    }

    private async Task<WorkItemDetailDto> BuildWorkItemDetailAsync(Guid projectId, WorkItem item, CancellationToken ct)
    {
        var summary = (await ProjectWorkItemSummariesAsync(projectId, [item], ct)).Single();

        var subtasks = await ProjectWorkItemSummariesAsync(projectId,
            await db.WorkItems.AsNoTracking().Where(w => w.ProjectId == projectId && w.ParentWorkItemId == item.Id).OrderBy(w => w.SequenceNumber).ToListAsync(ct), ct);

        var checklist = await db.WorkItemChecklistItems.AsNoTracking()
            .Where(c => c.WorkItemId == item.Id).OrderBy(c => c.SortOrder)
            .Select(c => new WorkItemChecklistDto(c.Id, c.Title, c.IsCompleted, c.CompletedBy, c.CompletedAt, c.SortOrder))
            .ToListAsync(ct);

        var rawDeps = await db.WorkItemDependencies.AsNoTracking()
            .Where(d => d.ProjectId == projectId && (d.SourceWorkItemId == item.Id || d.TargetWorkItemId == item.Id))
            .ToListAsync(ct);
        var otherIds = rawDeps.Select(d => d.SourceWorkItemId == item.Id ? d.TargetWorkItemId : d.SourceWorkItemId).Distinct().ToList();
        var others = otherIds.Count == 0
            ? new Dictionary<Guid, WorkItem>()
            : await db.WorkItems.AsNoTracking().Where(w => otherIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, ct);

        var depDtos = rawDeps.Select(d =>
        {
            var isOutgoing = d.SourceWorkItemId == item.Id;
            var otherId = isOutgoing ? d.TargetWorkItemId : d.SourceWorkItemId;
            others.TryGetValue(otherId, out var other);
            var relLabel = (d.RelationType, isOutgoing) switch
            {
                (WorkItemDependencyType.Blocks, true) => "blocks",
                (WorkItemDependencyType.Blocks, false) => "is_blocked_by",
                (WorkItemDependencyType.Duplicates, true) => "duplicates",
                (WorkItemDependencyType.Duplicates, false) => "duplicated_by",
                _ => "relates_to"
            };
            return new WorkItemDependencyDto(
                d.Id, otherId, other?.Key ?? "?", other?.Title ?? "Unknown",
                other is not null ? WorkItem.ToApiStatus(other.Status) : "unknown",
                isOutgoing ? "outgoing" : "incoming", relLabel);
        }).ToList();

        var efforts = await db.WorkItemEffortLogs.AsNoTracking().Where(e => e.WorkItemId == item.Id).OrderByDescending(e => e.LoggedDate).ToListAsync(ct);
        var history = await db.WorkItemStatusHistories.AsNoTracking().Where(h => h.WorkItemId == item.Id).OrderByDescending(h => h.CreatedAt).ToListAsync(ct);
        var attachments = await db.WorkItemAttachments.AsNoTracking().Where(a => a.WorkItemId == item.Id).OrderByDescending(a => a.CreatedAt).ToListAsync(ct);
        var acceptances = await db.WorkItemAcceptances.AsNoTracking().Where(a => a.WorkItemId == item.Id).OrderByDescending(a => a.CreatedAt).ToListAsync(ct);

        var actorNames = await LoadUserNamesAsync(
            efforts.Select(e => (Guid?)e.UserId)
                .Concat(history.Select(h => (Guid?)h.ActorUserId))
                .Concat(attachments.Select(a => (Guid?)a.UploadedBy))
                .Concat(acceptances.Select(a => (Guid?)a.ActorUserId)), ct);

        var effortDtos = efforts.Select(e => new WorkItemEffortLogDto(e.Id, e.UserId, actorNames.GetValueOrDefault(e.UserId, "Member"), e.Amount, e.Unit, e.LoggedDate, e.Notes, e.CreatedAt)).ToList();
        var historyDtos = history.Select(h => new WorkItemStatusHistoryDto(h.Id, h.FromStatus, h.ToStatus, h.ActorUserId, actorNames.GetValueOrDefault(h.ActorUserId, "Member"), h.Reason, h.CreatedAt)).ToList();
        var attachmentDtos = attachments.Select(a => new WorkItemAttachmentDto(a.Id, a.VaultAssetId, a.FileName, a.ContentType, a.SizeBytes, a.ExternalReference, a.UploadedBy, actorNames.GetValueOrDefault(a.UploadedBy, "Member"), a.CreatedAt)).ToList();
        var acceptanceDtos = acceptances.Select(a => new WorkItemAcceptanceDto(a.Id, a.Action.ToString().ToLowerInvariant(), a.ActorUserId, actorNames.GetValueOrDefault(a.ActorUserId, "Member"), a.TargetCommitSha, a.PullRequestId, a.EvidenceJson, a.Notes, a.CreatedAt)).ToList();

        var rawGitLinks = await db.WorkItemGitLinks.AsNoTracking().Where(l => l.WorkItemId == item.Id).OrderByDescending(l => l.CreatedAt).ToListAsync(ct);
        var prIds = rawGitLinks.Where(l => l.PullRequestId.HasValue).Select(l => l.PullRequestId!.Value).Distinct().ToList();
        var prMap = prIds.Count == 0
            ? new Dictionary<Guid, PullRequestProjection>()
            : await db.PullRequests.AsNoTracking().Where(p => prIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);

        var gitLinkDtos = rawGitLinks.Select(l =>
        {
            PullRequestProjection? pr = l.PullRequestId.HasValue && prMap.TryGetValue(l.PullRequestId.Value, out var found) ? found : null;
            return new WorkItemGitLinkDto(
                l.Id,
                l.TargetType switch { WorkItemGitLinkTargetType.Branch => "branch", WorkItemGitLinkTargetType.Commit => "commit", _ => "pull_request" },
                l.BranchName, l.CommitSha, l.PullRequestId, pr?.ProviderPrNumber, pr?.State.ToString().ToLowerInvariant(),
                l.LinkMethod.ToString().ToLowerInvariant(), l.ProvenanceText, l.CreatedAt, l.IsDeliveryEvidence);
        }).ToList();

        var rawFindingLinks = await db.WorkItemFindingLinks.AsNoTracking().Where(f => f.WorkItemId == item.Id).ToListAsync(ct);
        var fKeys = rawFindingLinks.Select(f => f.StableFindingKey).Distinct().ToList();
        var fStates = fKeys.Count == 0
            ? new Dictionary<string, FindingState>()
            : await db.FindingStates.AsNoTracking().Where(f => f.ProjectId == projectId && fKeys.Contains(f.StableFindingKey))
                .ToDictionaryAsync(f => f.StableFindingKey, StringComparer.Ordinal, ct);

        var findingDtos = rawFindingLinks.Select(f =>
        {
            fStates.TryGetValue(f.StableFindingKey, out var fs);
            return new WorkItemFindingLinkDto(
                f.Id, f.StableFindingKey, f.BranchName, fs?.RuleCode, fs?.Priority,
                fs is not null ? FindingState.ToApiString(fs.Status) : null, f.CreatedAt);
        }).ToList();

        var discussions = await ProjectThreadDtosAsync(projectId,
            await db.ReviewThreads.AsNoTracking().Where(t => t.ProjectId == projectId && t.ContextType == ReviewContextType.WorkItem && t.TargetId == item.Key)
                .OrderByDescending(t => t.UpdatedAt).ToListAsync(ct), ct);

        var gates = await EvaluateAcceptanceGatesAsync(projectId, item, null, null, null, ct);

        return new WorkItemDetailDto(
            summary,
            item.Description,
            DeserializeStringList(item.AcceptanceCriteriaJson),
            subtasks,
            checklist,
            depDtos,
            effortDtos,
            historyDtos,
            gitLinkDtos,
            findingDtos,
            attachmentDtos,
            acceptanceDtos,
            discussions,
            gates,
            efforts.Sum(e => e.Amount));
    }
}
