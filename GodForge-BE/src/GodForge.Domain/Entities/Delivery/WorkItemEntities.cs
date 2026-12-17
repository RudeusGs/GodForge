using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Delivery;

/// <summary>
/// Concurrency-safe monotonic sequence per project for human-readable work item identifiers (e.g., GF-024).
/// </summary>
public sealed class ProjectWorkItemSequence
{
    public Guid ProjectId { get; private set; }
    public string Prefix { get; private set; } = "GF";
    public int NextNumber { get; private set; } = 1;
    public DateTimeOffset UpdatedAt { get; private set; }

    private ProjectWorkItemSequence() { }

    public static ProjectWorkItemSequence Create(Guid projectId, string prefix, DateTimeOffset now)
        => new()
        {
            ProjectId = projectId,
            Prefix = ProjectDeliveryPolicy.NormalizePrefix(prefix),
            NextNumber = 1,
            UpdatedAt = now
        };

    public (int Number, string Key) AllocateNext(DateTimeOffset now)
    {
        var num = NextNumber;
        NextNumber = checked(NextNumber + 1);
        UpdatedAt = now;
        var key = $"{Prefix}-{num:D3}";
        return (num, key);
    }

    public void UpdatePrefix(string prefix, DateTimeOffset now)
    {
        Prefix = ProjectDeliveryPolicy.NormalizePrefix(prefix);
        UpdatedAt = now;
    }
}

public sealed class WorkItem : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public int SequenceNumber { get; private set; }
    public string Key { get; private set; } = default!;
    public string Title { get; private set; } = default!;
    public string Description { get; private set; } = string.Empty;
    public WorkItemType Type { get; private set; } = WorkItemType.Task;
    public WorkItemStatus Status { get; private set; } = WorkItemStatus.Backlog;
    public string Priority { get; private set; } = "medium";
    public WorkItemWorkflowMode WorkflowMode { get; private set; } = WorkItemWorkflowMode.CodeReview;
    public Guid ReporterUserId { get; private set; }
    public Guid? PrimaryAssigneeUserId { get; private set; }
    public Guid? ReviewerUserId { get; private set; }
    public Guid? AcceptanceOwnerUserId { get; private set; }
    public bool NeedsReassignment { get; private set; }
    public string? ReassignmentReason { get; private set; }
    public DateOnly? StartDate { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public decimal? EstimatedEffort { get; private set; }
    public decimal? EstimatedDurationDays { get; private set; }
    public string EstimationUnit { get; private set; } = "points";
    public Guid? MilestoneId { get; private set; }
    public Guid? SprintId { get; private set; }
    public Guid? ParentWorkItemId { get; private set; }
    public string LabelsJson { get; private set; } = "[]";
    public string RequiredSkillsJson { get; private set; } = "[]";
    public string RelatedModuleKeysJson { get; private set; } = "[]";
    public string AcceptanceCriteriaJson { get; private set; } = "[]";
    public bool IsBlocked { get; private set; }
    public string? BlockedReason { get; private set; }
    public bool ExcludeFromProgress { get; private set; }
    public bool IsInApprovedPlan { get; private set; } = true;
    public bool WasReopened { get; private set; }
    public int SortOrder { get; private set; }
    public int BoardColumnOrder { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset? AcceptedAt { get; private set; }
    public Guid? AcceptedBy { get; private set; }
    public int Version { get; private set; } = 1;

    private WorkItem() { }

    public static WorkItem Create(
        Guid projectId,
        int sequenceNumber,
        string key,
        string title,
        string? description,
        WorkItemType type,
        string? priority,
        WorkItemWorkflowMode? workflowMode,
        Guid reporterUserId,
        Guid? primaryAssigneeUserId,
        Guid? reviewerUserId,
        Guid? acceptanceOwnerUserId,
        DateOnly? startDate,
        DateOnly? dueDate,
        decimal? estimatedEffort,
        string estimationUnit,
        Guid? milestoneId,
        Guid? sprintId,
        Guid? parentWorkItemId,
        string? labelsJson,
        string? acceptanceCriteriaJson,
        DateTimeOffset now,
        bool isInApprovedPlan = true,
        decimal? estimatedDurationDays = null,
        string? requiredSkillsJson = null,
        string? relatedModuleKeysJson = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        EnumGuard.ThrowIfUndefined(type, nameof(type));
        if (startDate.HasValue && dueDate.HasValue && dueDate.Value < startDate.Value)
            throw new ArgumentException("Due date cannot precede start date.");

        var resolvedWorkflow = workflowMode ?? (type is WorkItemType.Asset or WorkItemType.Documentation
            ? WorkItemWorkflowMode.Lightweight
            : WorkItemWorkflowMode.CodeReview);

        return new WorkItem
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            SequenceNumber = sequenceNumber,
            Key = key.Trim().ToUpperInvariant(),
            Title = title.Trim(),
            Description = description?.Trim() ?? string.Empty,
            Type = type,
            Status = WorkItemStatus.Backlog,
            Priority = NormalizePriority(priority),
            WorkflowMode = resolvedWorkflow,
            ReporterUserId = reporterUserId,
            PrimaryAssigneeUserId = primaryAssigneeUserId,
            ReviewerUserId = reviewerUserId,
            AcceptanceOwnerUserId = acceptanceOwnerUserId,
            StartDate = startDate,
            DueDate = dueDate,
            EstimatedEffort = estimatedEffort is > 0 ? estimatedEffort : null,
            EstimatedDurationDays = estimatedDurationDays is >= 0 ? Math.Round(estimatedDurationDays.Value, 2) : null,
            EstimationUnit = ProjectDeliveryPolicy.NormalizeEstimationUnit(estimationUnit),
            MilestoneId = milestoneId,
            SprintId = sprintId,
            ParentWorkItemId = parentWorkItemId,
            LabelsJson = string.IsNullOrWhiteSpace(labelsJson) ? "[]" : labelsJson,
            RequiredSkillsJson = string.IsNullOrWhiteSpace(requiredSkillsJson) ? "[]" : requiredSkillsJson,
            RelatedModuleKeysJson = string.IsNullOrWhiteSpace(relatedModuleKeysJson) ? "[]" : relatedModuleKeysJson,
            AcceptanceCriteriaJson = string.IsNullOrWhiteSpace(acceptanceCriteriaJson) ? "[]" : acceptanceCriteriaJson,
            IsInApprovedPlan = isInApprovedPlan,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void UpdateDetails(
        string? title,
        string? description,
        WorkItemType? type,
        string? priority,
        WorkItemWorkflowMode? workflowMode,
        Guid? primaryAssigneeUserId,
        bool updateAssignee,
        Guid? reviewerUserId,
        bool updateReviewer,
        Guid? acceptanceOwnerUserId,
        bool updateAcceptanceOwner,
        DateOnly? startDate,
        bool updateStartDate,
        DateOnly? dueDate,
        bool updateDueDate,
        decimal? estimatedEffort,
        bool updateEstimatedEffort,
        Guid? milestoneId,
        bool updateMilestone,
        Guid? sprintId,
        bool updateSprint,
        Guid? parentWorkItemId,
        bool updateParent,
        string? labelsJson,
        string? acceptanceCriteriaJson,
        bool? excludeFromProgress,
        int? boardColumnOrder,
        int expectedVersion,
        DateTimeOffset now,
        bool? isInApprovedPlan = null,
        decimal? estimatedDurationDays = null,
        bool updateEstimatedDurationDays = false,
        string? requiredSkillsJson = null,
        string? relatedModuleKeysJson = null)
    {
        if (Version != expectedVersion)
            throw new InvalidOperationException("Concurrency conflict on work item.");

        if (!string.IsNullOrWhiteSpace(title)) Title = title.Trim();
        if (description is not null) Description = description.Trim();
        if (type.HasValue)
        {
            EnumGuard.ThrowIfUndefined(type.Value, nameof(type));
            Type = type.Value;
        }
        if (!string.IsNullOrWhiteSpace(priority)) Priority = NormalizePriority(priority);
        if (workflowMode.HasValue)
        {
            EnumGuard.ThrowIfUndefined(workflowMode.Value, nameof(workflowMode));
            WorkflowMode = workflowMode.Value;
        }
        if (updateAssignee)
        {
            PrimaryAssigneeUserId = primaryAssigneeUserId;
            if (primaryAssigneeUserId.HasValue)
            {
                NeedsReassignment = false;
                ReassignmentReason = null;
            }
        }
        if (updateReviewer) ReviewerUserId = reviewerUserId;
        if (updateAcceptanceOwner) AcceptanceOwnerUserId = acceptanceOwnerUserId;
        if (updateStartDate) StartDate = startDate;
        if (updateDueDate) DueDate = dueDate;
        if (StartDate.HasValue && DueDate.HasValue && DueDate.Value < StartDate.Value)
            throw new ArgumentException("Due date cannot precede start date.");
        if (updateEstimatedEffort) EstimatedEffort = estimatedEffort is > 0 ? estimatedEffort : null;
        if (updateEstimatedDurationDays) EstimatedDurationDays = estimatedDurationDays is >= 0 ? Math.Round(estimatedDurationDays.Value, 2) : null;
        if (updateMilestone) MilestoneId = milestoneId;
        if (updateSprint) SprintId = sprintId;
        if (updateParent) ParentWorkItemId = parentWorkItemId;
        if (labelsJson is not null) LabelsJson = string.IsNullOrWhiteSpace(labelsJson) ? "[]" : labelsJson;
        if (requiredSkillsJson is not null) RequiredSkillsJson = string.IsNullOrWhiteSpace(requiredSkillsJson) ? "[]" : requiredSkillsJson;
        if (relatedModuleKeysJson is not null) RelatedModuleKeysJson = string.IsNullOrWhiteSpace(relatedModuleKeysJson) ? "[]" : relatedModuleKeysJson;
        if (acceptanceCriteriaJson is not null) AcceptanceCriteriaJson = string.IsNullOrWhiteSpace(acceptanceCriteriaJson) ? "[]" : acceptanceCriteriaJson;
        if (excludeFromProgress.HasValue) ExcludeFromProgress = excludeFromProgress.Value;
        if (isInApprovedPlan.HasValue) IsInApprovedPlan = isInApprovedPlan.Value;
        if (boardColumnOrder.HasValue) BoardColumnOrder = boardColumnOrder.Value;

        Version++;
        UpdatedAt = now;
    }

    public static bool IsValidTransition(WorkItemStatus from, WorkItemStatus to, WorkItemWorkflowMode mode)
    {
        if (from == to) return false;
        if (to == WorkItemStatus.Cancelled) return from != WorkItemStatus.Done;
        if (from == WorkItemStatus.Cancelled) return to is WorkItemStatus.Backlog or WorkItemStatus.Ready;
        if (from == WorkItemStatus.Done) return to is WorkItemStatus.InProgress or WorkItemStatus.Ready or WorkItemStatus.ChangesRequested;

        return (from, to, mode) switch
        {
            (WorkItemStatus.Backlog, WorkItemStatus.Ready, _) => true,
            (WorkItemStatus.Backlog, WorkItemStatus.InProgress, _) => true,
            (WorkItemStatus.Ready, WorkItemStatus.Backlog, _) => true,
            (WorkItemStatus.Ready, WorkItemStatus.InProgress, _) => true,
            (WorkItemStatus.InProgress, WorkItemStatus.Ready, _) => true,
            (WorkItemStatus.InProgress, WorkItemStatus.InReview, _) => true,
            (WorkItemStatus.InProgress, WorkItemStatus.AwaitingAcceptance, WorkItemWorkflowMode.Lightweight) => true,
            (WorkItemStatus.InReview, WorkItemStatus.ChangesRequested, _) => true,
            (WorkItemStatus.InReview, WorkItemStatus.AwaitingAcceptance, _) => true,
            (WorkItemStatus.InReview, WorkItemStatus.InProgress, _) => true,
            (WorkItemStatus.ChangesRequested, WorkItemStatus.InProgress, _) => true,
            (WorkItemStatus.ChangesRequested, WorkItemStatus.InReview, _) => true,
            (WorkItemStatus.AwaitingAcceptance, WorkItemStatus.Done, _) => true,
            (WorkItemStatus.AwaitingAcceptance, WorkItemStatus.ChangesRequested, _) => true,
            (WorkItemStatus.AwaitingAcceptance, WorkItemStatus.InProgress, _) => true,
            _ => false
        };
    }

    public WorkItemStatus TransitionTo(WorkItemStatus target, int expectedVersion, DateTimeOffset now, Guid? acceptedBy = null)
    {
        if (Version != expectedVersion)
            throw new InvalidOperationException("Concurrency conflict on work item.");
        EnumGuard.ThrowIfUndefined(target, nameof(target));
        if (!IsValidTransition(Status, target, WorkflowMode))
            throw new InvalidOperationException($"Transition from '{ToApiStatus(Status)}' to '{ToApiStatus(target)}' is not allowed under '{WorkflowMode}' workflow.");

        var previous = Status;
        Status = target;
        if (target == WorkItemStatus.Done)
        {
            CompletedAt = now;
            AcceptedAt = now;
            AcceptedBy = acceptedBy;
        }
        else if (previous == WorkItemStatus.Done)
        {
            WasReopened = true;
            CompletedAt = null;
        }

        Version++;
        UpdatedAt = now;
        return previous;
    }

    public void UpdateBlockedState(bool isBlocked, string? reason, DateTimeOffset now)
    {
        if (IsBlocked == isBlocked && string.Equals(BlockedReason, reason, StringComparison.Ordinal))
            return;
        IsBlocked = isBlocked;
        BlockedReason = isBlocked ? reason : null;
        UpdatedAt = now;
    }

    public void FlagNeedsReassignment(string reason, DateTimeOffset now)
    {
        if (Status is WorkItemStatus.Done or WorkItemStatus.Cancelled) return;
        NeedsReassignment = true;
        ReassignmentReason = reason.Trim();
        Version++;
        UpdatedAt = now;
    }

    /// <summary>
    /// Increments the aggregate concurrency token when child evidence, checklist,
    /// finding link, or dependency state mutates so concurrent acceptance transactions fail closed.
    /// </summary>
    public void TouchVersion(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }

    public static string NormalizePriority(string? priority) => (priority ?? "medium").Trim().ToLowerInvariant() switch
    {
        "low" => "low",
        "medium" => "medium",
        "high" => "high",
        "critical" => "critical",
        _ => "medium"
    };

    public static string ToApiStatus(WorkItemStatus status) => status switch
    {
        WorkItemStatus.Backlog => "backlog",
        WorkItemStatus.Ready => "ready",
        WorkItemStatus.InProgress => "in_progress",
        WorkItemStatus.InReview => "in_review",
        WorkItemStatus.ChangesRequested => "changes_requested",
        WorkItemStatus.AwaitingAcceptance => "awaiting_acceptance",
        WorkItemStatus.Done => "done",
        WorkItemStatus.Cancelled => "cancelled",
        _ => "backlog"
    };

    public static WorkItemStatus ParseStatus(string status) => (status ?? string.Empty).Trim().ToLowerInvariant().Replace("-", "_") switch
    {
        "backlog" => WorkItemStatus.Backlog,
        "ready" => WorkItemStatus.Ready,
        "in_progress" or "inprogress" => WorkItemStatus.InProgress,
        "in_review" or "inreview" => WorkItemStatus.InReview,
        "changes_requested" or "changesrequested" => WorkItemStatus.ChangesRequested,
        "awaiting_acceptance" or "awaitingacceptance" => WorkItemStatus.AwaitingAcceptance,
        "done" => WorkItemStatus.Done,
        "cancelled" or "canceled" => WorkItemStatus.Cancelled,
        _ => throw new ArgumentException($"Invalid work item status '{status}'.", nameof(status))
    };

    public static WorkItemType ParseType(string type) => (type ?? "task").Trim().ToLowerInvariant() switch
    {
        "epic" => WorkItemType.Epic,
        "feature" => WorkItemType.Feature,
        "task" => WorkItemType.Task,
        "bug" => WorkItemType.Bug,
        "improvement" => WorkItemType.Improvement,
        "refactoring" => WorkItemType.Refactoring,
        "asset" => WorkItemType.Asset,
        "documentation" => WorkItemType.Documentation,
        _ => throw new ArgumentException($"Invalid work item type '{type}'.", nameof(type))
    };

    public static string ToApiType(WorkItemType type) => type.ToString().ToLowerInvariant();
}

public sealed class WorkItemCollaborator : BaseEntity
{
    public Guid WorkItemId { get; private set; }
    public Guid UserId { get; private set; }
    public string Role { get; private set; } = "collaborator";
    public DateTimeOffset AddedAt { get; private set; }

    private WorkItemCollaborator() { }

    public static WorkItemCollaborator Create(Guid workItemId, Guid userId, string role, DateTimeOffset now)
        => new() { Id = Guid.NewGuid(), WorkItemId = workItemId, UserId = userId, Role = role, AddedAt = now };
}

public sealed class WorkItemEffortLog : BaseEntity
{
    public Guid WorkItemId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid UserId { get; private set; }
    public decimal Amount { get; private set; }
    public string Unit { get; private set; } = "hours";
    public DateOnly LoggedDate { get; private set; }
    public string? Notes { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private WorkItemEffortLog() { }

    public static WorkItemEffortLog Create(Guid workItemId, Guid projectId, Guid userId, decimal amount, string unit, DateOnly loggedDate, string? notes, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            WorkItemId = workItemId,
            ProjectId = projectId,
            UserId = userId,
            Amount = Math.Max(0.01m, amount),
            Unit = ProjectDeliveryPolicy.NormalizeEstimationUnit(unit),
            LoggedDate = loggedDate,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            CreatedAt = now
        };
}

public sealed class WorkItemChecklistItem : BaseEntity
{
    public Guid WorkItemId { get; private set; }
    public string Title { get; private set; } = default!;
    public bool IsCompleted { get; private set; }
    public Guid? CompletedBy { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public int SortOrder { get; private set; }

    private WorkItemChecklistItem() { }

    public static WorkItemChecklistItem Create(Guid workItemId, string title, int sortOrder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        return new WorkItemChecklistItem
        {
            Id = Guid.NewGuid(),
            WorkItemId = workItemId,
            Title = title.Trim(),
            SortOrder = sortOrder
        };
    }

    public void Toggle(bool completed, Guid actorId, DateTimeOffset now)
    {
        IsCompleted = completed;
        CompletedBy = completed ? actorId : null;
        CompletedAt = completed ? now : null;
    }

    public void Rename(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        Title = title.Trim();
    }
}

public sealed class WorkItemDependency : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public Guid SourceWorkItemId { get; private set; }
    public Guid TargetWorkItemId { get; private set; }
    public WorkItemDependencyType RelationType { get; private set; }
    public Guid CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private WorkItemDependency() { }

    public static WorkItemDependency Create(Guid projectId, Guid sourceWorkItemId, Guid targetWorkItemId, WorkItemDependencyType relationType, Guid createdBy, DateTimeOffset now)
    {
        if (sourceWorkItemId == targetWorkItemId)
            throw new ArgumentException("A work item cannot link to itself.");
        EnumGuard.ThrowIfUndefined(relationType, nameof(relationType));
        return new WorkItemDependency
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            SourceWorkItemId = sourceWorkItemId,
            TargetWorkItemId = targetWorkItemId,
            RelationType = relationType,
            CreatedBy = createdBy,
            CreatedAt = now
        };
    }
}

public sealed class WorkItemStatusHistory : BaseEntity
{
    public Guid WorkItemId { get; private set; }
    public Guid ProjectId { get; private set; }
    public string FromStatus { get; private set; } = default!;
    public string ToStatus { get; private set; } = default!;
    public Guid ActorUserId { get; private set; }
    public string? Reason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private WorkItemStatusHistory() { }

    public static WorkItemStatusHistory Create(Guid workItemId, Guid projectId, string fromStatus, string toStatus, Guid actorUserId, string? reason, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            WorkItemId = workItemId,
            ProjectId = projectId,
            FromStatus = fromStatus,
            ToStatus = toStatus,
            ActorUserId = actorUserId,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            CreatedAt = now
        };
}

public sealed class WorkItemGitLink : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public Guid WorkItemId { get; private set; }
    public Guid RepositoryId { get; private set; }
    public WorkItemGitLinkTargetType TargetType { get; private set; }
    public string? BranchName { get; private set; }
    public string? CommitSha { get; private set; }
    public Guid? PullRequestId { get; private set; }
    public WorkItemGitLinkMethod LinkMethod { get; private set; }
    public string? ProvenanceText { get; private set; }
    public bool IsDeliveryEvidence { get; private set; } = true;
    public Guid? LinkedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private WorkItemGitLink() { }

    public static WorkItemGitLink Create(
        Guid projectId,
        Guid workItemId,
        Guid repositoryId,
        WorkItemGitLinkTargetType targetType,
        string? branchName,
        string? commitSha,
        Guid? pullRequestId,
        WorkItemGitLinkMethod linkMethod,
        string? provenanceText,
        Guid? linkedByUserId,
        DateTimeOffset now,
        bool isDeliveryEvidence = true)
        => new()
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            WorkItemId = workItemId,
            RepositoryId = repositoryId,
            TargetType = targetType,
            BranchName = string.IsNullOrWhiteSpace(branchName) ? null : branchName.Trim(),
            CommitSha = string.IsNullOrWhiteSpace(commitSha) ? null : commitSha.Trim().ToLowerInvariant(),
            PullRequestId = pullRequestId,
            LinkMethod = linkMethod,
            ProvenanceText = string.IsNullOrWhiteSpace(provenanceText) ? null : provenanceText.Trim(),
            IsDeliveryEvidence = isDeliveryEvidence,
            LinkedByUserId = linkedByUserId,
            CreatedAt = now
        };

    public void SetDeliveryEvidence(bool isDeliveryEvidence, string? provenanceText = null)
    {
        IsDeliveryEvidence = isDeliveryEvidence;
        if (!string.IsNullOrWhiteSpace(provenanceText))
            ProvenanceText = provenanceText.Trim();
    }
}

public sealed class WorkItemFindingLink : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public Guid WorkItemId { get; private set; }
    public Guid? FindingStateId { get; private set; }
    public string StableFindingKey { get; private set; } = default!;
    public string? BranchName { get; private set; }
    public Guid LinkedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private WorkItemFindingLink() { }

    public static WorkItemFindingLink Create(Guid projectId, Guid workItemId, Guid? findingStateId, string stableFindingKey, string? branchName, Guid linkedByUserId, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            WorkItemId = workItemId,
            FindingStateId = findingStateId,
            StableFindingKey = stableFindingKey.Trim(),
            BranchName = string.IsNullOrWhiteSpace(branchName) ? null : branchName.Trim(),
            LinkedByUserId = linkedByUserId,
            CreatedAt = now
        };
}

public sealed class WorkItemAttachment : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public Guid WorkItemId { get; private set; }
    public Guid? VaultAssetId { get; private set; }
    public string FileName { get; private set; } = default!;
    public string ContentType { get; private set; } = "application/octet-stream";
    public long SizeBytes { get; private set; }
    public string? ExternalReference { get; private set; }
    public Guid UploadedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private WorkItemAttachment() { }

    public static WorkItemAttachment Create(Guid projectId, Guid workItemId, Guid? vaultAssetId, string fileName, string contentType, long sizeBytes, string? externalReference, Guid uploadedBy, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            WorkItemId = workItemId,
            VaultAssetId = vaultAssetId,
            FileName = fileName.Trim(),
            ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType.Trim(),
            SizeBytes = Math.Max(0, sizeBytes),
            ExternalReference = externalReference,
            UploadedBy = uploadedBy,
            CreatedAt = now
        };
}

public sealed class WorkItemAcceptance : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public Guid WorkItemId { get; private set; }
    public AcceptanceAction Action { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string? TargetCommitSha { get; private set; }
    public Guid? PullRequestId { get; private set; }
    public string EvidenceJson { get; private set; } = "{}";
    public string? Notes { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private WorkItemAcceptance() { }

    public static WorkItemAcceptance Create(
        Guid projectId,
        Guid workItemId,
        AcceptanceAction action,
        Guid actorUserId,
        string? targetCommitSha,
        Guid? pullRequestId,
        string evidenceJson,
        string? notes,
        DateTimeOffset now,
        string? idempotencyKey = null)
        => new()
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            WorkItemId = workItemId,
            Action = action,
            ActorUserId = actorUserId,
            TargetCommitSha = string.IsNullOrWhiteSpace(targetCommitSha) ? null : targetCommitSha.Trim().ToLowerInvariant(),
            PullRequestId = pullRequestId,
            EvidenceJson = string.IsNullOrWhiteSpace(evidenceJson) ? "{}" : evidenceJson,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim(),
            CreatedAt = now
        };
}

public sealed class WorkItemSavedFilter : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public string Name { get; private set; } = default!;
    public bool IsShared { get; private set; }
    public string FilterJson { get; private set; } = "{}";

    private WorkItemSavedFilter() { }

    public static WorkItemSavedFilter Create(Guid projectId, Guid ownerUserId, string name, bool isShared, string filterJson, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new WorkItemSavedFilter
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            OwnerUserId = ownerUserId,
            Name = name.Trim(),
            IsShared = isShared,
            FilterJson = string.IsNullOrWhiteSpace(filterJson) ? "{}" : filterJson,
            CreatedAt = now,
            UpdatedAt = now
        };
    }
}
