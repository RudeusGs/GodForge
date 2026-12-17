namespace GodForge.Domain.Enums;

public enum ReviewContextType
{
    Branch = 1,
    Commit = 2,
    File = 3,
    SourceRange = 4,
    PullRequest = 5,
    Finding = 6,
    WorkItem = 7
}

public enum ReviewAnchorStatus
{
    Current = 1,
    Mapped = 2,
    Outdated = 3,
    Ambiguous = 4,
    OriginalUnavailable = 5
}

public enum PullRequestState
{
    Open = 1,
    Closed = 2,
    Merged = 3
}

public enum PullRequestMergeableState
{
    Unknown = 0,
    Mergeable = 1,
    Conflicting = 2,
    Blocked = 3
}

public enum ProviderSyncState
{
    Synced = 1,
    Pending = 2,
    Failed = 3,
    ReconciliationRequired = 4
}

public enum PullRequestReviewDecision
{
    Comment = 1,
    Approve = 2,
    RequestChanges = 3
}

public enum PullRequestReviewerStatus
{
    Pending = 1,
    Approved = 2,
    ChangesRequested = 3,
    Commented = 4,
    NeedsReassignment = 5
}

public enum BranchFindingStatus
{
    Open = 1,
    InProgress = 2,
    Absent = 3,
    VerifiedFixed = 4,
    Suppressed = 5,
    Ignored = 6,
    FalsePositive = 7,
    NotEvaluated = 8,
    Reopened = 9
}

public enum WorkItemType
{
    Epic = 1,
    Feature = 2,
    Task = 3,
    Bug = 4,
    Improvement = 5,
    Refactoring = 6,
    Asset = 7,
    Documentation = 8
}

public enum WorkItemStatus
{
    Backlog = 1,
    Ready = 2,
    InProgress = 3,
    InReview = 4,
    ChangesRequested = 5,
    AwaitingAcceptance = 6,
    Done = 7,
    Cancelled = 8
}

public enum WorkItemWorkflowMode
{
    CodeReview = 1,
    Lightweight = 2
}

public enum WorkItemDependencyType
{
    Blocks = 1,
    RelatesTo = 2,
    Duplicates = 3
}

public enum WorkItemGitLinkTargetType
{
    Branch = 1,
    Commit = 2,
    PullRequest = 3
}

public enum WorkItemGitLinkMethod
{
    Manual = 1,
    BranchName = 2,
    CommitMessage = 3,
    PullRequestTitle = 4,
    PullRequestDescription = 5
}

public enum MilestoneStatus
{
    Planned = 1,
    Active = 2,
    AwaitingAcceptance = 3,
    Accepted = 4,
    Cancelled = 5
}

public enum SprintStatus
{
    Planned = 1,
    Active = 2,
    Completed = 3,
    Cancelled = 4
}

public enum AcceptanceAction
{
    Accepted = 1,
    Rejected = 2,
    Reopened = 3,
    Cancelled = 4
}
