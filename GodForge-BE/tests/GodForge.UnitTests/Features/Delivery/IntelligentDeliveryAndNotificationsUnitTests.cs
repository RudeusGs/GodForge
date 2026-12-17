using GodForge.Application.Features.Delivery.Services;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Enums;

namespace GodForge.UnitTests.Features.Delivery;

public sealed class IntelligentDeliveryAndNotificationsUnitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 18, 0, 0, TimeSpan.Zero); // 2026-12-12 01:00 in Asia/Ho_Chi_Minh (+07:00)
    private static readonly Guid ProjectId = Guid.NewGuid();
    private static readonly Guid OrgId = Guid.NewGuid();
    private static readonly Guid ActorId = Guid.NewGuid();

    private static WorkItem MakeItem(
        int seq,
        string title,
        WorkItemStatus status = WorkItemStatus.Ready,
        decimal? effort = null,
        string unit = "points",
        decimal? durationDays = null,
        DateOnly? start = null,
        DateOnly? due = null,
        Guid? milestoneId = null,
        Guid? parentId = null,
        bool inPlan = true)
    {
        var wi = WorkItem.Create(
            ProjectId, seq, $"GF-{seq:D3}", title, null, WorkItemType.Task, "medium",
            WorkItemWorkflowMode.Lightweight, ActorId, null, null, null,
            start, due, effort, unit, milestoneId, null, parentId, "[]", "[]", Now,
            isInApprovedPlan: inPlan, estimatedDurationDays: durationDays);

        if (status == WorkItemStatus.InProgress)
            wi.TransitionTo(WorkItemStatus.InProgress, wi.Version, Now);
        else if (status == WorkItemStatus.AwaitingAcceptance)
        {
            wi.TransitionTo(WorkItemStatus.InProgress, wi.Version, Now);
            wi.TransitionTo(WorkItemStatus.AwaitingAcceptance, wi.Version, Now);
        }
        else if (status == WorkItemStatus.Done)
        {
            wi.TransitionTo(WorkItemStatus.InProgress, wi.Version, Now);
            wi.TransitionTo(WorkItemStatus.AwaitingAcceptance, wi.Version, Now);
            wi.TransitionTo(WorkItemStatus.Done, wi.Version, Now, ActorId);
        }
        else if (status == WorkItemStatus.Cancelled)
        {
            wi.TransitionTo(WorkItemStatus.Cancelled, wi.Version, Now);
        }
        else if (status == WorkItemStatus.Ready)
        {
            wi.TransitionTo(WorkItemStatus.Ready, wi.Version, Now);
        }
        return wi;
    }

    [Fact]
    public void CanonicalDeadlinePolicy_RespectsProjectTimezoneAndClassifiesAllBuckets()
    {
        // At 18:00 UTC on Dec 11, UTC is Dec 11 while Asia/Ho_Chi_Minh (+7) is already Dec 12!
        var utcToday = CanonicalDeadlinePolicy.ResolveProjectDate(Now, "UTC");
        var vnToday = CanonicalDeadlinePolicy.ResolveProjectDate(Now, "Asia/Ho_Chi_Minh");

        Assert.Equal(new DateOnly(2026, 12, 11), utcToday);
        Assert.Equal(new DateOnly(2026, 12, 12), vnToday);

        // An item due Dec 11 is "due_today" in UTC, but ALREADY "overdue" in Asia/Ho_Chi_Minh!
        var dueDec11 = new DateOnly(2026, 12, 11);
        Assert.Equal(CanonicalDeadlinePolicy.BucketDueToday, CanonicalDeadlinePolicy.ClassifyWorkItem(WorkItemStatus.InProgress, dueDec11, utcToday, "UTC", 3).Bucket);
        Assert.Equal(CanonicalDeadlinePolicy.BucketOverdue, CanonicalDeadlinePolicy.ClassifyWorkItem(WorkItemStatus.InProgress, dueDec11, vnToday, "Asia/Ho_Chi_Minh", 3).Bucket);

        Assert.Equal(CanonicalDeadlinePolicy.BucketDueTomorrow, CanonicalDeadlinePolicy.ClassifyWorkItem(WorkItemStatus.Ready, new DateOnly(2026, 12, 12), utcToday, "UTC", 3).Bucket);
        Assert.Equal(CanonicalDeadlinePolicy.BucketDueSoon, CanonicalDeadlinePolicy.ClassifyWorkItem(WorkItemStatus.Ready, new DateOnly(2026, 12, 14), utcToday, "UTC", 3).Bucket);
        Assert.Equal(CanonicalDeadlinePolicy.BucketUpcoming, CanonicalDeadlinePolicy.ClassifyWorkItem(WorkItemStatus.Ready, new DateOnly(2026, 12, 15), utcToday, "UTC", 3).Bucket);
        Assert.Equal(CanonicalDeadlinePolicy.BucketCompleted, CanonicalDeadlinePolicy.ClassifyWorkItem(WorkItemStatus.Done, dueDec11, vnToday, "Asia/Ho_Chi_Minh", 3).Bucket);
        Assert.Equal(CanonicalDeadlinePolicy.BucketCancelled, CanonicalDeadlinePolicy.ClassifyWorkItem(WorkItemStatus.Cancelled, dueDec11, vnToday, "Asia/Ho_Chi_Minh", 3).Bucket);

        // Dedupe key changes when due date changes so rescheduled items get fresh reminders cleanly.
        var k1 = CanonicalDeadlinePolicy.BuildDeadlineDedupeKey("wi", ProjectId, new DateOnly(2026, 12, 12), CanonicalDeadlinePolicy.BucketDueTomorrow, utcToday);
        var k2 = CanonicalDeadlinePolicy.BuildDeadlineDedupeKey("wi", ProjectId, new DateOnly(2026, 12, 14), CanonicalDeadlinePolicy.BucketDueSoon, utcToday);
        Assert.NotEqual(k1, k2);
    }

    [Fact]
    public void CriticalPathCalculator_ComputesExactManuallyVerifiedEsEfLsLfFloatAndMultipleCriticalPaths()
    {
        // Manually verified DAG:
        //   A (3d) -> B (5d) -> D (2d)  => Path 1 = 10d (Critical, Float = 0)
        //   A (3d) -> C (2d) -> D (2d)  => Path 2 = 7d  (Non-critical, C has ES=3, EF=5, LS=6, LF=8, TotalFloat=3)
        //   A (3d) -> E (5d) -> D (2d)  => Path 3 = 10d (Second simultaneous Critical Path!)
        //   Z (0d) -> D (2d)            => Zero-duration milestone check
        //   Non-blocking RelatesTo(C -> B) MUST NOT affect scheduling!
        var ms = Milestone.Create(ProjectId, null, "Alpha", null, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10), ActorId, "[]", null, "[]", 0, Now);
        var a = MakeItem(1, "A", durationDays: 3m, milestoneId: ms.Id);
        var b = MakeItem(2, "B", durationDays: 5m, milestoneId: ms.Id);
        var c = MakeItem(3, "C", durationDays: 2m, milestoneId: ms.Id);
        var d = MakeItem(4, "D", durationDays: 2m, milestoneId: ms.Id);
        var e = MakeItem(5, "E", durationDays: 5m, milestoneId: ms.Id);
        var zeroMs = MakeItem(6, "ZeroGate", durationDays: 0m, milestoneId: ms.Id);
        var cancelled = MakeItem(7, "CancelledTask", status: WorkItemStatus.Cancelled, durationDays: 99m);

        var deps = new List<WorkItemDependency>
        {
            WorkItemDependency.Create(ProjectId, a.Id, b.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            WorkItemDependency.Create(ProjectId, a.Id, c.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            WorkItemDependency.Create(ProjectId, a.Id, e.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            WorkItemDependency.Create(ProjectId, b.Id, d.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            WorkItemDependency.Create(ProjectId, c.Id, d.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            WorkItemDependency.Create(ProjectId, e.Id, d.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            WorkItemDependency.Create(ProjectId, d.Id, zeroMs.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            // Non-blocking relation MUST be ignored by CPM math:
            WorkItemDependency.Create(ProjectId, c.Id, b.Id, WorkItemDependencyType.RelatesTo, ActorId, Now)
        };

        var anchor = new DateOnly(2026, 12, 1);
        var result = CriticalPathCalculator.Compute([a, b, c, d, e, zeroMs, cancelled], deps, [ms], anchor);

        Assert.Equal("computed", result.CpmStatus);
        Assert.True(result.IsCpmReliable);
        Assert.Equal(CriticalPathCalculator.MethodologyDisclosureKey, result.MethodologyDisclosure);
        Assert.Equal(10m, result.ProjectMinimumDurationDays);
        Assert.Equal(1, result.ExcludedCancelledCount);
        Assert.Equal(2, result.CriticalPaths.Count); // A->B->D->ZeroGate and A->E->D->ZeroGate

        var byKey = result.Nodes.ToDictionary(n => n.Key);
        Assert.Equal(0m, byKey["GF-001"].EarliestStartDay);
        Assert.Equal(3m, byKey["GF-001"].EarliestFinishDay);
        Assert.True(byKey["GF-001"].IsCritical);

        Assert.Equal(3m, byKey["GF-003"].EarliestStartDay);
        Assert.Equal(5m, byKey["GF-003"].EarliestFinishDay);
        Assert.Equal(6m, byKey["GF-003"].LatestStartDay);
        Assert.Equal(8m, byKey["GF-003"].LatestFinishDay);
        Assert.Equal(3m, byKey["GF-003"].TotalFloatDays);
        Assert.False(byKey["GF-003"].IsCritical);

        // Zero-duration milestone at end of critical path is critical with ES=EF=10, Float=0.
        Assert.Equal(10m, byKey["GF-006"].EarliestStartDay);
        Assert.Equal(10m, byKey["GF-006"].EarliestFinishDay);
        Assert.Equal(0m, byKey["GF-006"].TotalFloatDays);
        Assert.True(byKey["GF-006"].IsCritical);

        // What-if simulation: delaying critical task B by 4 days increases project duration by +4d & breaches milestone target date!
        var simCritical = CriticalPathCalculator.SimulateDelay([a, b, c, d, e, zeroMs], deps, [ms], b.Id, delayDays: 4m, null, anchor);
        Assert.Equal(4m, simCritical.ProjectDurationDeltaDays);
        Assert.Contains("GF-004", simCritical.AffectedDownstreamKeys);
        Assert.Single(simCritical.ImpactedMilestones);
        Assert.True(simCritical.ImpactedMilestones[0].BreachesTargetDate);

        // Delaying non-critical task C by 2 days (within its 3d float) does NOT delay project!
        var simNonCritical = CriticalPathCalculator.SimulateDelay([a, b, c, d, e, zeroMs], deps, [ms], c.Id, delayDays: 2m, null, anchor);
        Assert.Equal(0m, simNonCritical.ProjectDurationDeltaDays);
        Assert.False(simNonCritical.BecomesCritical);
    }

    [Fact]
    public void CriticalPathCalculator_NeverTreatsStoryPointsAsDaysAndDeduplicatesParents()
    {
        var parent = MakeItem(1, "Epic", effort: 13m, unit: "points");
        var child = MakeItem(2, "Subtask", effort: 8m, unit: "points", parentId: parent.Id);

        var result = CriticalPathCalculator.Compute([parent, child], [], [], new DateOnly(2026, 12, 1));

        Assert.Equal("insufficient_duration_data", result.CpmStatus);
        Assert.False(result.IsCpmReliable);
        Assert.Null(result.ProjectMinimumDurationDays);
        Assert.Equal(1, result.DeduplicatedParentCount);
        Assert.Equal(1, result.NodesMissingDuration);
    }

    [Fact]
    public void AssignmentRecommendationEngine_IsDeterministicNeutralOnMissingDataAndPreventsSelfApproval()
    {
        var taskId = Guid.NewGuid();
        var alice = Guid.NewGuid(); // Overallocated, matching skills
        var bob = Guid.NewGuid();   // Available, matching skills, familiar with module
        var carol = Guid.NewGuid(); // Unconfigured capacity & no declared skills -> must stay neutral (50), not penalized to 0!
        var viewer = Guid.NewGuid(); // Cannot be assigned or review

        var context = new AssignmentRecommendationEngine.WorkItemAssignmentContext(
            taskId, "GF-010", 5m, "points", CurrentAssigneeUserId: bob, AuthorOrReporterUserId: bob,
            RequiredSkills: ["gdscript", "shaders"], RelatedModuleKeys: ["scripts/combat"], PreventSelfApproval: true);

        var candidates = new List<AssignmentRecommendationEngine.CandidateMemberProfile>
        {
            new(alice, "Alice", "Developer", true, true, true, 10m, "points", 12m, 3, 2, 1, 3, ["gdscript", "shaders"], "available", 100m, 0, 0),
            new(bob, "Bob", "Developer", true, true, true, 20m, "points", 5m, 1, 0, 0, 1, ["gdscript", "shaders"], "available", 100m, 3, 2),
            new(carol, "Carol", "Developer", true, true, false, null, "points", 0m, 0, 0, 0, 0, [], "available", 100m, 0, 0),
            new(viewer, "Viewer", "Viewer", false, false, false, null, "points", 0m, 0, 0, 0, 0, ["gdscript"], "available", 100m, 5, 5),
        };

        var rec = AssignmentRecommendationEngine.Recommend(context, candidates, "default_week");

        // Viewer excluded completely.
        Assert.DoesNotContain(rec.AssigneeRecommendations, c => c.UserId == viewer);
        Assert.DoesNotContain(rec.ReviewerRecommendations, r => r.UserId == viewer);

        // Bob ranks #1 (fits capacity, 100% skills, high module familiarity, 0 overdue).
        Assert.Equal(bob, rec.AssigneeRecommendations[0].UserId);
        Assert.Equal(100, rec.AssigneeRecommendations[0].DataCompletenessPercent);

        // Carol with missing capacity & skills stays neutral (50) on missing dimensions and reports honest low completeness.
        var carolScore = rec.AssigneeRecommendations.Single(c => c.UserId == carol);
        Assert.Equal(50m, carolScore.CapacityFitScore);
        Assert.Equal(50m, carolScore.SkillMatchScore);
        Assert.True(carolScore.DataCompletenessPercent < 50);
        Assert.Equal("low", carolScore.ConfidenceLevel);

        // Reviewer recommendation excludes Bob because Bob is CurrentAssigneeUserId and PreventSelfApproval = true!
        Assert.DoesNotContain(rec.ReviewerRecommendations, r => r.UserId == bob);
        // Carol has 0 pending reviews vs Alice's 3 pending reviews -> Carol ranks ahead of Alice for review!
        Assert.Equal(carol, rec.ReviewerRecommendations[0].UserId);
    }

    [Fact]
    public void ProjectProgressCalculator_SeparatesOfficialProgressFromExecutionBreakdownAndPreservesUnapprovedCount()
    {
        var unapproved = MakeItem(1, "Backlog Idea", status: WorkItemStatus.Backlog, effort: 5m, inPlan: false);
        var notPlanned = ProjectProgressCalculator.Calculate([unapproved], [], null, null, "points", "UTC", Now);
        Assert.Equal("not_planned", notPlanned.ProgressState);
        Assert.Equal(1, notPlanned.UnapprovedBacklogCount);

        var doneItem = MakeItem(2, "Done Task", status: WorkItemStatus.Done, effort: 4m, inPlan: true);
        var wipItem = MakeItem(3, "WIP Task", status: WorkItemStatus.InProgress, effort: 6m, inPlan: true);
        var tracked = ProjectProgressCalculator.Calculate([unapproved, doneItem, wipItem], [], null, null, "points", "UTC", Now);

        // Official progress is strictly Accepted (4) / TotalPlanned (10) = 40%, NEVER inflated by WIP!
        Assert.Equal(40m, tracked.OfficialProgressPercent);
        Assert.NotNull(tracked.ExecutionBreakdown);
        Assert.Equal(1, tracked.ExecutionBreakdown!.AcceptedCount);
        Assert.Equal(1, tracked.ExecutionBreakdown.InProgressCount);
        Assert.Equal(100m, tracked.ExecutionBreakdown.ExecutionActivityPercent);
    }

    [Fact]
    public void ProjectRiskAnalyzer_PrioritizesAllEightCategoriesInStrictOrder()
    {
        var input = new ProjectRiskAnalyzer.RiskInput(
            OrgId, ProjectId, new DateOnly(2026, 12, 11), Now,
            CriticalFindings: [new("f1", "CYCLIC_DEPENDENCY", "res://a.gd", "main", null, null)],
            BlockedWorkItems: [new(Guid.NewGuid(), "GF-001", "Combat", "GF-000", true, "Alpha", null, null)],
            OverdueMilestones: [new(Guid.NewGuid(), "Alpha", new DateOnly(2026, 12, 1), 10, false, null, null)],
            UnassignedWorkItems: [new(Guid.NewGuid(), "GF-002", "HUD", false, "Alpha", null)],
            OverallocatedMembers: [new(Guid.NewGuid(), "Alice", 30m, 20m, "points")],
            PullRequests: [new(Guid.NewGuid(), 12, "Fix bug", Now.AddHours(-72), true, true, true, null, null)],
            MissingEvidenceWorkItems: [new(Guid.NewGuid(), "GF-003", "Audio", "pr_merged", null, null)]);

        var risks = ProjectRiskAnalyzer.Analyze(input);

        Assert.Equal(8, risks.Count);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], risks.Select(r => r.PriorityRank).ToArray());
        Assert.All(risks, r => Assert.Equal(OrgId, r.Target.OrganizationId));
    }

    [Fact]
    public void CanonicalNotificationCatalog_BuildsOrgAwareLinksForAllTargetTypes()
    {
        Assert.True(CanonicalNotificationCatalog.AllEvents.Count >= 24);
        var wiTarget = new CanonicalNotificationCatalog.NotificationTargetDto("work_item", OrgId, ProjectId, Guid.NewGuid().ToString(), "GF-024", Tab: "acceptance");
        var link = CanonicalNotificationCatalog.BuildCanonicalLink(wiTarget);
        Assert.Equal($"/organizations/{OrgId}/projects/{ProjectId}/work?item=GF-024&tab=acceptance", link);

        var prTarget = new CanonicalNotificationCatalog.NotificationTargetDto("pull_request", OrgId, ProjectId, "pr-1", "#7", FilePath: "scripts/player.gd", StartLine: 42);
        var prLink = CanonicalNotificationCatalog.BuildCanonicalLink(prTarget);
        Assert.Contains($"/organizations/{OrgId}/projects/{ProjectId}/pull-requests?pr=pr-1", prLink);
        Assert.Contains("line=42", prLink);
    }

    [Fact]
    public void CriticalPathCalculator_ProjectsParentChildBlockingDependenciesWithoutDoubleCountingOrCycles()
    {
        // Hierarchy:
        //   Epic1 (parent, 99d ignored)
        //     -> Feature1 (parent, 50d ignored)
        //        -> LeafA (3d)
        //        -> LeafB (4d)
        //   Epic2 (parent, 99d ignored)
        //     -> LeafC (5d)
        //   Standalone LeafD (2d)
        // Dependencies:
        //   1. LeafD (2d) blocks Epic1         [leaf -> parent -> nested leaves A, B] => ES(A)=2, EF(A)=5; ES(B)=2, EF(B)=6
        //   2. Epic1 blocks Epic2              [parent -> parent]                     => ES(C)=max(5,6)=6, EF(C)=11
        //   3. Epic2 blocks LeafE (1d)         [parent -> leaf]                       => ES(E)=11, EF(E)=12
        //   4. Epic1 blocks LeafA (ancestor -> descendant) => MUST NOT create a spurious cycle!
        var epic1 = MakeItem(1, "Epic1", durationDays: 99m);
        var feat1 = MakeItem(2, "Feature1", durationDays: 50m, parentId: epic1.Id);
        var leafA = MakeItem(3, "LeafA", durationDays: 3m, parentId: feat1.Id);
        var leafB = MakeItem(4, "LeafB", durationDays: 4m, parentId: feat1.Id);
        var epic2 = MakeItem(5, "Epic2", durationDays: 99m);
        var leafC = MakeItem(6, "LeafC", durationDays: 5m, parentId: epic2.Id);
        var leafD = MakeItem(7, "LeafD", durationDays: 2m);
        var leafE = MakeItem(8, "LeafE", durationDays: 1m);

        var deps = new List<WorkItemDependency>
        {
            WorkItemDependency.Create(ProjectId, leafD.Id, epic1.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            WorkItemDependency.Create(ProjectId, epic1.Id, epic2.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            WorkItemDependency.Create(ProjectId, epic2.Id, leafE.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            WorkItemDependency.Create(ProjectId, epic1.Id, leafA.Id, WorkItemDependencyType.Blocks, ActorId, Now),
        };

        var result = CriticalPathCalculator.Compute([epic1, feat1, leafA, leafB, epic2, leafC, leafD, leafE], deps, [], new DateOnly(2026, 12, 1));

        Assert.Equal("computed", result.CpmStatus);
        Assert.True(result.IsCpmReliable);
        Assert.False(result.HasCycle);
        Assert.Equal(3, result.DeduplicatedParentCount); // Epic1, Feature1, Epic2 excluded from leaf effort
        Assert.Equal(5, result.TotalActiveNodes);        // LeafA, LeafB, LeafC, LeafD, LeafE
        Assert.True(result.ProjectedParentDependencyCount >= 5);
        Assert.Equal(12m, result.ProjectMinimumDurationDays); // LeafD(2) -> LeafB(4) -> LeafC(5) -> LeafE(1) = 12d

        var byKey = result.Nodes.ToDictionary(n => n.Key);
        Assert.Equal(0m, byKey["GF-007"].EarliestStartDay); // LeafD
        Assert.Equal(2m, byKey["GF-003"].EarliestStartDay); // LeafA
        Assert.Equal(5m, byKey["GF-003"].EarliestFinishDay);
        Assert.Equal(1m, byKey["GF-003"].TotalFloatDays);   // 1d float relative to LeafB(4d)
        Assert.False(byKey["GF-003"].IsCritical);

        Assert.Equal(2m, byKey["GF-004"].EarliestStartDay); // LeafB (critical)
        Assert.Equal(6m, byKey["GF-004"].EarliestFinishDay);
        Assert.True(byKey["GF-004"].IsCritical);

        Assert.Equal(6m, byKey["GF-006"].EarliestStartDay); // LeafC (critical)
        Assert.Equal(11m, byKey["GF-006"].EarliestFinishDay);
        Assert.True(byKey["GF-006"].IsCritical);

        Assert.Equal(11m, byKey["GF-008"].EarliestStartDay); // LeafE (critical)
        Assert.Equal(12m, byKey["GF-008"].EarliestFinishDay);
        Assert.True(byKey["GF-008"].IsCritical);
    }

    [Fact]
    public void CriticalPathCalculator_ScheduleSemantics_DistinguishesTheoreticalVsRemainingAndSuppressesMissingPredecessorDownstream()
    {
        var anchor = new DateOnly(2026, 12, 1);
        var ms = Milestone.Create(ProjectId, null, "Beta", null, anchor, new DateOnly(2026, 12, 5), ActorId, "[]", null, "[]", 0, Now);

        // Scenario A: Done predecessor (4d) -> Active successor with StartDate constraint (+5d from anchor, 3d)
        // Theoretical plan lower bound: Done(0..4), Next(max(4,5)=5..8) => 8d.
        // Remaining work lower bound: Done(0d remaining) -> Next(3d remaining) => 3d.
        var doneTask = MakeItem(1, "DoneTask", status: WorkItemStatus.Done, durationDays: 4m, milestoneId: ms.Id);
        var constrained = MakeItem(2, "ConstrainedTask", status: WorkItemStatus.InProgress, durationDays: 3m, start: anchor.AddDays(5), milestoneId: ms.Id);
        var unapproved = MakeItem(3, "UnapprovedIdea", status: WorkItemStatus.Backlog, durationDays: 2m, inPlan: false);
        var depsA = new List<WorkItemDependency>
        {
            WorkItemDependency.Create(ProjectId, doneTask.Id, constrained.Id, WorkItemDependencyType.Blocks, ActorId, Now)
        };

        var resA = CriticalPathCalculator.Compute([doneTask, constrained, unapproved], depsA, [ms], anchor);
        Assert.Equal("computed", resA.CpmStatus);
        Assert.Equal("theoretical_plan_lower_bound", resA.ScheduleMode);
        Assert.Equal(8m, resA.ProjectMinimumDurationDays);
        Assert.Equal(3m, resA.RemainingWorkMinimumDurationDays);
        Assert.Equal(1, resA.CompletedNodeCount);
        Assert.Equal(1, resA.UnapprovedBacklogCount);
        var n2 = resA.Nodes.Single(n => n.Key == "GF-002");
        Assert.Equal(5m, n2.EarliestStartDay);
        Assert.Equal(8m, n2.EarliestFinishDay);

        // Scenario B: Predecessor missing duration -> downstream MUST NOT get misleading ES/EF/IsCritical or reliable milestone slip!
        var missingPred = MakeItem(10, "UnknownDuration", durationDays: null, milestoneId: ms.Id);
        var downstream = MakeItem(11, "DownstreamTask", durationDays: 5m, milestoneId: ms.Id);
        var depsB = new List<WorkItemDependency>
        {
            WorkItemDependency.Create(ProjectId, missingPred.Id, downstream.Id, WorkItemDependencyType.Blocks, ActorId, Now)
        };

        var resB = CriticalPathCalculator.Compute([missingPred, downstream], depsB, [ms], anchor);
        Assert.Equal("partial_duration_data", resB.CpmStatus);
        Assert.False(resB.IsCpmReliable);
        Assert.Null(resB.ProjectMinimumDurationDays);
        var downNode = resB.Nodes.Single(n => n.Key == "GF-011");
        Assert.True(downNode.IsMissingPredecessorDuration);
        Assert.Null(downNode.EarliestStartDay);
        Assert.Null(downNode.EarliestFinishDay);
        Assert.False(downNode.IsCritical);
        Assert.False(resB.MilestoneSchedules.Single().IsAtRisk);
    }

    [Fact]
    public void CriticalPathCalculator_Robustness_DeepChainManyPathsCyclePartitionOverflowAndCancellation()
    {
        var anchor = new DateOnly(2026, 12, 1);

        // 1. Deep chain (2,500 nodes) — iterative traversal must not stack-overflow and must compute exact 2,500d.
        const int chainLen = 2500;
        var chainItems = new List<WorkItem>(chainLen);
        var chainDeps = new List<WorkItemDependency>(chainLen - 1);
        for (var i = 1; i <= chainLen; i++)
            chainItems.Add(MakeItem(i, $"Step {i}", durationDays: 1m));
        for (var i = 0; i < chainLen - 1; i++)
            chainDeps.Add(WorkItemDependency.Create(ProjectId, chainItems[i].Id, chainItems[i + 1].Id, WorkItemDependencyType.Blocks, ActorId, Now));

        var chainRes = CriticalPathCalculator.Compute(chainItems, chainDeps, [], anchor);
        Assert.Equal("computed", chainRes.CpmStatus);
        Assert.Equal(2500m, chainRes.ProjectMinimumDurationDays);
        Assert.Single(chainRes.CriticalPaths);
        Assert.Equal(chainLen, chainRes.CriticalPaths[0].Count);

        // 2. Diamond ladder (6 stages x 2 equal branches = 64 critical paths) -> capped at 10 + HasMoreCriticalPaths = true.
        var diamondItems = new List<WorkItem>();
        var diamondDeps = new List<WorkItemDependency>();
        var seq = 1;
        var prevLayer = new List<WorkItem> { MakeItem(seq++, "Start", durationDays: 1m) };
        diamondItems.AddRange(prevLayer);
        for (var stage = 0; stage < 6; stage++)
        {
            var left = MakeItem(seq++, $"S{stage}L", durationDays: 2m);
            var right = MakeItem(seq++, $"S{stage}R", durationDays: 2m);
            var join = MakeItem(seq++, $"S{stage}J", durationDays: 1m);
            diamondItems.AddRange([left, right, join]);
            foreach (var p in prevLayer)
            {
                diamondDeps.Add(WorkItemDependency.Create(ProjectId, p.Id, left.Id, WorkItemDependencyType.Blocks, ActorId, Now));
                diamondDeps.Add(WorkItemDependency.Create(ProjectId, p.Id, right.Id, WorkItemDependencyType.Blocks, ActorId, Now));
            }
            diamondDeps.Add(WorkItemDependency.Create(ProjectId, left.Id, join.Id, WorkItemDependencyType.Blocks, ActorId, Now));
            diamondDeps.Add(WorkItemDependency.Create(ProjectId, right.Id, join.Id, WorkItemDependencyType.Blocks, ActorId, Now));
            prevLayer = [join];
        }

        var diamondRes = CriticalPathCalculator.Compute(diamondItems, diamondDeps, [], anchor);
        Assert.Equal("computed", diamondRes.CpmStatus);
        Assert.Equal(CriticalPathCalculator.DefaultMaxCriticalPaths, diamondRes.CriticalPaths.Count);
        Assert.True(diamondRes.HasMoreCriticalPaths);

        // 3. Cycle member vs downstream separation: A <-> B -> C
        var cycA = MakeItem(1, "CycA", durationDays: 2m);
        var cycB = MakeItem(2, "CycB", durationDays: 2m);
        var downC = MakeItem(3, "DownC", durationDays: 3m);
        var cycDeps = new List<WorkItemDependency>
        {
            WorkItemDependency.Create(ProjectId, cycA.Id, cycB.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            WorkItemDependency.Create(ProjectId, cycB.Id, cycA.Id, WorkItemDependencyType.Blocks, ActorId, Now),
            WorkItemDependency.Create(ProjectId, cycB.Id, downC.Id, WorkItemDependencyType.Blocks, ActorId, Now),
        };
        var cycRes = CriticalPathCalculator.Compute([cycA, cycB, downC], cycDeps, [], anchor);
        Assert.True(cycRes.HasCycle);
        Assert.Equal("cycle_detected", cycRes.CpmStatus);
        Assert.Contains("GF-001", cycRes.CycleWorkItemKeys);
        Assert.Contains("GF-002", cycRes.CycleWorkItemKeys);
        Assert.DoesNotContain("GF-003", cycRes.CycleWorkItemKeys);
        Assert.NotNull(cycRes.CycleImpactedDownstreamKeys);
        Assert.Contains("GF-003", cycRes.CycleImpactedDownstreamKeys!);

        // 4. Huge duration clamping & DateOnly overflow safety
        var huge = MakeItem(1, "Huge", durationDays: 500_000m);
        var hugeRes = CriticalPathCalculator.Compute([huge], [], [], new DateOnly(9990, 1, 1));
        Assert.Equal(CriticalPathCalculator.MaxSupportedDurationDays, hugeRes.ProjectMinimumDurationDays);
        Assert.Equal(DateOnly.MaxValue, hugeRes.ProjectedProjectFinishDate);

        // 5. CancellationToken honored
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => CriticalPathCalculator.Compute([huge], [], [], anchor, cancellationToken: cts.Token));
    }

    [Fact]
    public void AssignmentRecommendationEngine_EnforcesUnitCompatibilityUnestimatedSemanticsAndZeroCapacity()
    {
        var taskId = Guid.NewGuid();
        var alice = Guid.NewGuid(); // points capacity vs hours task -> unit_mismatch (neutral 50, NEVER sums hours+points!)
        var bob = Guid.NewGuid();   // hours capacity, zero effective capacity -> zero (score 0)
        var carol = Guid.NewGuid(); // hours capacity, 40h available

        // Case 1: Task estimated in hours (8h) vs member configured in points (20pt)
        var hoursTask = new AssignmentRecommendationEngine.WorkItemAssignmentContext(
            taskId, "GF-101", 8m, "hours", null, null, [], [], true);
        var members = new List<AssignmentRecommendationEngine.CandidateMemberProfile>
        {
            new(alice, "Alice", "Developer", true, true, true, 20m, "points", 10m, 2, 0, 0, 0, [], "available", 100m, 0, 0),
            new(bob, "Bob", "Developer", true, true, true, 0m, "hours", 0m, 0, 0, 0, 0, [], "unavailable", 0m, 0, 0),
            new(carol, "Carol", "Developer", true, true, true, 40m, "hours", 8m, 1, 0, 0, 0, [], "available", 100m, 0, 0),
        };

        var rec1 = AssignmentRecommendationEngine.Recommend(hoursTask, members, "default_week");
        var aliceRec = rec1.AssigneeRecommendations.Single(x => x.UserId == alice);
        Assert.True(aliceRec.HasUnitMismatch);
        Assert.Equal("unit_mismatch", aliceRec.CapacityState);
        Assert.Equal(50m, aliceRec.CapacityFitScore);
        Assert.Equal(10m, aliceRec.ProjectedEffortAfterAssign); // Unchanged — hours NEVER added to points!
        Assert.Contains(aliceRec.Explanations, e => e.Key == "delivery.recommend.capacityUnitMismatch");

        var bobRec = rec1.AssigneeRecommendations.Single(x => x.UserId == bob);
        Assert.Equal("zero", bobRec.CapacityState);
        Assert.Equal(0m, bobRec.CapacityFitScore);

        var carolRec = rec1.AssigneeRecommendations.Single(x => x.UserId == carol);
        Assert.False(carolRec.HasUnitMismatch);
        Assert.Equal(16m, carolRec.ProjectedEffortAfterAssign); // 8 + 8 = 16h
        Assert.Equal(100m, carolRec.CapacityFitScore);

        // Case 2: Unestimated task MUST NOT silently assume 1 unit!
        var unestimatedTask = new AssignmentRecommendationEngine.WorkItemAssignmentContext(
            taskId, "GF-102", null, "hours", null, null, [], [], true);
        var rec2 = AssignmentRecommendationEngine.Recommend(unestimatedTask, [carolRec is not null ? members[2] : members[0]], "default_week");
        var carolUnest = rec2.AssigneeRecommendations.Single();
        Assert.True(carolUnest.TaskEstimateMissing);
        Assert.Equal(8m, carolUnest.ProjectedEffortAfterAssign); // No synthetic +1!
        Assert.Contains(carolUnest.Explanations, e => e.Key == "delivery.recommend.taskUnestimated");
    }
}
