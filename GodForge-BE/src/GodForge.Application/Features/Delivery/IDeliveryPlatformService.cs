using GodForge.Application.Common.Models;
using GodForge.Application.Features.Delivery.Services;

namespace GodForge.Application.Features.Delivery;

public interface IDeliveryPlatformService
{
    // --- Branch-Aware Development & Diffs ---
    Task<Result<IReadOnlyList<RepositoryBranchDto>>> GetEnrichedBranchesAsync(Guid projectId, Guid actorId, int page, int pageSize, CancellationToken ct = default);
    Task<Result<RepositoryBranchDto>> CreateBranchAsync(Guid projectId, Guid actorId, CreateBranchRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<ParsedUnifiedDiffDto>> GetRevisionDiffAsync(Guid projectId, Guid actorId, string baseSha, string headSha, CancellationToken ct = default);

    // --- Unified Discussions & Inline Source Review ---
    Task<Result<PagedResult<ReviewThreadDto>>> ListDiscussionsAsync(
        Guid projectId, Guid actorId, string? contextType, string? targetId, string? branchName,
        string? commitSha, string? filePath, Guid? pullRequestId, string? status, int page, int pageSize, CancellationToken ct = default);
    Task<Result<ReviewThreadDetailDto>> GetDiscussionDetailAsync(Guid projectId, Guid actorId, Guid threadId, CancellationToken ct = default);
    Task<Result<ReviewThreadDetailDto>> CreateDiscussionAsync(Guid projectId, Guid actorId, CreateDiscussionThreadRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<ReviewThreadDetailDto>> AddDiscussionCommentAsync(Guid projectId, Guid actorId, Guid threadId, AddThreadCommentRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<ReviewThreadDetailDto>> EditDiscussionCommentAsync(Guid projectId, Guid actorId, Guid threadId, Guid commentId, EditThreadCommentRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<ReviewThreadDetailDto>> DeleteDiscussionCommentAsync(Guid projectId, Guid actorId, Guid threadId, Guid commentId, ModerateCommentRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<ReviewThreadDetailDto>> ResolveDiscussionAsync(Guid projectId, Guid actorId, Guid threadId, string correlationId, CancellationToken ct = default);
    Task<Result<ReviewThreadDetailDto>> ReopenDiscussionAsync(Guid projectId, Guid actorId, Guid threadId, string correlationId, CancellationToken ct = default);
    Task<Result<ReviewAnchorMappingDto>> EvaluateAnchorAsync(Guid projectId, Guid actorId, Guid threadId, EvaluateAnchorRequestDto request, CancellationToken ct = default);

    // --- Pull Requests & Code Review ---
    Task<Result<PagedResult<PullRequestSummaryDto>>> ListPullRequestsAsync(Guid projectId, Guid actorId, string? state, string? branch, int page, int pageSize, CancellationToken ct = default);
    Task<Result<IReadOnlyList<PullRequestSummaryDto>>> SyncPullRequestsAsync(Guid projectId, Guid actorId, string correlationId, CancellationToken ct = default);
    Task<Result<PullRequestDetailDto>> GetPullRequestDetailAsync(Guid projectId, Guid actorId, Guid pullRequestId, CancellationToken ct = default);
    Task<Result<PullRequestDetailDto>> CreatePullRequestAsync(Guid projectId, Guid actorId, CreatePullRequestRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<PullRequestDetailDto>> AssignPullRequestReviewersAsync(Guid projectId, Guid actorId, Guid pullRequestId, IReadOnlyList<Guid> reviewerUserIds, string correlationId, CancellationToken ct = default);
    Task<Result<PullRequestDetailDto>> SubmitPullRequestReviewAsync(Guid projectId, Guid actorId, Guid pullRequestId, SubmitPullRequestReviewRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<PullRequestDetailDto>> MergePullRequestAsync(Guid projectId, Guid actorId, Guid pullRequestId, MergePullRequestRequestDto request, string correlationId, CancellationToken ct = default);
    Task HandlePullRequestWebhookAsync(Guid projectId, Guid repositoryId, string eventType, string rawPayloadJson, string correlationId, CancellationToken ct = default);

    // --- Branch-Aware Findings & Remediation ---
    Task<Result<FindingBranchesSummaryDto>> GetFindingBranchesAsync(Guid projectId, Guid actorId, string findingKey, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> ConvertFindingToWorkItemAsync(Guid projectId, Guid actorId, string findingKey, ConvertFindingToWorkItemRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> LinkFindingToWorkItemAsync(Guid projectId, Guid actorId, string findingKey, string workItemKey, string? branchName, string correlationId, CancellationToken ct = default);

    // --- Work Items ---
    Task<Result<PagedResult<WorkItemSummaryDto>>> ListWorkItemsAsync(
        Guid projectId, Guid actorId, string? status, string? type, string? priority, Guid? assigneeId,
        Guid? milestoneId, Guid? sprintId, bool? blocked, bool? needsReassignment, string? search,
        string? sort, int page, int pageSize, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> GetWorkItemDetailAsync(Guid projectId, Guid actorId, string key, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> CreateWorkItemAsync(Guid projectId, Guid actorId, CreateWorkItemRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> UpdateWorkItemAsync(Guid projectId, Guid actorId, string key, UpdateWorkItemRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> TransitionWorkItemAsync(Guid projectId, Guid actorId, string key, TransitionWorkItemRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> AddWorkItemDependencyAsync(Guid projectId, Guid actorId, string key, AddWorkItemDependencyRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> RemoveWorkItemDependencyAsync(Guid projectId, Guid actorId, string key, Guid dependencyId, string correlationId, string? reason = null, int? expectedVersion = null, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> AddChecklistItemAsync(Guid projectId, Guid actorId, string key, AddWorkItemChecklistRequestDto request, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> UpdateChecklistItemAsync(Guid projectId, Guid actorId, string key, Guid checklistItemId, UpdateWorkItemChecklistRequestDto request, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> DeleteChecklistItemAsync(Guid projectId, Guid actorId, string key, Guid checklistItemId, string? reason = null, int? expectedVersion = null, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> LogWorkItemEffortAsync(Guid projectId, Guid actorId, string key, LogWorkItemEffortRequestDto request, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> AddWorkItemGitLinkAsync(Guid projectId, Guid actorId, string key, AddWorkItemGitLinkRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> RemoveWorkItemGitLinkAsync(Guid projectId, Guid actorId, string key, Guid linkId, string? reason = null, int? expectedVersion = null, CancellationToken ct = default);
    Task<Result<WorkItemDevelopmentPanelDto>> GetWorkItemDevelopmentPanelAsync(Guid projectId, Guid actorId, string key, CancellationToken ct = default);
    Task<Result<RepositoryBranchDto>> CreateBranchFromWorkItemAsync(Guid projectId, Guid actorId, string key, CreateTaskBranchRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> AcceptWorkItemAsync(Guid projectId, Guid actorId, string key, WorkItemAcceptanceRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> RejectWorkItemAsync(Guid projectId, Guid actorId, string key, WorkItemAcceptanceRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<WorkItemDetailDto>> ReopenWorkItemAsync(Guid projectId, Guid actorId, string key, WorkItemAcceptanceRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<AssignmentRecommendationEngine.WorkItemRecommendationsDto>> GetWorkItemRecommendationsAsync(Guid projectId, Guid actorId, string key, string? windowMode = null, Guid? targetId = null, CancellationToken ct = default);
    Task<Result<BulkAssignWorkItemsResultDto>> BulkAssignWorkItemsAsync(Guid projectId, Guid actorId, BulkAssignWorkItemsRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<CriticalPathCalculator.TaskDependencyGraphDto>> GetWorkItemDependencyGraphAsync(Guid projectId, Guid actorId, CancellationToken ct = default);
    Task<Result<CriticalPathCalculator.ScheduleImpactPreviewDto>> PreviewScheduleImpactAsync(Guid projectId, Guid actorId, ScheduleImpactPreviewRequestDto request, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ProjectRiskAnalyzer.ProjectRiskItemDto>>> GetProjectRisksAsync(Guid projectId, Guid actorId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<WorkItemSavedFilterDto>>> ListSavedFiltersAsync(Guid projectId, Guid actorId, CancellationToken ct = default);
    Task<Result<WorkItemSavedFilterDto>> CreateSavedFilterAsync(Guid projectId, Guid actorId, CreateSavedFilterRequestDto request, CancellationToken ct = default);
    Task<Result> DeleteSavedFilterAsync(Guid projectId, Guid actorId, Guid filterId, CancellationToken ct = default);
    Task AutoLinkGitArtifactAsync(Guid projectId, Guid repositoryId, string targetType, string? branchName, string? commitSha, Guid? pullRequestId, string linkMethod, string textToScan, CancellationToken ct = default);

    // --- Project Plan, Milestones, Sprints, Progress, Workload, My Work, Policy & Delegations ---
    Task<Result<ProjectPlanDto>> GetProjectPlanAsync(Guid projectId, Guid actorId, CancellationToken ct = default);
    Task<Result<ProjectPlanDto>> UpsertProjectPlanAsync(Guid projectId, Guid actorId, UpsertProjectPlanRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<ProjectPlanVersionDto>> ApprovePlanBaselineAsync(Guid projectId, Guid actorId, ApproveBaselineRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ProjectPlanVersionDto>>> ListPlanVersionsAsync(Guid projectId, Guid actorId, CancellationToken ct = default);

    Task<Result<IReadOnlyList<MilestoneDto>>> ListMilestonesAsync(Guid projectId, Guid actorId, CancellationToken ct = default);
    Task<Result<MilestoneDto>> CreateMilestoneAsync(Guid projectId, Guid actorId, CreateMilestoneRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<MilestoneDto>> UpdateMilestoneAsync(Guid projectId, Guid actorId, Guid milestoneId, UpdateMilestoneRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<MilestoneDto>> AcceptMilestoneAsync(Guid projectId, Guid actorId, Guid milestoneId, MilestoneActionRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<MilestoneDto>> CancelMilestoneAsync(Guid projectId, Guid actorId, Guid milestoneId, MilestoneActionRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<MilestoneDto>> ReopenMilestoneAsync(Guid projectId, Guid actorId, Guid milestoneId, MilestoneActionRequestDto request, string correlationId, CancellationToken ct = default);

    Task<Result<IReadOnlyList<SprintDto>>> ListSprintsAsync(Guid projectId, Guid actorId, CancellationToken ct = default);
    Task<Result<SprintDto>> CreateSprintAsync(Guid projectId, Guid actorId, CreateSprintRequestDto request, CancellationToken ct = default);
    Task<Result<SprintDto>> UpdateSprintAsync(Guid projectId, Guid actorId, Guid sprintId, UpdateSprintRequestDto request, CancellationToken ct = default);

    Task<Result<ProjectProgressCalculator.ProjectProgressDto>> GetProjectProgressAsync(Guid projectId, Guid actorId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ProgressSnapshotPointDto>>> GetProgressHistoryAsync(Guid projectId, Guid actorId, int days, CancellationToken ct = default);
    Task<Result<ProgressSnapshotPointDto>> CaptureProgressSnapshotAsync(Guid projectId, Guid actorId, CancellationToken ct = default);

    Task<Result<TeamWorkloadDto>> GetTeamWorkloadAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
        => GetTeamWorkloadAsync(projectId, actorId, null, null, null, null, ct);
    Task<Result<TeamWorkloadDto>> GetTeamWorkloadAsync(
        Guid projectId,
        Guid actorId,
        string? windowMode,
        Guid? windowTargetId,
        DateOnly? windowStartDate,
        DateOnly? windowEndDate,
        CancellationToken ct = default);
    Task<Result<MemberWorkloadDto>> SetMemberCapacityAsync(Guid projectId, Guid actorId, Guid targetUserId, SetMemberCapacityRequestDto request, CancellationToken ct = default);
    Task<Result<MyWorkSummaryDto>> GetMyWorkAsync(
        Guid actorId,
        Guid? projectId = null,
        CancellationToken ct = default)
        => GetMyWorkAsync(actorId, projectId, null, null, null, null, 1, 50, ct);
    Task<Result<MyWorkSummaryDto>> GetMyWorkAsync(
        Guid actorId,
        Guid? projectId,
        string? status,
        string? priority,
        string? deadlineBucket,
        string? search,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<Result<ProjectDeliveryPolicyDto>> GetDeliveryPolicyAsync(Guid projectId, Guid actorId, CancellationToken ct = default);
    Task<Result<ProjectDeliveryPolicyDto>> UpdateDeliveryPolicyAsync(Guid projectId, Guid actorId, UpdateProjectDeliveryPolicyRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ProjectMemberDelegationDto>>> ListDelegationsAsync(Guid projectId, Guid actorId, CancellationToken ct = default);
    Task<Result<ProjectMemberDelegationDto>> GrantDelegationAsync(Guid projectId, Guid actorId, GrantDelegationRequestDto request, string correlationId, CancellationToken ct = default);
    Task<Result> RevokeDelegationAsync(Guid projectId, Guid actorId, Guid delegationId, string correlationId, CancellationToken ct = default);

    Task<OwnerDeliveryDashboardSummaryDto> BuildOwnerDeliveryDashboardSummaryAsync(Guid projectId, CancellationToken ct = default);
    Task HandleMemberAccessRevokedAsync(Guid projectId, Guid revokedUserId, string reason, CancellationToken ct = default);

    // --- Notification Preferences ---
    Task<Result<IReadOnlyList<NotificationPreferenceDto>>> GetNotificationPreferencesAsync(Guid actorId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<NotificationPreferenceDto>>> UpdateNotificationPreferencesAsync(Guid actorId, UpdateNotificationPreferencesRequestDto request, CancellationToken ct = default);
}
