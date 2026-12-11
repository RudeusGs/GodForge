namespace GodForge.Application.Common.Models;

/// <summary>
/// Canonical activity action identifiers emitted by GodForge writers and consumed by
/// aggregation surfaces (contribution analytics, activity feeds, audit projections).
///
/// These are the SINGLE source of truth. Writers must use these constants instead of
/// inline string literals, and readers must match against them instead of guessing at
/// spelling variants. Previously the contribution service matched a hard-coded subset
/// of actions, which silently dropped real events (for example <c>finding.status_changed</c>)
/// and mis-categorised others (a finding assignment was counted as finding activity,
/// while a genuine resolution was counted separately from the status transition).
/// </summary>
public static class ActivityActions
{
    // --- Findings -------------------------------------------------------
    public const string FindingAssigned = "finding.assigned";
    public const string FindingStatusChanged = "finding.status_changed";
    public const string FindingCommented = "finding.commented";
    public const string FindingSuppressed = "finding.suppressed";
    public const string FindingSuppressionRevoked = "finding.suppression_revoked";

    // --- Collaboration / review -----------------------------------------
    public const string ReviewCommentCreated = "review.comment_created";
    public const string ReviewThreadCreated = "review.thread_created";
    public const string ReviewThreadResolved = "review.thread_resolved";
    public const string ReviewThreadReopened = "review.thread_reopened";

    // --- Pull requests & branches ---------------------------------------
    public const string BranchCreated = "branch.created";
    public const string PullRequestCreated = "pull_request.created";
    public const string PullRequestReviewed = "pull_request.reviewed";
    public const string PullRequestMerged = "pull_request.merged";

    // --- Work items, plans & milestones ---------------------------------
    public const string WorkItemCreated = "work_item.created";
    public const string WorkItemUpdated = "work_item.updated";
    public const string WorkItemTransitioned = "work_item.transitioned";
    public const string WorkItemAccepted = "work_item.accepted";
    public const string WorkItemReopened = "work_item.reopened";
    public const string PlanUpdated = "plan.updated";
    public const string PlanBaselineApproved = "plan.baseline_approved";
    public const string MilestoneCreated = "milestone.created";
    public const string MilestoneAccepted = "milestone.accepted";

    // --- Assets ---------------------------------------------------------
    public const string VaultAssetUploaded = "vault.asset_uploaded";
    public const string VaultPolicyUpdated = "vault.policy_updated";
    public const string VaultAssetDeleted = "vault.asset_deleted";
    public const string VaultDownloadIssued = "vault.download_issued";
    public const string VaultDownloadDenied = "vault.download_denied";

    // --- Reports --------------------------------------------------------
    public const string ReportExportRequested = "report.export_requested";
    public const string ReportExported = "report.exported";

    // --- Repository -----------------------------------------------------
    public const string RepositoryLinked = "repository.linked";
    public const string RepositoryProvisionRequested = "repository.provision.requested";
    public const string RepositoryBranchProtectionUpdated = "repository.branch.protection.updated";

    // --- Jobs ------------------------------------------------------------
    public const string JobCancelled = "job.cancelled";
    public const string JobRetried = "job.retried";

    /// <summary>
    /// Every action the developer-insights aggregation is allowed to surface.
    /// The allowlist is explicit so a new writer action never silently changes
    /// analytics output, and so page views / automated jobs cannot inflate counts.
    /// </summary>
    public static readonly IReadOnlySet<string> DeveloperInsightActions = new HashSet<string>(StringComparer.Ordinal)
    {
        FindingAssigned,
        FindingCommented,
        FindingSuppressed,
        FindingSuppressionRevoked,
        ReviewCommentCreated,
        ReviewThreadCreated,
        VaultAssetUploaded,
        ReportExported,
        RepositoryLinked
    };

    /// <summary>
    /// Actions that represent a genuine, committed business transition to <c>Resolved</c>.
    /// A finding assignment or a comment is never a resolution.
    /// </summary>
    public static bool IsResolutionAction(string action) =>
        string.Equals(action, FindingStatusChanged, StringComparison.Ordinal);
}

/// <summary>
/// Canonical finding workflow status values as persisted in
/// <c>collaboration.finding_status_histories.to_status</c>. The contribution aggregation
/// layer matches against these instead of inline literals so a spelling drift can never
/// silently reclassify a status transition.
/// </summary>
public static class FindingStatusValues
{
    public const string Open = "open";
    public const string InProgress = "in_progress";
    public const string Resolved = "resolved";
    public const string Ignored = "ignored";
    public const string FalsePositive = "false_positive";
    public const string Reopened = "reopened";

    /// <summary>
    /// True only for a genuine business resolution. An assignment, a comment, or a
    /// re-open is never a resolution.
    /// </summary>
    public static bool IsResolution(string? status) =>
        string.Equals(status, Resolved, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Canonical developer-insight contribution types produced by the aggregation layer.
/// These are intentionally distinct from <see cref="ActivityActions"/>: an action is what
/// happened, a contribution type is how it is counted.
/// </summary>
public static class ContributionTypes
{
    public const string ProjectCreated = "project_created";
    public const string AnalysisTriggered = "analysis_triggered";
    public const string FindingResolved = "finding_resolved";
    public const string FindingActivity = "finding_activity";
    public const string ReviewComment = "review_comment";
    public const string ReportExported = "report_exported";
    public const string AssetUploaded = "asset_uploaded";
    public const string RepositoryCreated = "repository_created";

    /// <summary>
    /// Maps a canonical activity action onto its developer-insight contribution type.
    /// Returns <c>null</c> for actions that are not user-visible developer contributions.
    /// </summary>
    public static string? FromActivityAction(string action) => action switch
    {
        ActivityActions.FindingAssigned => FindingActivity,
        ActivityActions.FindingCommented => FindingActivity,
        ActivityActions.FindingSuppressed => FindingActivity,
        ActivityActions.FindingSuppressionRevoked => FindingActivity,
        ActivityActions.ReviewCommentCreated => ReviewComment,
        ActivityActions.ReviewThreadCreated => ReviewComment,
        ActivityActions.VaultAssetUploaded => AssetUploaded,
        ActivityActions.ReportExported => ReportExported,
        ActivityActions.RepositoryLinked => RepositoryCreated,
        // `finding.status_changed` is intentionally NOT mapped here. A status change is
        // only a resolution when it actually transitions TO `resolved`; that fact lives
        // in the status history ledger, not in the action name. Mapping it here would
        // count re-opens and in-progress transitions as resolutions.
        _ => null
    };
}
