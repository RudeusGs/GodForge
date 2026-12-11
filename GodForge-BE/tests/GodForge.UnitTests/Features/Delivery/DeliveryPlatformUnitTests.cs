using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GodForge.UnitTests.Features.Delivery;

public sealed class DeliveryPlatformUnitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    // =========================================================================
    // 1. Review Anchor Evolution Engine (Parts 5 & 6)
    // =========================================================================

    [Fact]
    public void ExtractAndValidateSnippet_RejectsOutOfBoundsAndComputesDeterministicFingerprint()
    {
        var content = "line1\nfunc _ready():\n    pass\nline4";

        var invalidLow = ReviewAnchorEvolutionEngine.ExtractAndValidateSnippet(content, 0, 2);
        var invalidOrder = ReviewAnchorEvolutionEngine.ExtractAndValidateSnippet(content, 3, 2);
        var invalidHigh = ReviewAnchorEvolutionEngine.ExtractAndValidateSnippet(content, 2, 10);
        Assert.Null(invalidLow);
        Assert.Null(invalidOrder);
        Assert.Null(invalidHigh);

        var validA = ReviewAnchorEvolutionEngine.ExtractAndValidateSnippet(content, 2, 3);
        var validB = ReviewAnchorEvolutionEngine.ExtractAndValidateSnippet(content.Replace("\n", "\r\n"), 2, 3);
        Assert.NotNull(validA);
        Assert.NotNull(validB);
        Assert.Equal("func _ready():\n    pass", validA.Value.Snippet);
        Assert.Equal(validA.Value.Fingerprint, validB.Value.Fingerprint);
    }

    [Fact]
    public void EvaluateAnchor_SameCommit_ReturnsCurrent()
    {
        var result = ReviewAnchorEvolutionEngine.Evaluate(new ReviewAnchorEvolutionEngine.AnchorEvaluationInput(
            OriginalCommitSha: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            TargetCommitSha: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            OriginalFilePath: "scripts/player.gd",
            StartLine: 10,
            EndLine: 12,
            OriginalFingerprint: "fp",
            OriginalSnippet: "var hp = 100",
            OriginalCommitAvailable: true,
            DiffFromOriginalToTarget: null,
            TargetFileContent: null));

        Assert.Equal(ReviewAnchorStatus.Current, result.Status);
        Assert.Equal("scripts/player.gd", result.MappedFilePath);
        Assert.Equal(10, result.MappedStartLine);
        Assert.Equal(12, result.MappedEndLine);
    }

    [Fact]
    public void EvaluateAnchor_UnavailableOriginalCommit_ReturnsOriginalUnavailable()
    {
        var result = ReviewAnchorEvolutionEngine.Evaluate(new ReviewAnchorEvolutionEngine.AnchorEvaluationInput(
            OriginalCommitSha: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            TargetCommitSha: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            OriginalFilePath: "scripts/player.gd",
            StartLine: 5,
            EndLine: 5,
            OriginalFingerprint: "fp",
            OriginalSnippet: "var hp = 100",
            OriginalCommitAvailable: false,
            DiffFromOriginalToTarget: null,
            TargetFileContent: null));

        Assert.Equal(ReviewAnchorStatus.OriginalUnavailable, result.Status);
        Assert.Null(result.MappedStartLine);
    }

    [Fact]
    public void EvaluateAnchor_ShiftedLines_MapsAccurately()
    {
        var rawDiff = """
            diff --git a/scripts/player.gd b/scripts/player.gd
            index 1111111..2222222 100644
            --- a/scripts/player.gd
            +++ b/scripts/player.gd
            @@ -1,3 +1,5 @@
             extends Node2D
            +# Added header 1
            +# Added header 2
             var speed = 10
             var hp = 100
            """;

        var targetContent = "extends Node2D\n# Added header 1\n# Added header 2\nvar speed = 10\nvar hp = 100\nfunc move():\n    pass\n";
        var snippet = "var hp = 100";
        var fp = ReviewAnchorEvolutionEngine.ComputeContextFingerprint(snippet);
        var parsed = ReviewAnchorEvolutionEngine.ParseUnifiedDiff("aaa", "bbb", rawDiff);

        var result = ReviewAnchorEvolutionEngine.Evaluate(new ReviewAnchorEvolutionEngine.AnchorEvaluationInput(
            OriginalCommitSha: "aaa",
            TargetCommitSha: "bbb",
            OriginalFilePath: "scripts/player.gd",
            StartLine: 3,
            EndLine: 3,
            OriginalFingerprint: fp,
            OriginalSnippet: snippet,
            OriginalCommitAvailable: true,
            DiffFromOriginalToTarget: parsed,
            TargetFileContent: targetContent));

        Assert.Equal(ReviewAnchorStatus.Mapped, result.Status);
        Assert.Equal("scripts/player.gd", result.MappedFilePath);
        Assert.Equal(5, result.MappedStartLine);
        Assert.Equal(5, result.MappedEndLine);
    }

    [Fact]
    public void EvaluateAnchor_GitRenamedFile_MapsToNewPath()
    {
        var rawDiff = """
            diff --git a/scripts/player.gd b/scripts/actors/player.gd
            similarity index 95%
            rename from scripts/player.gd
            rename to scripts/actors/player.gd
            """;

        var targetContent = "extends Node2D\nvar hp = 100\n";
        var snippet = "var hp = 100";
        var fp = ReviewAnchorEvolutionEngine.ComputeContextFingerprint(snippet);
        var parsed = ReviewAnchorEvolutionEngine.ParseUnifiedDiff("aaa", "bbb", rawDiff);

        var result = ReviewAnchorEvolutionEngine.Evaluate(new ReviewAnchorEvolutionEngine.AnchorEvaluationInput(
            OriginalCommitSha: "aaa",
            TargetCommitSha: "bbb",
            OriginalFilePath: "scripts/player.gd",
            StartLine: 2,
            EndLine: 2,
            OriginalFingerprint: fp,
            OriginalSnippet: snippet,
            OriginalCommitAvailable: true,
            DiffFromOriginalToTarget: parsed,
            TargetFileContent: targetContent));

        Assert.Equal(ReviewAnchorStatus.Mapped, result.Status);
        Assert.Equal("scripts/actors/player.gd", result.MappedFilePath);
        Assert.Equal(2, result.MappedStartLine);
        Assert.Equal(2, result.MappedEndLine);
    }

    [Fact]
    public void EvaluateAnchor_ModifiedOrDeletedLines_ReturnsOutdated()
    {
        var rawDiff = """
            diff --git a/scripts/player.gd b/scripts/player.gd
            index 1111111..2222222 100644
            --- a/scripts/player.gd
            +++ b/scripts/player.gd
            @@ -1,3 +1,3 @@
             extends Node2D
            -var hp = 100
            +var hp = 250
             var mp = 50
            """;

        var targetContent = "extends Node2D\nvar hp = 250\nvar mp = 50\n";
        var snippet = "var hp = 100";
        var fp = ReviewAnchorEvolutionEngine.ComputeContextFingerprint(snippet);
        var parsed = ReviewAnchorEvolutionEngine.ParseUnifiedDiff("aaa", "bbb", rawDiff);

        var result = ReviewAnchorEvolutionEngine.Evaluate(new ReviewAnchorEvolutionEngine.AnchorEvaluationInput(
            OriginalCommitSha: "aaa",
            TargetCommitSha: "bbb",
            OriginalFilePath: "scripts/player.gd",
            StartLine: 2,
            EndLine: 2,
            OriginalFingerprint: fp,
            OriginalSnippet: snippet,
            OriginalCommitAvailable: true,
            DiffFromOriginalToTarget: parsed,
            TargetFileContent: targetContent));

        Assert.Equal(ReviewAnchorStatus.Outdated, result.Status);
    }

    [Fact]
    public void EvaluateAnchor_DeletedFile_ReturnsOutdated()
    {
        var rawDiff = """
            diff --git a/scripts/old.gd b/scripts/old.gd
            deleted file mode 100644
            --- a/scripts/old.gd
            +++ /dev/null
            @@ -1,2 +0,0 @@
            -extends Node
            -var old = true
            """;

        var parsed = ReviewAnchorEvolutionEngine.ParseUnifiedDiff("aaa", "bbb", rawDiff);

        var result = ReviewAnchorEvolutionEngine.Evaluate(new ReviewAnchorEvolutionEngine.AnchorEvaluationInput(
            OriginalCommitSha: "aaa",
            TargetCommitSha: "bbb",
            OriginalFilePath: "scripts/old.gd",
            StartLine: 2,
            EndLine: 2,
            OriginalFingerprint: ReviewAnchorEvolutionEngine.ComputeContextFingerprint("var old = true"),
            OriginalSnippet: "var old = true",
            OriginalCommitAvailable: true,
            DiffFromOriginalToTarget: parsed,
            TargetFileContent: null));

        Assert.Equal(ReviewAnchorStatus.Outdated, result.Status);
        Assert.Null(result.MappedFilePath);
    }

    [Fact]
    public void EvaluateAnchor_DuplicateSnippetMovedOutOfHunk_ReturnsAmbiguous()
    {
        var rawDiff = """
            diff --git a/scripts/combat.gd b/scripts/combat.gd
            --- a/scripts/combat.gd
            +++ b/scripts/combat.gd
            @@ -1,4 +1,6 @@
             extends Node
            -    apply_damage()
            +    # refactored
            +    apply_damage()
            +    # duplicate
            +    apply_damage()
             func done():
                 pass
            """;

        var targetContent = "extends Node\n    # refactored\n    apply_damage()\n    # duplicate\n    apply_damage()\nfunc done():\n    pass\n";
        var snippet = "    apply_damage()";
        var fp = ReviewAnchorEvolutionEngine.ComputeContextFingerprint(snippet);
        var parsed = ReviewAnchorEvolutionEngine.ParseUnifiedDiff("aaa", "bbb", rawDiff);

        var result = ReviewAnchorEvolutionEngine.Evaluate(new ReviewAnchorEvolutionEngine.AnchorEvaluationInput(
            OriginalCommitSha: "aaa",
            TargetCommitSha: "bbb",
            OriginalFilePath: "scripts/combat.gd",
            StartLine: 2,
            EndLine: 2,
            OriginalFingerprint: fp,
            OriginalSnippet: snippet,
            OriginalCommitAvailable: true,
            DiffFromOriginalToTarget: parsed,
            TargetFileContent: targetContent));

        Assert.Equal(ReviewAnchorStatus.Ambiguous, result.Status);
    }

    // =========================================================================
    // 2. Explainable Project Progress Calculator (Parts 18 & 19)
    // =========================================================================

    [Fact]
    public void ProgressCalculator_EmptyScope_ReturnsNotPlannedWithoutFabricatingPercent()
    {
        var result = ProjectProgressCalculator.Calculate(
            allWorkItems: [],
            milestones: [],
            plan: null,
            approvedBaseline: null,
            configuredEstimationUnit: "points",
            projectTimezone: "UTC",
            utcNow: Now);

        Assert.Equal("not_planned", result.ProgressState);
        Assert.Null(result.OfficialProgressPercent);
        Assert.Equal(0m, result.TotalCurrentPlannedEffort);
    }

    [Fact]
    public void ProgressCalculator_DeduplicatesParentEpicEffortAndCalculatesOfficialProgress()
    {
        var projectId = Guid.NewGuid();
        var reporterId = Guid.NewGuid();
        var milestone = Milestone.Create(
            projectId,
            null,
            "Vertical Slice",
            "Core gameplay loop",
            new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 10),
            null,
            null,
            null,
            null,
            1,
            Now);

        // Parent epic has 10 points, children have 4 + 6 = 10 points. Must NOT double-count to 20!
        var epic = WorkItem.Create(
            projectId, 1, "GF-001", "Combat Epic", null, WorkItemType.Epic, "high",
            WorkItemWorkflowMode.Lightweight, reporterId, null, null, null,
            new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10), 10m, "points",
            milestone.Id, null, null, null, null, Now);

        var childDone = WorkItem.Create(
            projectId, 2, "GF-002", "Melee Hitbox", null, WorkItemType.Task, "high",
            WorkItemWorkflowMode.Lightweight, reporterId, reporterId, null, null,
            new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3), 4m, "points",
            milestone.Id, null, epic.Id, null, null, Now);
        childDone.TransitionTo(WorkItemStatus.InProgress, childDone.Version, Now);
        childDone.TransitionTo(WorkItemStatus.AwaitingAcceptance, childDone.Version, Now);
        childDone.TransitionTo(WorkItemStatus.Done, childDone.Version, Now, reporterId);

        var childInProgress = WorkItem.Create(
            projectId, 3, "GF-003", "Ranged Attack", null, WorkItemType.Task, "medium",
            WorkItemWorkflowMode.CodeReview, reporterId, reporterId, null, null,
            new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 8), 6m, "points",
            milestone.Id, null, epic.Id, null, null, Now);
        childInProgress.TransitionTo(WorkItemStatus.InProgress, childInProgress.Version, Now);

        var cancelled = WorkItem.Create(
            projectId, 4, "GF-004", "Cut Feature", null, WorkItemType.Task, "low",
            WorkItemWorkflowMode.Lightweight, reporterId, null, null, null,
            null, null, 8m, "points", milestone.Id, null, null, null, null, Now);
        cancelled.TransitionTo(WorkItemStatus.Cancelled, cancelled.Version, Now);

        var result = ProjectProgressCalculator.Calculate(
            allWorkItems: [epic, childDone, childInProgress, cancelled],
            milestones: [milestone],
            plan: null,
            approvedBaseline: null,
            configuredEstimationUnit: "points",
            projectTimezone: "UTC",
            utcNow: Now);

        Assert.Equal("tracked", result.ProgressState);
        Assert.Equal(1, result.DeduplicatedParentCount);
        Assert.Equal(1, result.CancelledItemCount);
        Assert.Equal(10m, result.TotalCurrentPlannedEffort);
        Assert.Equal(4m, result.AcceptedPlannedEffort);
        Assert.Equal(6m, result.InProgressEffort);
        Assert.Equal(40m, result.OfficialProgressPercent);
        Assert.Single(result.Milestones);
        Assert.Equal(40m, result.Milestones[0].OfficialProgressPercent);
    }

    [Fact]
    public void ProgressCalculator_NoEstimates_UsesDisclosedTaskCountFallback()
    {
        var projectId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var item1 = WorkItem.Create(
            projectId, 1, "GF-001", "Doc 1", null, WorkItemType.Documentation, "medium",
            WorkItemWorkflowMode.Lightweight, userId, userId, null, null, null, null, null, "points",
            null, null, null, null, null, Now);
        item1.TransitionTo(WorkItemStatus.InProgress, item1.Version, Now);
        item1.TransitionTo(WorkItemStatus.AwaitingAcceptance, item1.Version, Now);
        item1.TransitionTo(WorkItemStatus.Done, item1.Version, Now, userId);

        var item2 = WorkItem.Create(
            projectId, 2, "GF-002", "Doc 2", null, WorkItemType.Documentation, "medium",
            WorkItemWorkflowMode.Lightweight, userId, userId, null, null, null, null, null, "points",
            null, null, null, null, null, Now);

        var result = ProjectProgressCalculator.Calculate(
            allWorkItems: [item1, item2],
            milestones: [],
            plan: null,
            approvedBaseline: null,
            configuredEstimationUnit: "points",
            projectTimezone: "UTC",
            utcNow: Now);

        Assert.Equal("task_count_fallback", result.EstimationMethod);
        Assert.Contains("task-count fallback", result.EstimationDisclosure, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(50m, result.OfficialProgressPercent);
    }

    [Fact]
    public void ProgressCalculator_TimezoneBoundaryResolvesProjectLocalDate()
    {
        // 2026-12-04T20:00:00Z is already 2026-12-05 in Asia/Ho_Chi_Minh (UTC+7).
        var utc = new DateTimeOffset(2026, 12, 4, 20, 0, 0, TimeSpan.Zero);
        var utcDate = ProjectProgressCalculator.ResolveProjectDate(utc, "UTC");
        var vnDate = ProjectProgressCalculator.ResolveProjectDate(utc, "Asia/Ho_Chi_Minh");

        Assert.Equal(new DateOnly(2026, 12, 4), utcDate);
        Assert.Equal(new DateOnly(2026, 12, 5), vnDate);
    }

    // =========================================================================
    // 3. Work Item State Machine & Sequence (Parts 11–13)
    // =========================================================================

    [Fact]
    public void WorkItemStateMachine_EnforcesWorkflowModeConcurrencyAndReopenFlags()
    {
        var projectId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var seq = ProjectWorkItemSequence.Create(projectId, "GF", Now);
        var (num1, key1) = seq.AllocateNext(Now);
        var (num2, key2) = seq.AllocateNext(Now);
        Assert.Equal(1, num1);
        Assert.Equal("GF-001", key1);
        Assert.Equal(2, num2);
        Assert.Equal("GF-002", key2);

        var codeItem = WorkItem.Create(
            projectId, num1, key1, "Fix shader", null, WorkItemType.Bug, "high",
            WorkItemWorkflowMode.CodeReview, userId, userId, null, null, null, null, 3m, "points",
            null, null, null, null, null, Now);
        codeItem.TransitionTo(WorkItemStatus.InProgress, codeItem.Version, Now);

        // CodeReview workflow cannot skip InReview directly to AwaitingAcceptance.
        Assert.Throws<InvalidOperationException>(() =>
            codeItem.TransitionTo(WorkItemStatus.AwaitingAcceptance, codeItem.Version, Now));

        // Stale version rejected.
        Assert.Throws<InvalidOperationException>(() =>
            codeItem.TransitionTo(WorkItemStatus.InReview, expectedVersion: 1, Now));

        // Valid path: InProgress -> InReview -> AwaitingAcceptance -> Done -> Reopen (InProgress).
        codeItem.TransitionTo(WorkItemStatus.InReview, codeItem.Version, Now);
        codeItem.TransitionTo(WorkItemStatus.AwaitingAcceptance, codeItem.Version, Now);
        codeItem.TransitionTo(WorkItemStatus.Done, codeItem.Version, Now, userId);
        Assert.NotNull(codeItem.AcceptedAt);
        Assert.False(codeItem.WasReopened);

        // Done items are NOT flagged for reassignment.
        codeItem.FlagNeedsReassignment("Member removed", Now);
        Assert.False(codeItem.NeedsReassignment);

        // Reopening sets WasReopened and clears CompletedAt.
        codeItem.TransitionTo(WorkItemStatus.InProgress, codeItem.Version, Now);
        Assert.True(codeItem.WasReopened);
        Assert.Null(codeItem.CompletedAt);

        // Active items ARE flagged for reassignment.
        codeItem.FlagNeedsReassignment("Member removed", Now);
        Assert.True(codeItem.NeedsReassignment);
        Assert.Equal("Member removed", codeItem.ReassignmentReason);

        // Lightweight workflow permits InProgress -> AwaitingAcceptance directly.
        var docItem = WorkItem.Create(
            projectId, num2, key2, "Update GDD", null, WorkItemType.Documentation, "low",
            null, userId, userId, null, null, null, null, 2m, "points",
            null, null, null, null, null, Now);
        Assert.Equal(WorkItemWorkflowMode.Lightweight, docItem.WorkflowMode);
        docItem.TransitionTo(WorkItemStatus.InProgress, docItem.Version, Now);
        docItem.TransitionTo(WorkItemStatus.AwaitingAcceptance, docItem.Version, Now);
        Assert.Equal(WorkItemStatus.AwaitingAcceptance, docItem.Status);
    }

    // =========================================================================
    // 4. Git Work-Item Key Parser & Branch Pattern Matching (Parts 14 & 25)
    // =========================================================================

    [Fact]
    public void GitWorkItemKeyParser_ScopesStrictlyToProjectPrefixAndTracksClosingKeywords()
    {
        var matches = GitWorkItemKeyParser.ExtractForPrefix(
            "Fixes GF-24, refs GF-7, closes OTHER-99 and resolves gf-0024",
            "GF");

        Assert.Equal(2, matches.Count);
        var gf24 = Assert.Single(matches, m => m.Key == "GF-024");
        Assert.True(gf24.HasClosingKeyword);
        var gf07 = Assert.Single(matches, m => m.Key == "GF-007");
        Assert.False(gf07.HasClosingKeyword);
        Assert.DoesNotContain(matches, m => m.Key.StartsWith("OTHER", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void GitWorkItemKeyParser_BuildsSafeBranchNamesAndMatchesGlobs()
    {
        Assert.Equal("fix/GF-024-player-collision-bug", GitWorkItemKeyParser.BuildSuggestedBranchName("GF-024", "Player Collision Bug!!", "bug"));
        Assert.Equal("docs/GF-005-readme-update", GitWorkItemKeyParser.BuildSuggestedBranchName("GF-005", "README Update", "documentation"));
        Assert.True(GitWorkItemKeyParser.MatchesBranchPattern("release/1.2", "release/*"));
        Assert.True(GitWorkItemKeyParser.MatchesBranchPattern("main", "main"));
        Assert.False(GitWorkItemKeyParser.MatchesBranchPattern("feature/combat", "release/*"));
    }

    // =========================================================================
    // 5. Branch-Aware Static Findings (Part 9)
    // =========================================================================

    [Fact]
    public void BranchFindingState_IsolatesBranchesRejectsUnindexedProofAndTracksReappearance()
    {
        var projectId = Guid.NewGuid();
        var repoId = Guid.NewGuid();

        var mainState = BranchFindingState.CreateObserved(projectId, repoId, "main", "CYCLIC:combat", null, "sha_main_1", false, Now);
        var featureState = BranchFindingState.CreateObserved(projectId, repoId, "feature/combat", "CYCLIC:combat", null, "sha_feat_1", false, Now);

        // Unindexed region must NEVER mark VerifiedFixed!
        featureState.MarkVerifiedAbsentOnBranch("sha_feat_2", "rules-1.0", regionEvaluated: false, Now);
        Assert.Equal(BranchFindingStatus.NotEvaluated, featureState.Status);
        Assert.Null(featureState.VerifiedFixedCommitSha);

        // Verified absent in feature branch marks only feature branch VerifiedFixed; main stays Open.
        featureState.MarkVerifiedAbsentOnBranch("sha_feat_3", "rules-1.0", regionEvaluated: true, Now);
        Assert.Equal(BranchFindingStatus.VerifiedFixed, featureState.Status);
        Assert.Equal("sha_feat_3", featureState.VerifiedFixedCommitSha);
        Assert.Equal(BranchFindingStatus.Open, mainState.Status);

        // Reappearance on feature branch transitions to Reopened and increments count.
        var reopened = featureState.RecordObservedOnBranch("sha_feat_4", isSuppressed: false, Now);
        Assert.True(reopened);
        Assert.Equal(BranchFindingStatus.Reopened, featureState.Status);
        Assert.Equal(1, featureState.ReappearanceCount);
        Assert.Null(featureState.VerifiedFixedCommitSha);

        // Ignored / FalsePositive require a reason.
        Assert.Throws<ArgumentException>(() => mainState.SetManualDisposition(BranchFindingStatus.FalsePositive, "   ", null, Now));

        // Monotonic evaluation order: an older analysis run must NEVER overwrite a newer branch-head status (Test #11).
        var newerTime = Now.AddMinutes(10);
        var olderTime = Now.AddMinutes(5);
        mainState.MarkVerifiedAbsentOnBranch("sha_main_newer", "rules-1.0", regionEvaluated: true, newerTime, evaluatedRevisionAt: newerTime);
        Assert.Equal(BranchFindingStatus.VerifiedFixed, mainState.Status);

        var staleObserved = mainState.RecordObservedOnBranch("sha_main_older", isSuppressed: false, Now.AddMinutes(15), evaluatedRevisionAt: olderTime);
        Assert.False(staleObserved);
        Assert.Equal(BranchFindingStatus.VerifiedFixed, mainState.Status);
        Assert.Equal("sha_main_newer", mainState.LastEvaluatedCommitSha);
    }

    [Fact]
    public void ProgressCalculator_ExcludesUnapprovedBacklogAndClampsOfficialProgressTo100()
    {
        var projectId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var plannedDone = WorkItem.Create(
            projectId, 1, "GF-001", "Approved Task", null, WorkItemType.Task, "high",
            WorkItemWorkflowMode.Lightweight, userId, userId, null, null, null, null, 5m, "points",
            null, null, null, null, null, Now, isInApprovedPlan: true);
        plannedDone.TransitionTo(WorkItemStatus.InProgress, plannedDone.Version, Now);
        plannedDone.TransitionTo(WorkItemStatus.AwaitingAcceptance, plannedDone.Version, Now);
        plannedDone.TransitionTo(WorkItemStatus.Done, plannedDone.Version, Now, userId);

        // Developer-created unapproved backlog item must NOT distort official plan progress.
        var unapprovedBacklog = WorkItem.Create(
            projectId, 2, "GF-002", "Unapproved Idea", null, WorkItemType.Task, "low",
            WorkItemWorkflowMode.Lightweight, userId, userId, null, null, null, null, 10m, "points",
            null, null, null, null, null, Now, isInApprovedPlan: false);

        var result = ProjectProgressCalculator.Calculate(
            allWorkItems: [plannedDone, unapprovedBacklog],
            milestones: [],
            plan: null,
            approvedBaseline: null,
            configuredEstimationUnit: "points",
            projectTimezone: "UTC",
            utcNow: Now);

        Assert.Equal(1, result.UnapprovedBacklogCount);
        Assert.Equal(5m, result.TotalCurrentPlannedEffort);
        Assert.Equal(100m, result.OfficialProgressPercent);

        // Reopening accepted work immediately drops official progress to 0% (Test #19).
        plannedDone.TransitionTo(WorkItemStatus.InProgress, plannedDone.Version, Now.AddHours(1));
        var afterReopen = ProjectProgressCalculator.Calculate(
            allWorkItems: [plannedDone, unapprovedBacklog],
            milestones: [],
            plan: null,
            approvedBaseline: null,
            configuredEstimationUnit: "points",
            projectTimezone: "UTC",
            utcNow: Now.AddHours(1));
        Assert.Equal(0m, afterReopen.OfficialProgressPercent);
        Assert.Equal(5m, afterReopen.ReopenedEffort);
    }

    // =========================================================================
    // 6. Granular RBAC Matrix Verification (Part 27)
    // =========================================================================

    [Fact]
    public void RolePermissions_EnforcesDeliveryGovernanceBoundariesAcrossProjectRoles()
    {
        var viewer = RolePermissions.GetPermissionsForRole(ProjectRole.Viewer);
        var reviewer = RolePermissions.GetPermissionsForRole(ProjectRole.Reviewer);
        var developer = RolePermissions.GetPermissionsForRole(ProjectRole.Developer);
        var maintainer = RolePermissions.GetPermissionsForRole(ProjectRole.Maintainer);
        var owner = RolePermissions.GetPermissionsForRole(ProjectRole.ProjectOwner);

        // Viewer is strictly read-only.
        Assert.DoesNotContain(Permissions.DiscussionsCreate, viewer);
        Assert.DoesNotContain(Permissions.WorkItemsCreate, viewer);
        Assert.DoesNotContain(Permissions.ReviewsCreate, viewer);

        // Reviewer can review & approve & discuss, cannot create branches or merge PRs.
        Assert.Contains(Permissions.DiscussionsCreate, reviewer);
        Assert.Contains(Permissions.ReviewsCreate, reviewer);
        Assert.Contains(Permissions.ReviewsApprove, reviewer);
        Assert.DoesNotContain(Permissions.PullRequestsMerge, reviewer);
        Assert.DoesNotContain(Permissions.BranchesCreate, reviewer);

        // Developer can create branches, PRs, work items, and comment reviews, but cannot merge or accept work.
        Assert.Contains(Permissions.BranchesCreate, developer);
        Assert.Contains(Permissions.PullRequestsCreate, developer);
        Assert.Contains(Permissions.WorkItemsCreate, developer);
        Assert.Contains(Permissions.ReviewsCreate, developer);
        Assert.DoesNotContain(Permissions.PullRequestsMerge, developer);
        Assert.DoesNotContain(Permissions.WorkItemsAccept, developer);

        // Maintainer can merge PRs, manage milestones and view team workload, cannot manage plan baseline or accept work by default.
        Assert.Contains(Permissions.PullRequestsMerge, maintainer);
        Assert.Contains(Permissions.WorkloadRead, maintainer);
        Assert.Contains(Permissions.MilestonesManage, maintainer);
        Assert.DoesNotContain(Permissions.PlansManage, maintainer);
        Assert.DoesNotContain(Permissions.WorkItemsAccept, maintainer);

        // ProjectOwner holds full governance authority.
        Assert.Contains(Permissions.PlansManage, owner);
        Assert.Contains(Permissions.MilestonesManage, owner);
        Assert.Contains(Permissions.WorkItemsAccept, owner);
        Assert.Contains(Permissions.PullRequestsMerge, owner);
    }

    // =========================================================================
    // 7. EF Core Migration Snapshot Consistency (Part 30)
    // =========================================================================

    [Fact]
    public void EfCoreModel_MatchesLatestMigrationSnapshotWithZeroPendingChanges()
    {
        var options = new DbContextOptionsBuilder<GodForgeDbContext>()
            .UseNpgsql("Host=localhost;Port=5433;Database=offline_model_check;Username=godforge;Password=godforge")
            .UseSnakeCaseNamingConvention()
            .Options;

        using var db = new GodForgeDbContext(options);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
