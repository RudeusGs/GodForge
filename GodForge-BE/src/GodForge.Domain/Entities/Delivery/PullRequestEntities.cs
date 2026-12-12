using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Delivery;

/// <summary>
/// Per-project configurable code review, merge gate, acceptance, auto-analysis, and delivery policy.
/// </summary>
public sealed class ProjectDeliveryPolicy : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public int RequiredApprovals { get; private set; } = 1;
    public string RequiredReviewerRolesJson { get; private set; } = "[\"ProjectOwner\",\"Maintainer\",\"Reviewer\"]";
    public bool PreventSelfApproval { get; private set; } = true;
    public bool RequireResolvedDiscussions { get; private set; } = true;
    public bool RequireAnalysisChecks { get; private set; } = true;
    public bool BlockOnCriticalFindings { get; private set; } = true;
    public bool RequireTargetBranchProtection { get; private set; }
    public bool InvalidateApprovalsOnPush { get; private set; } = true;
    public string AutoAnalyzeBranchesJson { get; private set; } = "[\"main\",\"develop\"]";
    public bool AutoAnalyzePullRequests { get; private set; } = true;
    public string DefaultCodeAcceptancePolicyJson { get; private set; } = "{\"requirePrMerged\":true,\"requireReviewApproval\":true,\"requireAnalysisCompleted\":true,\"requireFindingsAddressed\":true,\"requireChecklistCompleted\":true,\"requireAcceptanceCriteria\":true,\"requireTestingEvidence\":false}";
    public string DefaultNonCodeAcceptancePolicyJson { get; private set; } = "{\"requireChecklistCompleted\":true,\"requireDeliverables\":false,\"requireAcceptanceCriteria\":true}";
    public string ProjectTimezone { get; private set; } = "UTC";
    public string EstimationUnit { get; private set; } = "points";
    public string WorkItemKeyPrefix { get; private set; } = "GF";
    public int DueSoonWindowDays { get; private set; } = 3;
    public bool AllowSingleMemberSelfAcceptance { get; private set; }
    public int Version { get; private set; } = 1;

    private ProjectDeliveryPolicy() { }

    public static ProjectDeliveryPolicy CreateDefault(Guid projectId, string? keyPrefix, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            WorkItemKeyPrefix = NormalizePrefix(keyPrefix),
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };

    public void Update(
        int requiredApprovals,
        string requiredReviewerRolesJson,
        bool preventSelfApproval,
        bool requireResolvedDiscussions,
        bool requireAnalysisChecks,
        bool blockOnCriticalFindings,
        bool requireTargetBranchProtection,
        bool invalidateApprovalsOnPush,
        string autoAnalyzeBranchesJson,
        bool autoAnalyzePullRequests,
        string defaultCodeAcceptancePolicyJson,
        string defaultNonCodeAcceptancePolicyJson,
        string projectTimezone,
        string estimationUnit,
        string workItemKeyPrefix,
        int expectedVersion,
        DateTimeOffset now,
        bool allowSingleMemberSelfAcceptance = false,
        int? dueSoonWindowDays = null)
    {
        if (Version != expectedVersion)
            throw new InvalidOperationException("Concurrency conflict on project delivery policy.");

        RequiredApprovals = Math.Clamp(requiredApprovals, 0, 10);
        RequiredReviewerRolesJson = string.IsNullOrWhiteSpace(requiredReviewerRolesJson) ? "[]" : requiredReviewerRolesJson.Trim();
        PreventSelfApproval = preventSelfApproval;
        RequireResolvedDiscussions = requireResolvedDiscussions;
        RequireAnalysisChecks = requireAnalysisChecks;
        BlockOnCriticalFindings = blockOnCriticalFindings;
        RequireTargetBranchProtection = requireTargetBranchProtection;
        InvalidateApprovalsOnPush = invalidateApprovalsOnPush;
        AutoAnalyzeBranchesJson = string.IsNullOrWhiteSpace(autoAnalyzeBranchesJson) ? "[]" : autoAnalyzeBranchesJson.Trim();
        AutoAnalyzePullRequests = autoAnalyzePullRequests;
        DefaultCodeAcceptancePolicyJson = string.IsNullOrWhiteSpace(defaultCodeAcceptancePolicyJson) ? "{}" : defaultCodeAcceptancePolicyJson.Trim();
        DefaultNonCodeAcceptancePolicyJson = string.IsNullOrWhiteSpace(defaultNonCodeAcceptancePolicyJson) ? "{}" : defaultNonCodeAcceptancePolicyJson.Trim();
        ProjectTimezone = string.IsNullOrWhiteSpace(projectTimezone) ? "UTC" : projectTimezone.Trim();
        EstimationUnit = NormalizeEstimationUnit(estimationUnit);
        WorkItemKeyPrefix = NormalizePrefix(workItemKeyPrefix);
        if (dueSoonWindowDays.HasValue)
            DueSoonWindowDays = Math.Clamp(dueSoonWindowDays.Value, 1, 30);
        AllowSingleMemberSelfAcceptance = allowSingleMemberSelfAcceptance;
        Version++;
        UpdatedAt = now;
    }

    public static string NormalizePrefix(string? raw)
    {
        var cleaned = new string((raw ?? "GF").Trim().ToUpperInvariant().Where(char.IsAsciiLetter).ToArray());
        if (cleaned.Length < 2) return "GF";
        return cleaned.Length > 8 ? cleaned[..8] : cleaned;
    }

    public static string NormalizeEstimationUnit(string? unit) => (unit ?? "points").Trim().ToLowerInvariant() switch
    {
        "points" => "points",
        "hours" => "hours",
        "days" => "days",
        "count" => "count",
        _ => "points"
    };
}

/// <summary>
/// Explicit owner-delegated authority (e.g., plans.manage, milestones.manage, workItems.accept)
/// granted to an active project member. Revoked immediately on membership removal.
/// </summary>
public sealed class ProjectMemberDelegation : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public Guid UserId { get; private set; }
    public string PermissionKey { get; private set; } = default!;
    public Guid GrantedBy { get; private set; }
    public DateTimeOffset GrantedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public Guid? RevokedBy { get; private set; }

    public bool IsActive => RevokedAt is null;

    private ProjectMemberDelegation() { }

    public static ProjectMemberDelegation Grant(Guid projectId, Guid userId, string permissionKey, Guid grantedBy, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permissionKey);
        return new ProjectMemberDelegation
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            UserId = userId,
            PermissionKey = permissionKey.Trim(),
            GrantedBy = grantedBy,
            GrantedAt = now
        };
    }

    public void Revoke(Guid revokedBy, DateTimeOffset now)
    {
        if (RevokedAt is not null) return;
        RevokedAt = now;
        RevokedBy = revokedBy;
    }
}

/// <summary>
/// Projection of a real Forgejo Pull Request synchronized via webhooks and reconciliation.
/// GodForge never fakes a merge by updating this table without a verified provider merge outcome.
/// </summary>
public sealed class PullRequestProjection : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public Guid RepositoryId { get; private set; }
    public long ProviderPrNumber { get; private set; }
    public long? ProviderPrId { get; private set; }
    public string Title { get; private set; } = default!;
    public string Description { get; private set; } = string.Empty;
    public PullRequestState State { get; private set; } = PullRequestState.Open;
    public bool IsDraft { get; private set; }
    public string SourceBranch { get; private set; } = default!;
    public string TargetBranch { get; private set; } = default!;
    public string HeadCommitSha { get; private set; } = default!;
    public string BaseCommitSha { get; private set; } = default!;
    public string? MergeCommitSha { get; private set; }
    public Guid? AuthorUserId { get; private set; }
    public string? AuthorExternalLogin { get; private set; }
    public string? ProviderUrl { get; private set; }
    public PullRequestMergeableState MergeableState { get; private set; } = PullRequestMergeableState.Unknown;
    public ProviderSyncState SyncState { get; private set; } = ProviderSyncState.Synced;
    public string? LastSyncError { get; private set; }
    public DateTimeOffset LastSyncedAt { get; private set; }
    public DateTimeOffset? ProviderUpdatedAt { get; private set; }
    public Guid? MergedByUserId { get; private set; }
    public DateTimeOffset? MergedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public int Version { get; private set; } = 1;

    private PullRequestProjection() { }

    public static PullRequestProjection Create(
        Guid projectId,
        Guid repositoryId,
        long providerPrNumber,
        long? providerPrId,
        string title,
        string? description,
        PullRequestState state,
        bool isDraft,
        string sourceBranch,
        string targetBranch,
        string headCommitSha,
        string baseCommitSha,
        string? mergeCommitSha,
        Guid? authorUserId,
        string? authorExternalLogin,
        string? providerUrl,
        PullRequestMergeableState mergeableState,
        DateTimeOffset? providerUpdatedAt,
        DateTimeOffset now)
    {
        return new PullRequestProjection
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            RepositoryId = repositoryId,
            ProviderPrNumber = providerPrNumber,
            ProviderPrId = providerPrId,
            Title = title.Trim(),
            Description = description?.Trim() ?? string.Empty,
            State = state,
            IsDraft = isDraft,
            SourceBranch = sourceBranch.Trim(),
            TargetBranch = targetBranch.Trim(),
            HeadCommitSha = headCommitSha.Trim().ToLowerInvariant(),
            BaseCommitSha = baseCommitSha.Trim().ToLowerInvariant(),
            MergeCommitSha = string.IsNullOrWhiteSpace(mergeCommitSha) ? null : mergeCommitSha.Trim().ToLowerInvariant(),
            AuthorUserId = authorUserId,
            AuthorExternalLogin = authorExternalLogin,
            ProviderUrl = providerUrl,
            MergeableState = mergeableState,
            SyncState = ProviderSyncState.Synced,
            LastSyncedAt = now,
            ProviderUpdatedAt = providerUpdatedAt ?? now,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    /// <summary>
    /// Applies provider state monotonically so delayed/out-of-order webhooks cannot revert newer verified state.
    /// Returns true if the head commit SHA changed.
    /// </summary>
    public bool ApplyProviderState(
        string title,
        string? description,
        PullRequestState state,
        bool isDraft,
        string sourceBranch,
        string targetBranch,
        string headCommitSha,
        string baseCommitSha,
        string? mergeCommitSha,
        PullRequestMergeableState mergeableState,
        string? providerUrl,
        DateTimeOffset? providerUpdatedAt,
        DateTimeOffset? mergedAt,
        DateTimeOffset? closedAt,
        DateTimeOffset now,
        bool forceAuthoritative = false)
    {
        if (!forceAuthoritative && providerUpdatedAt.HasValue && ProviderUpdatedAt.HasValue && providerUpdatedAt.Value < ProviderUpdatedAt.Value)
            return false;

        var normalizedHead = headCommitSha.Trim().ToLowerInvariant();
        var headChanged = !string.Equals(HeadCommitSha, normalizedHead, StringComparison.OrdinalIgnoreCase);

        Title = title.Trim();
        Description = description?.Trim() ?? string.Empty;
        // Once merged in provider, a stale open webhook cannot reopen it.
        if (State != PullRequestState.Merged || state == PullRequestState.Merged)
            State = state;
        IsDraft = isDraft;
        SourceBranch = sourceBranch.Trim();
        TargetBranch = targetBranch.Trim();
        HeadCommitSha = normalizedHead;
        BaseCommitSha = baseCommitSha.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(mergeCommitSha))
            MergeCommitSha = mergeCommitSha.Trim().ToLowerInvariant();
        MergeableState = mergeableState;
        if (!string.IsNullOrWhiteSpace(providerUrl))
            ProviderUrl = providerUrl;
        ProviderUpdatedAt = providerUpdatedAt ?? now;
        if (mergedAt.HasValue) MergedAt = mergedAt;
        if (closedAt.HasValue) ClosedAt = closedAt;
        SyncState = ProviderSyncState.Synced;
        LastSyncError = null;
        LastSyncedAt = now;
        Version++;
        UpdatedAt = now;
        return headChanged;
    }

    public void RecordProviderMerged(Guid mergedByUserId, string? mergeCommitSha, DateTimeOffset now)
    {
        State = PullRequestState.Merged;
        MergedByUserId = mergedByUserId;
        MergedAt = now;
        if (!string.IsNullOrWhiteSpace(mergeCommitSha))
            MergeCommitSha = mergeCommitSha.Trim().ToLowerInvariant();
        SyncState = ProviderSyncState.Synced;
        LastSyncError = null;
        LastSyncedAt = now;
        ProviderUpdatedAt = now;
        Version++;
        UpdatedAt = now;
    }

    public void MarkSyncState(ProviderSyncState state, string? error, DateTimeOffset now)
    {
        SyncState = state;
        LastSyncError = error;
        UpdatedAt = now;
    }
}

public sealed class PullRequestReviewer : BaseEntity
{
    public Guid PullRequestId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid RequestedBy { get; private set; }
    public PullRequestReviewerStatus Status { get; private set; } = PullRequestReviewerStatus.Pending;
    public DateTimeOffset RequestedAt { get; private set; }
    public DateTimeOffset? RespondedAt { get; private set; }

    private PullRequestReviewer() { }

    public static PullRequestReviewer Create(Guid pullRequestId, Guid projectId, Guid userId, Guid requestedBy, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            PullRequestId = pullRequestId,
            ProjectId = projectId,
            UserId = userId,
            RequestedBy = requestedBy,
            Status = PullRequestReviewerStatus.Pending,
            RequestedAt = now
        };

    public void RecordDecision(PullRequestReviewDecision decision, DateTimeOffset now)
    {
        Status = decision switch
        {
            PullRequestReviewDecision.Approve => PullRequestReviewerStatus.Approved,
            PullRequestReviewDecision.RequestChanges => PullRequestReviewerStatus.ChangesRequested,
            _ => PullRequestReviewerStatus.Commented
        };
        RespondedAt = now;
    }

    public void MarkNeedsReassignment(DateTimeOffset now)
    {
        if (Status is PullRequestReviewerStatus.Pending or PullRequestReviewerStatus.ChangesRequested)
        {
            Status = PullRequestReviewerStatus.NeedsReassignment;
            RespondedAt = now;
        }
    }

    public void ResetToPending(DateTimeOffset now)
    {
        Status = PullRequestReviewerStatus.Pending;
        RequestedAt = now;
        RespondedAt = null;
    }

    public static string ToApiStatus(PullRequestReviewerStatus status) => status switch
    {
        PullRequestReviewerStatus.Pending => "pending",
        PullRequestReviewerStatus.Approved => "approved",
        PullRequestReviewerStatus.ChangesRequested => "changes_requested",
        PullRequestReviewerStatus.Commented => "commented",
        PullRequestReviewerStatus.NeedsReassignment => "needs_reassignment",
        _ => "pending"
    };

    public static PullRequestReviewerStatus FromApiStatus(string value) => (value ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "approved" => PullRequestReviewerStatus.Approved,
        "changes_requested" => PullRequestReviewerStatus.ChangesRequested,
        "commented" => PullRequestReviewerStatus.Commented,
        "needs_reassignment" => PullRequestReviewerStatus.NeedsReassignment,
        _ => PullRequestReviewerStatus.Pending
    };
}

public sealed class PullRequestReview : BaseEntity
{
    public Guid PullRequestId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid ReviewerUserId { get; private set; }
    public PullRequestReviewDecision Decision { get; private set; }
    public string ReviewedHeadSha { get; private set; } = default!;
    public string? Body { get; private set; }
    public bool IsStale { get; private set; }
    public string? InvalidatedByCommitSha { get; private set; }
    public DateTimeOffset? InvalidatedAt { get; private set; }
    public long? ProviderReviewId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private PullRequestReview() { }

    public static PullRequestReview Create(
        Guid pullRequestId,
        Guid projectId,
        Guid reviewerUserId,
        PullRequestReviewDecision decision,
        string reviewedHeadSha,
        string? body,
        long? providerReviewId,
        DateTimeOffset now)
    {
        EnumGuard.ThrowIfUndefined(decision, nameof(decision));
        ArgumentException.ThrowIfNullOrWhiteSpace(reviewedHeadSha);
        return new PullRequestReview
        {
            Id = Guid.NewGuid(),
            PullRequestId = pullRequestId,
            ProjectId = projectId,
            ReviewerUserId = reviewerUserId,
            Decision = decision,
            ReviewedHeadSha = reviewedHeadSha.Trim().ToLowerInvariant(),
            Body = string.IsNullOrWhiteSpace(body) ? null : body.Trim(),
            ProviderReviewId = providerReviewId,
            IsStale = false,
            CreatedAt = now
        };
    }

    public void Invalidate(string newHeadCommitSha, DateTimeOffset now)
    {
        if (IsStale) return;
        IsStale = true;
        InvalidatedByCommitSha = newHeadCommitSha.Trim().ToLowerInvariant();
        InvalidatedAt = now;
    }
}
