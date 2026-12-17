using GodForge.Application.Common.Models;

namespace GodForge.Application.Features.Delivery;

// --- Branch Creation & Diff ---

public sealed record CreateBranchRequestDto(string Name, string BaseRevision, string? LinkedWorkItemKey = null);

// --- Unified Discussions & Inline Source Review ---

public sealed record ReviewCommentEditDto(
    Guid Id,
    string PreviousContent,
    Guid EditedBy,
    string EditedByDisplayName,
    DateTimeOffset EditedAt);

public sealed record ReviewThreadCommentDto(
    Guid Id,
    Guid ThreadId,
    Guid AuthorId,
    string AuthorDisplayName,
    Guid? ParentCommentId,
    string Content,
    DateTimeOffset? EditedAt,
    Guid? EditedBy,
    int EditCount,
    bool IsDeleted,
    DateTimeOffset? DeletedAt,
    string? ModerationReason,
    IReadOnlyList<Guid> MentionedUserIds,
    int Version,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ReviewCommentEditDto> EditHistory);

public sealed record ReviewAnchorMappingDto(
    Guid Id,
    string TargetCommitSha,
    string? MappedFilePath,
    int? MappedStartLine,
    int? MappedEndLine,
    string MappingStatus,
    string Explanation,
    DateTimeOffset CreatedAt);

public sealed record ReviewThreadDto(
    Guid Id,
    Guid ProjectId,
    Guid? RepositoryId,
    string ContextType,
    string TargetId,
    string? Title,
    string? BranchName,
    string? CommitSha,
    string? FilePath,
    int? StartLine,
    int? EndLine,
    int? StartColumn,
    int? EndColumn,
    string? DiffSide,
    string? ContextSnippet,
    string? ContextFingerprint,
    Guid? PullRequestId,
    string? ReviewRevisionSha,
    string AnchorStatus,
    string Status,
    Guid CreatedBy,
    string CreatedByDisplayName,
    Guid? ResolvedBy,
    DateTimeOffset? ResolvedAt,
    int CommentCount,
    string Permalink,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ReviewAnchorMappingDto? LatestMapping = null);

public sealed record ReviewThreadDetailDto(
    ReviewThreadDto Thread,
    IReadOnlyList<ReviewThreadCommentDto> Comments,
    IReadOnlyList<ReviewAnchorMappingDto> AnchorMappings);

public sealed record CreateDiscussionThreadRequestDto(
    string ContextType,
    string TargetId,
    string Content,
    string? Title = null,
    string? BranchName = null,
    string? CommitSha = null,
    string? FilePath = null,
    int? StartLine = null,
    int? EndLine = null,
    int? StartColumn = null,
    int? EndColumn = null,
    string? DiffSide = null,
    Guid? PullRequestId = null,
    string? ReviewRevisionSha = null);

public sealed record AddThreadCommentRequestDto(string Content, Guid? ParentCommentId = null);
public sealed record EditThreadCommentRequestDto(string Content, int? ExpectedVersion = null);
public sealed record ModerateCommentRequestDto(string? Reason = null);
public sealed record EvaluateAnchorRequestDto(string TargetCommitSha);

// --- Pull Requests & Code Review ---

public sealed record PullRequestReviewerDto(
    Guid UserId,
    string DisplayName,
    string Role,
    string Status,
    DateTimeOffset RequestedAt,
    DateTimeOffset? RespondedAt);

public sealed record PullRequestReviewDto(
    Guid Id,
    Guid ReviewerUserId,
    string ReviewerDisplayName,
    string Decision,
    string ReviewedHeadSha,
    string? Body,
    bool IsStale,
    string? InvalidatedByCommitSha,
    DateTimeOffset? InvalidatedAt,
    DateTimeOffset CreatedAt);

public sealed record PullRequestMergeGateItemDto(
    string Gate,
    bool Passed,
    string Reason);

public sealed record PullRequestMergeReadinessDto(
    bool CanMerge,
    bool ProviderWriteSupported,
    int ValidApprovals,
    int RequiredApprovals,
    int ActiveChangeRequests,
    int UnresolvedThreads,
    IReadOnlyList<PullRequestMergeGateItemDto> Gates,
    IReadOnlyList<string> BlockerReasons);

public sealed record PullRequestAnalysisComparisonDto(
    bool BaseAnalyzed,
    bool HeadAnalyzed,
    string? BaseCommitSha,
    string? HeadCommitSha,
    int? BaseHealthScore,
    int? HeadHealthScore,
    int? HealthScoreDelta,
    int NewFindingCount,
    int NewCriticalFindingCount,
    int ResolvedFindingCount,
    int NewCycleCount,
    int AddedSceneOrResourceCount,
    int RemovedSceneOrResourceCount,
    int ChangedDependencyCount,
    bool QualityGatePassed,
    string CoverageNote,
    IReadOnlyList<string> NewFindingsSummary,
    IReadOnlyList<string> ResolvedFindingsSummary);

public sealed record PullRequestSummaryDto(
    Guid Id,
    Guid ProjectId,
    Guid RepositoryId,
    long Number,
    string Title,
    string State,
    bool IsDraft,
    string SourceBranch,
    string TargetBranch,
    string HeadCommitSha,
    string BaseCommitSha,
    string? MergeCommitSha,
    Guid? AuthorUserId,
    string? AuthorDisplayName,
    string? AuthorExternalLogin,
    string? ProviderUrl,
    string MergeableState,
    string SyncState,
    int ApprovalCount,
    int UnresolvedThreadCount,
    int LinkedWorkItemCount,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? MergedAt);

public sealed record PullRequestDetailDto(
    PullRequestSummaryDto PullRequest,
    string Description,
    string? LastSyncError,
    DateTimeOffset LastSyncedAt,
    bool ProviderWriteSupported,
    IReadOnlyList<PullRequestReviewerDto> Reviewers,
    IReadOnlyList<PullRequestReviewDto> Reviews,
    IReadOnlyList<ProviderPullRequestFileDto> Files,
    ParsedUnifiedDiffDto? Diff,
    IReadOnlyList<RepositoryCommitDto> Commits,
    IReadOnlyList<WorkItemSummaryDto> LinkedWorkItems,
    IReadOnlyList<string> LinkedFindingKeys,
    IReadOnlyList<ReviewThreadDto> Threads,
    PullRequestAnalysisComparisonDto Analysis,
    PullRequestMergeReadinessDto MergeReadiness,
    bool FilesComplete = true,
    bool CommitsComplete = true,
    int? MaxRetrievedFiles = null,
    int? MaxRetrievedCommits = null,
    string? RetrievalCompletenessNote = null);

public sealed record CreatePullRequestRequestDto(
    string Title,
    string? Description,
    string SourceBranch,
    string TargetBranch,
    bool IsDraft = false,
    IReadOnlyList<Guid>? ReviewerUserIds = null,
    IReadOnlyList<string>? WorkItemKeys = null,
    IReadOnlyList<string>? FindingKeys = null);

public sealed record SubmitPullRequestReviewRequestDto(
    string Decision,
    string? Body = null,
    string? ExpectedHeadCommitSha = null);

public sealed record PullRequestSyncResultDto(
    IReadOnlyList<PullRequestSummaryDto> PullRequests,
    bool IsComplete,
    int PagesFetched,
    int MaxPages,
    string? CompletenessNote = null);

public sealed record MergePullRequestRequestDto(
    string MergeMethod = "merge",
    string? MergeTitle = null,
    string? MergeMessage = null,
    bool DeleteSourceBranch = false,
    string? ExpectedHeadCommitSha = null);

// --- Branch-Aware Findings ---

public sealed record BranchFindingStateDto(
    Guid Id,
    string BranchName,
    string StableFindingKey,
    string Status,
    string FirstObservedCommitSha,
    string LastObservedCommitSha,
    string LastEvaluatedCommitSha,
    string? VerifiedFixedCommitSha,
    string? VerifiedRuleSetVersion,
    string? FixCommitSha,
    Guid? LinkedPullRequestId,
    string? SuppressionScope,
    string? Reason,
    int ReappearanceCount,
    DateTimeOffset UpdatedAt);

public sealed record FindingOccurrenceDto(
    Guid Id,
    string CommitSha,
    string? BranchName,
    string RuleCode,
    string RuleVersion,
    string RuleSetVersion,
    string Severity,
    string Category,
    string? FilePath,
    string? NodePath,
    int? LineNumber,
    string Message,
    bool IsSuppressed,
    DateTimeOffset ObservedAt);

public sealed record FindingBranchesSummaryDto(
    string StableFindingKey,
    IReadOnlyList<BranchFindingStateDto> Branches,
    IReadOnlyList<FindingOccurrenceDto> Occurrences,
    IReadOnlyList<WorkItemSummaryDto> LinkedWorkItems);

public sealed record ConvertFindingToWorkItemRequestDto(
    string? Title = null,
    string? BranchName = null,
    Guid? MilestoneId = null,
    Guid? AssigneeUserId = null,
    string? Priority = null,
    decimal? EstimatedEffort = null);

// --- Work Items ---

public sealed record WorkItemSummaryDto(
    Guid Id,
    Guid ProjectId,
    string Key,
    string Title,
    string Type,
    string Status,
    string Priority,
    string WorkflowMode,
    Guid ReporterUserId,
    string ReporterDisplayName,
    Guid? PrimaryAssigneeUserId,
    string? PrimaryAssigneeDisplayName,
    Guid? ReviewerUserId,
    string? ReviewerDisplayName,
    Guid? AcceptanceOwnerUserId,
    bool NeedsReassignment,
    string? ReassignmentReason,
    DateOnly? StartDate,
    DateOnly? DueDate,
    decimal? EstimatedEffort,
    string EstimationUnit,
    Guid? MilestoneId,
    string? MilestoneTitle,
    Guid? SprintId,
    Guid? ParentWorkItemId,
    string? ParentWorkItemKey,
    IReadOnlyList<string> Labels,
    bool IsBlocked,
    string? BlockedReason,
    bool ExcludeFromProgress,
    int ChecklistCompleted,
    int ChecklistTotal,
    int LinkedPrCount,
    int LinkedFindingCount,
    int DiscussionCount,
    int BoardColumnOrder,
    int Version,
    DateTimeOffset UpdatedAt,
    bool IsInApprovedPlan = true,
    decimal? EstimatedDurationDays = null,
    IReadOnlyList<string>? RequiredSkills = null,
    IReadOnlyList<string>? RelatedModuleKeys = null,
    int SubtaskCount = 0,
    int SubtaskCompletedCount = 0,
    string? LinkedPrStatus = null,
    string? DeadlineBucket = null,
    int? DaysUntilDue = null);

public sealed record WorkItemChecklistDto(
    Guid Id,
    string Title,
    bool IsCompleted,
    Guid? CompletedBy,
    DateTimeOffset? CompletedAt,
    int SortOrder);

public sealed record WorkItemDependencyDto(
    Guid Id,
    Guid OtherWorkItemId,
    string OtherWorkItemKey,
    string OtherWorkItemTitle,
    string OtherWorkItemStatus,
    string Direction,
    string RelationType);

public sealed record WorkItemEffortLogDto(
    Guid Id,
    Guid UserId,
    string UserDisplayName,
    decimal Amount,
    string Unit,
    DateOnly LoggedDate,
    string? Notes,
    DateTimeOffset CreatedAt);

public sealed record WorkItemStatusHistoryDto(
    Guid Id,
    string FromStatus,
    string ToStatus,
    Guid ActorUserId,
    string ActorDisplayName,
    string? Reason,
    DateTimeOffset CreatedAt);

public sealed record WorkItemGitLinkDto(
    Guid Id,
    string TargetType,
    string? BranchName,
    string? CommitSha,
    Guid? PullRequestId,
    long? PullRequestNumber,
    string? PullRequestState,
    string LinkMethod,
    string? ProvenanceText,
    DateTimeOffset CreatedAt,
    bool IsDeliveryEvidence = true);

public sealed record WorkItemFindingLinkDto(
    Guid Id,
    string StableFindingKey,
    string? BranchName,
    string? RuleCode,
    string? Severity,
    string? FindingStatus,
    DateTimeOffset CreatedAt);

public sealed record WorkItemAttachmentDto(
    Guid Id,
    Guid? VaultAssetId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string? ExternalReference,
    Guid UploadedBy,
    string UploadedByDisplayName,
    DateTimeOffset CreatedAt);

public sealed record WorkItemAcceptanceDto(
    Guid Id,
    string Action,
    Guid ActorUserId,
    string ActorDisplayName,
    string? TargetCommitSha,
    Guid? PullRequestId,
    string EvidenceJson,
    string? Notes,
    DateTimeOffset CreatedAt);

public sealed record WorkItemAcceptanceGateCheckDto(
    string Gate,
    bool Required,
    bool Satisfied,
    string Detail);

public sealed record WorkItemDevelopmentPanelDto(
    string WorkItemKey,
    string SuggestedBranchName,
    bool CanCreateHostedBranch,
    IReadOnlyList<WorkItemGitLinkDto> Branches,
    IReadOnlyList<WorkItemGitLinkDto> Commits,
    IReadOnlyList<PullRequestSummaryDto> PullRequests,
    IReadOnlyList<WorkItemFindingLinkDto> Findings,
    IReadOnlyList<ReviewThreadDto> Discussions,
    IReadOnlyList<WorkItemAcceptanceGateCheckDto> AcceptanceGates,
    bool ReadyForAcceptance);

public sealed record WorkItemDetailDto(
    WorkItemSummaryDto WorkItem,
    string Description,
    IReadOnlyList<string> AcceptanceCriteria,
    IReadOnlyList<WorkItemSummaryDto> Subtasks,
    IReadOnlyList<WorkItemChecklistDto> Checklist,
    IReadOnlyList<WorkItemDependencyDto> Dependencies,
    IReadOnlyList<WorkItemEffortLogDto> EffortLogs,
    IReadOnlyList<WorkItemStatusHistoryDto> StatusHistory,
    IReadOnlyList<WorkItemGitLinkDto> GitLinks,
    IReadOnlyList<WorkItemFindingLinkDto> FindingLinks,
    IReadOnlyList<WorkItemAttachmentDto> Attachments,
    IReadOnlyList<WorkItemAcceptanceDto> Acceptances,
    IReadOnlyList<ReviewThreadDto> Discussions,
    IReadOnlyList<WorkItemAcceptanceGateCheckDto> AcceptanceGates,
    decimal TotalActualEffort);

public sealed record CreateWorkItemRequestDto(
    string Title,
    string? Description = null,
    string Type = "task",
    string Priority = "medium",
    string? WorkflowMode = null,
    Guid? PrimaryAssigneeUserId = null,
    Guid? ReviewerUserId = null,
    Guid? AcceptanceOwnerUserId = null,
    DateOnly? StartDate = null,
    DateOnly? DueDate = null,
    decimal? EstimatedEffort = null,
    string? EstimationUnit = null,
    Guid? MilestoneId = null,
    Guid? SprintId = null,
    Guid? ParentWorkItemId = null,
    IReadOnlyList<string>? Labels = null,
    IReadOnlyList<string>? AcceptanceCriteria = null,
    bool? IsInApprovedPlan = null,
    decimal? EstimatedDurationDays = null,
    IReadOnlyList<string>? RequiredSkills = null,
    IReadOnlyList<string>? RelatedModuleKeys = null);

public sealed record UpdateWorkItemRequestDto(
    int ExpectedVersion,
    string? Title = null,
    string? Description = null,
    string? Type = null,
    string? Priority = null,
    string? WorkflowMode = null,
    Guid? PrimaryAssigneeUserId = null,
    bool UpdateAssignee = false,
    Guid? ReviewerUserId = null,
    bool UpdateReviewer = false,
    Guid? AcceptanceOwnerUserId = null,
    bool UpdateAcceptanceOwner = false,
    DateOnly? StartDate = null,
    bool UpdateStartDate = false,
    DateOnly? DueDate = null,
    bool UpdateDueDate = false,
    decimal? EstimatedEffort = null,
    bool UpdateEstimatedEffort = false,
    Guid? MilestoneId = null,
    bool UpdateMilestone = false,
    Guid? SprintId = null,
    bool UpdateSprint = false,
    Guid? ParentWorkItemId = null,
    bool UpdateParent = false,
    IReadOnlyList<string>? Labels = null,
    IReadOnlyList<string>? AcceptanceCriteria = null,
    bool? ExcludeFromProgress = null,
    int? BoardColumnOrder = null,
    string? ChangeReason = null,
    bool? IsInApprovedPlan = null,
    decimal? EstimatedDurationDays = null,
    bool UpdateEstimatedDurationDays = false,
    IReadOnlyList<string>? RequiredSkills = null,
    IReadOnlyList<string>? RelatedModuleKeys = null);

public sealed record BulkAssignWorkItemEntryDto(string Key, int ExpectedVersion);

public sealed record BulkAssignWorkItemsRequestDto(
    IReadOnlyList<BulkAssignWorkItemEntryDto> Items,
    Guid? PrimaryAssigneeUserId,
    string? ChangeReason = null);

public sealed record BulkAssignWorkItemResultItemDto(
    string Key,
    bool Succeeded,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    int? NewVersion = null);

public sealed record BulkAssignWorkItemsResultDto(
    int SucceededCount,
    int FailedCount,
    IReadOnlyList<BulkAssignWorkItemResultItemDto> Results);

public sealed record ScheduleImpactPreviewRequestDto(
    string WorkItemKey,
    decimal? DelayDays = null,
    decimal? SimulatedDurationDays = null);

public sealed record TransitionWorkItemRequestDto(
    string ToStatus,
    int ExpectedVersion,
    string? Reason = null,
    int? BoardColumnOrder = null);

public sealed record AddWorkItemDependencyRequestDto(string TargetWorkItemKey, string RelationType, int? ExpectedVersion = null, string? Reason = null);
public sealed record AddWorkItemChecklistRequestDto(string Title, int? ExpectedVersion = null, string? Reason = null);
public sealed record UpdateWorkItemChecklistRequestDto(string? Title = null, bool? IsCompleted = null, int? ExpectedVersion = null, string? Reason = null);
public sealed record LogWorkItemEffortRequestDto(decimal Amount, string Unit, DateOnly? LoggedDate = null, string? Notes = null);
public sealed record AddWorkItemGitLinkRequestDto(string TargetType, string? BranchName = null, string? CommitSha = null, Guid? PullRequestId = null, bool IsDeliveryEvidence = true, int? ExpectedVersion = null, string? Reason = null);
public sealed record CreateTaskBranchRequestDto(string BaseBranch, string? BranchName = null);
public sealed record WorkItemAcceptanceRequestDto(
    string? TargetCommitSha = null,
    Guid? PullRequestId = null,
    string? TestingEvidence = null,
    string? DeliverablesSummary = null,
    string? Notes = null,
    int? ExpectedVersion = null,
    string? IdempotencyKey = null);
public sealed record WorkItemSavedFilterDto(Guid Id, string Name, bool IsShared, string FilterJson, Guid OwnerUserId, DateTimeOffset UpdatedAt);
public sealed record CreateSavedFilterRequestDto(string Name, bool IsShared, string FilterJson);

// --- Planning, Milestones, Sprints, Progress, Workload, My Work & Policy ---

public sealed record PlanPhaseDto(string Name, DateOnly? StartDate, DateOnly? EndDate, string? Goal);

public sealed record ProjectPlanVersionDto(
    Guid Id,
    int VersionNumber,
    bool IsApprovedBaseline,
    string ChangeSummary,
    string ChangeReason,
    decimal TotalPlannedEffort,
    int WorkItemCount,
    Guid CreatedBy,
    string CreatedByDisplayName,
    DateTimeOffset CreatedAt,
    string SnapshotJson);

public sealed record ProjectPlanDto(
    Guid Id,
    Guid ProjectId,
    string Title,
    string Objectives,
    DateOnly? PlannedStartDate,
    DateOnly? PlannedEndDate,
    string ProjectTimezone,
    IReadOnlyList<PlanPhaseDto> Phases,
    IReadOnlyList<string> DeliveryCriteria,
    IReadOnlyList<string> AcceptanceCriteria,
    string Assumptions,
    int CurrentVersionNumber,
    int? ApprovedBaselineVersionNumber,
    DateTimeOffset? ApprovedBaselineAt,
    int Version,
    DateTimeOffset UpdatedAt);

public sealed record UpsertProjectPlanRequestDto(
    string Title,
    string Objectives,
    DateOnly? PlannedStartDate,
    DateOnly? PlannedEndDate,
    string ProjectTimezone,
    IReadOnlyList<PlanPhaseDto> Phases,
    IReadOnlyList<string> DeliveryCriteria,
    IReadOnlyList<string> AcceptanceCriteria,
    string Assumptions,
    string? ChangeSummary = null,
    string? ChangeReason = null,
    int? ExpectedVersion = null);

public sealed record ApproveBaselineRequestDto(string ChangeSummary, string ChangeReason);

public sealed record MilestoneAcceptanceDto(
    Guid Id,
    string Action,
    Guid ActorUserId,
    string ActorDisplayName,
    string EvidenceJson,
    string? Notes,
    DateTimeOffset CreatedAt);

public sealed record MilestoneDto(
    Guid Id,
    Guid ProjectId,
    string Title,
    string Description,
    DateOnly? StartDate,
    DateOnly? TargetDate,
    Guid? OwnerUserId,
    string? OwnerDisplayName,
    string Status,
    IReadOnlyList<string> DeliveryCriteria,
    decimal? PlannedWeight,
    IReadOnlyList<Guid> RelatedMilestoneIds,
    decimal PlannedEffort,
    decimal AcceptedEffort,
    int TotalItems,
    int AcceptedItems,
    int BlockedItems,
    int OverdueItems,
    decimal? ProgressPercent,
    DateTimeOffset? AcceptedAt,
    string? AcceptanceNotes,
    DateTimeOffset? CancelledAt,
    string? CancelReason,
    int SortOrder,
    int Version,
    IReadOnlyList<MilestoneAcceptanceDto> AcceptanceHistory);

public sealed record CreateMilestoneRequestDto(
    string Title,
    string? Description = null,
    DateOnly? StartDate = null,
    DateOnly? TargetDate = null,
    Guid? OwnerUserId = null,
    IReadOnlyList<string>? DeliveryCriteria = null,
    decimal? PlannedWeight = null,
    IReadOnlyList<Guid>? RelatedMilestoneIds = null,
    int SortOrder = 0);

public sealed record UpdateMilestoneRequestDto(
    int ExpectedVersion,
    string Title,
    string? Description = null,
    DateOnly? StartDate = null,
    DateOnly? TargetDate = null,
    Guid? OwnerUserId = null,
    string? Status = null,
    IReadOnlyList<string>? DeliveryCriteria = null,
    decimal? PlannedWeight = null,
    IReadOnlyList<Guid>? RelatedMilestoneIds = null,
    int? SortOrder = null,
    string? ChangeReason = null);

public sealed record MilestoneActionRequestDto(string? Notes = null, string? Reason = null);

public sealed record SprintDto(
    Guid Id,
    Guid ProjectId,
    Guid? MilestoneId,
    string Name,
    string Goal,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string Status,
    decimal? CapacityEffort,
    int WorkItemCount,
    decimal PlannedEffort,
    decimal AcceptedEffort,
    int Version);

public sealed record CreateSprintRequestDto(string Name, string? Goal, Guid? MilestoneId, DateOnly? StartDate, DateOnly? EndDate, decimal? CapacityEffort);
public sealed record UpdateSprintRequestDto(int ExpectedVersion, string Name, string? Goal, Guid? MilestoneId, DateOnly? StartDate, DateOnly? EndDate, string Status, decimal? CapacityEffort);

public sealed record ProgressSnapshotPointDto(
    DateOnly SnapshotDate,
    string EstimationMethod,
    decimal TotalPlannedEffort,
    decimal AcceptedEffort,
    decimal InProgressEffort,
    decimal InReviewEffort,
    decimal AwaitingAcceptanceEffort,
    decimal BlockedEffort,
    decimal OverdueEffort,
    decimal BaselinePlannedEffort,
    decimal AddedScopeEffort,
    decimal RemovedScopeEffort,
    decimal ReopenedEffort,
    decimal RemainingEffort,
    decimal? PlannedProgressPercent,
    decimal? OfficialProgressPercent,
    decimal? ScheduleVariancePercent);

public sealed record MemberWorkloadDto(
    Guid UserId,
    string DisplayName,
    string Role,
    decimal? WeeklyCapacityEffort,
    string CapacityUnit,
    bool CapacityConfigured,
    decimal ActiveEffort,
    decimal CompletedEffort,
    decimal PendingReviewEffort,
    decimal BlockedEffort,
    int ActiveItemCount,
    int OverdueItemCount,
    int PendingReviewRequestCount,
    string CapacityState = "unconfigured",
    decimal? WindowCapacityEffort = null,
    decimal? RemainingCapacityEffort = null,
    decimal? UtilizationPercent = null,
    IReadOnlyList<string>? Skills = null,
    string AvailabilityStatus = "available",
    decimal AvailabilityPercent = 100m,
    int Version = 1,
    int UnestimatedActiveCount = 0);

public sealed record TeamWorkloadDto(
    Guid ProjectId,
    string EstimationUnit,
    string CapacityDisclosure,
    IReadOnlyList<MemberWorkloadDto> Members,
    string WindowMode = "default_week",
    DateOnly? WindowStartDate = null,
    DateOnly? WindowEndDate = null,
    decimal WindowWeeks = 1m,
    Guid? WindowTargetId = null,
    string? WindowTargetName = null,
    int DeduplicatedParentCount = 0);

public sealed record SetMemberCapacityRequestDto(
    decimal WeeklyCapacityEffort,
    string Unit,
    IReadOnlyList<string>? Skills = null,
    string? AvailabilityStatus = null,
    decimal? AvailabilityPercent = null,
    int? ExpectedVersion = null);

public sealed record MyWorkItemEntryDto(
    Guid ProjectId,
    string ProjectName,
    Guid OrganizationId,
    WorkItemSummaryDto WorkItem,
    string ActionReason,
    string ActionReasonKey = "myWork.reason.assigned",
    string DeadlineBucket = "no_due_date",
    int? DaysUntilDue = null,
    string ProjectTimezone = "UTC",
    bool IsCollaborator = false);

public sealed record MyWorkReviewEntryDto(
    Guid ProjectId,
    string ProjectName,
    Guid OrganizationId,
    PullRequestSummaryDto PullRequest,
    string ReviewerStatus);

public sealed record MyWorkMentionEntryDto(
    Guid ProjectId,
    string ProjectName,
    Guid OrganizationId,
    ReviewThreadDto Thread,
    Services.CanonicalNotificationCatalog.NotificationTargetDto? Target = null);

public sealed record MyWorkCountsDto(
    int AssignedTotal,
    int DueSoonTotal,
    int OverdueTotal,
    int BlockedTotal,
    int ActionRequiredTotal,
    int RequestedReviewsTotal,
    int MentionedDiscussionsTotal);

public sealed record MyWorkSummaryDto(
    IReadOnlyList<MyWorkItemEntryDto> AssignedWork,
    IReadOnlyList<MyWorkItemEntryDto> DueSoon,
    IReadOnlyList<MyWorkItemEntryDto> Overdue,
    IReadOnlyList<MyWorkItemEntryDto> Blocked,
    IReadOnlyList<MyWorkItemEntryDto> ActionRequired,
    IReadOnlyList<MyWorkReviewEntryDto> RequestedReviews,
    IReadOnlyList<ReviewThreadDto> MentionedDiscussions,
    MyWorkCountsDto? Counts = null,
    IReadOnlyList<MyWorkMentionEntryDto>? MentionEntries = null,
    int Page = 1,
    int PageSize = 50,
    bool HasMoreAssigned = false,
    bool HasMoreReviews = false,
    bool HasMoreMentions = false);

public sealed record ProjectDeliveryPolicyDto(
    Guid ProjectId,
    int RequiredApprovals,
    IReadOnlyList<string> RequiredReviewerRoles,
    bool PreventSelfApproval,
    bool RequireResolvedDiscussions,
    bool RequireAnalysisChecks,
    bool BlockOnCriticalFindings,
    bool RequireTargetBranchProtection,
    bool InvalidateApprovalsOnPush,
    IReadOnlyList<string> AutoAnalyzeBranches,
    bool AutoAnalyzePullRequests,
    string DefaultCodeAcceptancePolicyJson,
    string DefaultNonCodeAcceptancePolicyJson,
    string ProjectTimezone,
    string EstimationUnit,
    string WorkItemKeyPrefix,
    int Version,
    bool AllowSingleMemberSelfAcceptance = false,
    int DueSoonWindowDays = 3);

public sealed record UpdateProjectDeliveryPolicyRequestDto(
    int ExpectedVersion,
    int RequiredApprovals,
    IReadOnlyList<string> RequiredReviewerRoles,
    bool PreventSelfApproval,
    bool RequireResolvedDiscussions,
    bool RequireAnalysisChecks,
    bool BlockOnCriticalFindings,
    bool RequireTargetBranchProtection,
    bool InvalidateApprovalsOnPush,
    IReadOnlyList<string> AutoAnalyzeBranches,
    bool AutoAnalyzePullRequests,
    string DefaultCodeAcceptancePolicyJson,
    string DefaultNonCodeAcceptancePolicyJson,
    string ProjectTimezone,
    string EstimationUnit,
    string WorkItemKeyPrefix,
    bool AllowSingleMemberSelfAcceptance = false,
    int? DueSoonWindowDays = null);

public sealed record ProjectMemberDelegationDto(
    Guid Id,
    Guid UserId,
    string UserDisplayName,
    string PermissionKey,
    Guid GrantedBy,
    DateTimeOffset GrantedAt,
    bool IsActive);

public sealed record GrantDelegationRequestDto(Guid UserId, string PermissionKey);

public sealed record OwnerDeliveryDashboardSummaryDto(
    string ProgressState,
    string? CurrentMilestoneTitle,
    Guid? CurrentMilestoneId,
    DateOnly? CurrentMilestoneTargetDate,
    decimal? OfficialProgressPercent,
    decimal? PlannedProgressPercent,
    decimal? ScheduleVariancePercent,
    int UpcomingDeadlineCount,
    int OverdueWorkItemCount,
    int BlockedWorkItemCount,
    int AwaitingReviewCount,
    int AwaitingAcceptanceCount,
    int NeedsReassignmentCount,
    int OpenPullRequestCount,
    int UnresolvedCriticalFindings,
    int ActiveTeamMembersWithWork,
    decimal BaselinePlannedEffort = 0m,
    decimal CurrentPlannedEffort = 0m,
    decimal AcceptedEffort = 0m,
    int UnapprovedBacklogCount = 0,
    int RecentlyMergedPrCount = 0,
    int BranchUnresolvedFindingCount = 0,
    decimal RemainingEffort = 0m,
    decimal BlockedEffort = 0m,
    decimal OverdueEffort = 0m,
    decimal AddedScopeEffort = 0m,
    decimal RemovedScopeEffort = 0m,
    string? ActiveSprintName = null,
    decimal? ActiveSprintProgressPercent = null,
    Services.ProjectProgressCalculator.ExecutionProgressBreakdownDto? ExecutionBreakdown = null,
    IReadOnlyList<Services.ProjectRiskAnalyzer.ProjectRiskItemDto>? Risks = null);

public sealed record NotificationPreferenceDto(string EventType, bool InApp, bool Email);
public sealed record UpdateNotificationPreferencesRequestDto(IReadOnlyList<NotificationPreferenceDto> Preferences);
