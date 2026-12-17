using GodForge.Application.Common.Models;

namespace GodForge.UnitTests.Profiles;

/// <summary>
/// Regression tests for the developer-contribution attribution rules.
///
/// Defects these tests lock down:
/// 1. A finding ASSIGNMENT was counted as a resolution (an assignment is not a
///    resolution).
/// 2. A genuine finding RESOLUTION was silently DROPPED, because the activity
///    allowlist did not include <c>finding.status_changed</c> and the resolution fact
///    lives in the status-history ledger rather than in the action name.
/// 3. A re-open / in-progress transition was counted as a resolution.
/// </summary>
public sealed class ContributionAttributionTests
{
    [Fact]
    public void AssignmentIsNeverCountedAsResolution()
    {
        // An assignment is counted as ordinary finding activity, never as a resolution.
        Assert.Equal(ContributionTypes.FindingActivity,
            ContributionTypes.FromActivityAction(ActivityActions.FindingAssigned));
        Assert.NotEqual(ContributionTypes.FindingResolved,
            ContributionTypes.FromActivityAction(ActivityActions.FindingAssigned));
    }

    [Fact]
    public void CommentIsNeverCountedAsResolution()
    {
        Assert.Equal(ContributionTypes.FindingActivity,
            ContributionTypes.FromActivityAction(ActivityActions.FindingCommented));
    }

    [Fact]
    public void StatusChangedActionIsNotMappedDirectly_BecauseResolutionRequiresTargetStatus()
    {
        // `finding.status_changed` covers resolved, in_progress, reopened and ignored.
        // Mapping the ACTION to `finding_resolved` would count every one of them as a
        // resolution, so the action is intentionally excluded from the action mapping
        // and resolved from the status-history ledger instead.
        Assert.Null(ContributionTypes.FromActivityAction(ActivityActions.FindingStatusChanged));
    }

    [Theory]
    [InlineData("resolved", true)]
    [InlineData("RESOLVED", true)]
    [InlineData("in_progress", false)]
    [InlineData("reopened", false)]
    [InlineData("ignored", false)]
    [InlineData("false_positive", false)]
    [InlineData("open", false)]
    [InlineData(null, false)]
    public void OnlyAnActualResolvedTargetIsAResolution(string? status, bool expected)
    {
        Assert.Equal(expected, FindingStatusValues.IsResolution(status));
    }

    [Fact]
    public void StatusChangedIsExcludedFromTheActivityInsightAllowlist()
    {
        // If `finding.status_changed` were allowlisted, the activity branch would double
        // count resolutions (once from activity, once from the status ledger) AND would
        // misclassify non-resolution transitions.
        Assert.False(ActivityActions.DeveloperInsightActions.Contains(ActivityActions.FindingStatusChanged));
    }

    [Fact]
    public void EveryAllowlistedActionMapsToAContributionType()
    {
        // A canonical action that is allowlisted but unmapped would silently fall back
        // to `finding_activity` and corrupt the analytics buckets.
        foreach (var action in ActivityActions.DeveloperInsightActions)
        {
            Assert.NotNull(ContributionTypes.FromActivityAction(action));
        }
    }

    [Fact]
    public void KnownActionsMapToTheirExpectedContributionTypes()
    {
        Assert.Equal(ContributionTypes.ReviewComment, ContributionTypes.FromActivityAction(ActivityActions.ReviewCommentCreated));
        Assert.Equal(ContributionTypes.ReviewComment, ContributionTypes.FromActivityAction(ActivityActions.ReviewThreadCreated));
        Assert.Equal(ContributionTypes.AssetUploaded, ContributionTypes.FromActivityAction(ActivityActions.VaultAssetUploaded));
        Assert.Equal(ContributionTypes.ReportExported, ContributionTypes.FromActivityAction(ActivityActions.ReportExported));
        Assert.Equal(ContributionTypes.RepositoryCreated, ContributionTypes.FromActivityAction(ActivityActions.RepositoryLinked));
    }

    [Fact]
    public void UnknownActionsAreNotCounted()
    {
        Assert.Null(ContributionTypes.FromActivityAction("page.viewed"));
        Assert.Null(ContributionTypes.FromActivityAction(""));
        Assert.Null(ContributionTypes.FromActivityAction("finding.something_new"));
    }

    [Fact]
    public void ContributionTypeConstantsAreStable()
    {
        // These strings are persisted in aggregates and surfaced in the UI; changing them
        // silently breaks historical analytics.
        Assert.Equal("project_created", ContributionTypes.ProjectCreated);
        Assert.Equal("analysis_triggered", ContributionTypes.AnalysisTriggered);
        Assert.Equal("finding_resolved", ContributionTypes.FindingResolved);
        Assert.Equal("finding_activity", ContributionTypes.FindingActivity);
        Assert.Equal("review_comment", ContributionTypes.ReviewComment);
        Assert.Equal("report_exported", ContributionTypes.ReportExported);
        Assert.Equal("asset_uploaded", ContributionTypes.AssetUploaded);
        Assert.Equal("repository_created", ContributionTypes.RepositoryCreated);
    }

    [Fact]
    public void ActivityActionConstantsAreStable()
    {
        Assert.Equal("finding.assigned", ActivityActions.FindingAssigned);
        Assert.Equal("finding.status_changed", ActivityActions.FindingStatusChanged);
        Assert.Equal("finding.commented", ActivityActions.FindingCommented);
        Assert.Equal("review.comment_created", ActivityActions.ReviewCommentCreated);
        Assert.Equal("vault.asset_uploaded", ActivityActions.VaultAssetUploaded);
        Assert.Equal("report.exported", ActivityActions.ReportExported);
        Assert.Equal("repository.linked", ActivityActions.RepositoryLinked);
    }
}
