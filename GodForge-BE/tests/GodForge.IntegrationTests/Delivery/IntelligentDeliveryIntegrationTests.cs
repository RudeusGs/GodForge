using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GodForge.Application.Features.Delivery;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Persistence;
using GodForge.IntegrationTests.Infrastructure;
using GodForge.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace GodForge.IntegrationTests.Delivery;

[Collection(PostgresPersistenceCollection.CollectionName)]
public sealed class IntelligentDeliveryIntegrationTests(PostgresPersistenceFixture fixture, ITestOutputHelper output)
{
    private readonly DateTimeOffset _now = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ActionRequired_NotificationsLifecycle_AndMembershipRevocationIsolation_EndToEnd()
    {
        var seeded = await SeedTeamAsync();
        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = CreateClient(factory, seeded.OwnerId);
        using var devClient = CreateClient(factory, seeded.DeveloperId);
        using var outsiderClient = CreateClient(factory, seeded.OutsiderId);

        // 1. Owner creates a work item assigned to Developer with dueDate = today -> Developer receives structured notification + Action Required!
        var createResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Implement Boss AI",
            type = "task",
            priority = "high",
            workflowMode = "lightweight",
            primaryAssigneeUserId = seeded.DeveloperId,
            estimatedEffort = 5m,
            estimatedDurationDays = 4m,
            dueDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"),
            requiredSkills = new[] { "gdscript", "ai" }
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var createdJson = await createResp.Content.ReadFromJsonAsync<JsonElement>();
        var key = createdJson.GetProperty("data").GetProperty("workItem").GetProperty("key").GetString()!;
        var version = createdJson.GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        // 2. Developer sees localized notification with structured payloadJson & category = work_item.
        var notifList = await devClient.GetFromJsonAsync<JsonElement>("/api/v1/notifications?category=work_item");
        var notifItems = notifList.GetProperty("data").EnumerateArray().ToList();
        Assert.Single(notifItems);
        var notifId = notifItems[0].GetProperty("id").GetString()!;
        Assert.Equal("work_item", notifItems[0].GetProperty("category").GetString());
        Assert.Contains("notifications.events.work_item_assigned.title", notifItems[0].GetProperty("payloadJson").GetString()!);

        // 3. Developer has a live Action Required obligation (due_today).
        var arBefore = await devClient.GetFromJsonAsync<JsonElement>("/api/v1/notifications/action-required");
        Assert.True(arBefore.GetProperty("data").GetProperty("totalCount").GetInt32() >= 1);

        // 4. Marking the notification read & archived MUST NOT clear live Action Required!
        Assert.Equal(HttpStatusCode.NoContent, (await devClient.PostAsync($"/api/v1/notifications/{notifId}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await devClient.PostAsync($"/api/v1/notifications/{notifId}/unread", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await devClient.PostAsync($"/api/v1/notifications/{notifId}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await devClient.PostAsync($"/api/v1/notifications/{notifId}/archive", null)).StatusCode);

        var arAfterRead = await devClient.GetFromJsonAsync<JsonElement>("/api/v1/notifications/action-required");
        Assert.True(arAfterRead.GetProperty("data").GetProperty("totalCount").GetInt32() >= 1);

        // 5. Outsider sees 0 notifications and 0 Action Required for this project.
        var outsiderAr = await outsiderClient.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/action-required?projectId={seeded.ProjectId}");
        Assert.Equal(0, outsiderAr.GetProperty("data").GetProperty("totalCount").GetInt32());

        // 6. Owner creates a second task blocked by first -> test Dependency Graph + CPM + Schedule Impact Preview + Recommendations + Bulk Assign + Risks!
        var createSecond = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Polish Boss Arena",
            type = "task",
            priority = "medium",
            workflowMode = "lightweight",
            estimatedEffort = 3m,
            estimatedDurationDays = 2m
        });
        Assert.Equal(HttpStatusCode.Created, createSecond.StatusCode);
        var key2 = (await createSecond.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("key").GetString()!;
        var version2 = 1;

        var depResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/dependencies", new
        {
            targetWorkItemKey = key2,
            relationType = "blocks"
        });
        Assert.Equal(HttpStatusCode.OK, depResp.StatusCode);

        var graphJson = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/work-items/dependency-graph");
        var graphData = graphJson.GetProperty("data");
        Assert.Equal("computed", graphData.GetProperty("cpmStatus").GetString());
        Assert.Equal(6m, graphData.GetProperty("projectMinimumDurationDays").GetDecimal());

        var simResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/planning/schedule-impact-preview", new
        {
            workItemKey = key,
            delayDays = 3m
        });
        Assert.Equal(HttpStatusCode.OK, simResp.StatusCode);
        var simData = (await simResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.Equal(3m, simData.GetProperty("projectDurationDeltaDays").GetDecimal());

        // Configure member capacity & skills -> check recommendations + workload window + bulk assign!
        var capResp = await ownerClient.PutAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/workload/capacity/{seeded.DeveloperId}", new
        {
            weeklyCapacityEffort = 20m,
            unit = "points",
            skills = new[] { "gdscript", "ai" },
            availabilityStatus = "available",
            availabilityPercent = 100m
        });
        Assert.Equal(HttpStatusCode.OK, capResp.StatusCode);

        var recJson = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/recommendations");
        Assert.True(recJson.GetProperty("data").GetProperty("assigneeRecommendations").GetArrayLength() >= 2);

        // Bulk assign with stale version returns failedCount=1 (optimistic concurrency), fresh version succeeds!
        var bulkStale = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/bulk-assign", new
        {
            items = new[] { new { key = key2, expectedVersion = 999 } },
            primaryAssigneeUserId = seeded.DeveloperId
        });
        Assert.Equal(HttpStatusCode.OK, bulkStale.StatusCode);
        Assert.Equal(1, (await bulkStale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("failedCount").GetInt32());

        // Refresh version2 (dependency creation touched version)
        var detail2 = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/work-items/{key2}");
        version2 = detail2.GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        var bulkOk = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/bulk-assign", new
        {
            items = new[] { new { key = key2, expectedVersion = version2 } },
            primaryAssigneeUserId = seeded.DeveloperId
        });
        Assert.Equal(HttpStatusCode.OK, bulkOk.StatusCode);
        Assert.Equal(1, (await bulkOk.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("succeededCount").GetInt32());

        // Risks endpoint returns prioritized risks cleanly.
        var risksJson = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/risks");
        Assert.True(risksJson.GetProperty("data").GetArrayLength() >= 1);

        // 7. Revoke Developer membership -> notifications & Action Required for that project immediately disappear!
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GodForgeDbContext>();
            var pm = await db.ProjectMembers.FirstAsync(m => m.ProjectId == seeded.ProjectId && m.UserId == seeded.DeveloperId);
            pm.Remove(DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        var devArRevoked = await devClient.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/action-required?projectId={seeded.ProjectId}");
        Assert.Equal(0, devArRevoked.GetProperty("data").GetProperty("totalCount").GetInt32());
        var devNotifsRevoked = await devClient.GetFromJsonAsync<JsonElement>($"/api/v1/notifications?projectId={seeded.ProjectId}&includeArchived=true");
        Assert.Equal(0, devNotifsRevoked.GetProperty("data").GetArrayLength());

        // Suppress unused variable warning for initial version
        Assert.True(version >= 1);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(5000)]
    public async Task PerformanceBenchmark_WorkItemsQueriesAndCpmScaleCleanly(int itemCount)
    {
        var seeded = await SeedTeamAsync();
        await using (var db = fixture.CreateContext())
        {
            var ms = Milestone.Create(seeded.ProjectId, null, $"Release {itemCount}", null, new DateOnly(2026, 12, 1), new DateOnly(2027, 3, 1), seeded.OwnerId, "[]", null, "[]", 0, _now);
            db.Milestones.Add(ms);

            var items = new List<WorkItem>(itemCount);
            for (var i = 1; i <= itemCount; i++)
            {
                var wi = WorkItem.Create(
                    seeded.ProjectId, i, $"BM-{i:D4}", $"Benchmark Task {i}", null,
                    WorkItemType.Task, i % 10 == 0 ? "critical" : "medium",
                    WorkItemWorkflowMode.Lightweight, seeded.OwnerId,
                    i % 2 == 0 ? seeded.DeveloperId : seeded.OwnerId,
                    null, seeded.OwnerId,
                    new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1).AddDays((i % 30) + 1),
                    3m, "points", ms.Id, null, null, "[]", "[]", _now,
                    isInApprovedPlan: true, estimatedDurationDays: (i % 5) + 1);
                items.Add(wi);
            }
            db.WorkItems.AddRange(items);

            // Create a layered sparse blocking DAG (~1.2x edges) without cycles.
            var deps = new List<WorkItemDependency>(itemCount);
            for (var i = 0; i < itemCount - 1; i++)
            {
                if (i % 5 != 4)
                    deps.Add(WorkItemDependency.Create(seeded.ProjectId, items[i].Id, items[i + 1].Id, WorkItemDependencyType.Blocks, seeded.OwnerId, _now));
            }
            db.WorkItemDependencies.AddRange(deps);
            await db.SaveChangesAsync();
        }

        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = CreateClient(factory, seeded.OwnerId);
        using var devClient = CreateClient(factory, seeded.DeveloperId);

        var memBefore = GC.GetTotalMemory(true);

        var swList = Stopwatch.StartNew();
        var listResp = await ownerClient.GetAsync($"/api/v1/projects/{seeded.ProjectId}/work-items?page=1&pageSize=50");
        swList.Stop();
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);

        var swMyWork = Stopwatch.StartNew();
        var myWorkResp = await devClient.GetAsync($"/api/v1/projects/{seeded.ProjectId}/my-work?page=1&pageSize=50");
        swMyWork.Stop();
        Assert.Equal(HttpStatusCode.OK, myWorkResp.StatusCode);
        var myWorkJson = await myWorkResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(itemCount / 2, myWorkJson.GetProperty("data").GetProperty("counts").GetProperty("assignedTotal").GetInt32());

        var swWorkload = Stopwatch.StartNew();
        var wlResp = await ownerClient.GetAsync($"/api/v1/projects/{seeded.ProjectId}/workload");
        swWorkload.Stop();
        Assert.Equal(HttpStatusCode.OK, wlResp.StatusCode);

        var swCpm = Stopwatch.StartNew();
        var cpmResp = await ownerClient.GetAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/dependency-graph");
        swCpm.Stop();
        Assert.Equal(HttpStatusCode.OK, cpmResp.StatusCode);
        var cpmJson = await cpmResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("computed", cpmJson.GetProperty("data").GetProperty("cpmStatus").GetString());
        Assert.Equal(itemCount, cpmJson.GetProperty("data").GetProperty("totalActiveNodes").GetInt32());

        var memAfter = GC.GetTotalMemory(false);
        var memDeltaMb = Math.Round((memAfter - memBefore) / (1024.0 * 1024.0), 2);

        output.WriteLine($"[BENCHMARK {itemCount} items] ListWorkItems={swList.ElapsedMilliseconds}ms, MyWork={swMyWork.ElapsedMilliseconds}ms, Workload={swWorkload.ElapsedMilliseconds}ms, CPM={swCpm.ElapsedMilliseconds}ms, MemDelta={memDeltaMb}MB");

        // Generous upper bounds that catch O(N^2) regressions while remaining stable on dev/CI hardware.
        Assert.True(swList.ElapsedMilliseconds < 5000, $"ListWorkItems({itemCount}) too slow: {swList.ElapsedMilliseconds}ms");
        Assert.True(swMyWork.ElapsedMilliseconds < 5000, $"MyWork({itemCount}) too slow: {swMyWork.ElapsedMilliseconds}ms");
        Assert.True(swCpm.ElapsedMilliseconds < 10000, $"CPM({itemCount}) too slow: {swCpm.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task MyWork_JsonbMentionSearch_FindsOldMentionsBeyond500Comments_And_ModelHasNoPendingChanges()
    {
        // Verify EF Core model matches latest migration cleanly (no drift).
        await using (var db = fixture.CreateContext())
        {
            Assert.False(db.Database.HasPendingModelChanges());
        }

        var seeded = await SeedTeamAsync();
        await using (var db = fixture.CreateContext())
        {
            var thread = ReviewThread.CreateContextual(
                seeded.ProjectId, null, ReviewContextType.WorkItem, Guid.NewGuid().ToString("D"),
                seeded.OwnerId, _now, title: "Mention pagination test");
            db.ReviewThreads.Add(thread);

            // Seed an older comment mentioning Developer, followed by 550 newer unrelated comments.
            var mentionJson = JsonSerializer.Serialize(new[] { seeded.DeveloperId });
            var oldMention = ReviewThreadComment.Create(
                thread.Id, seeded.OwnerId, "Hey @dev please check this!", _now.AddMinutes(-600), mentionedUserIdsJson: mentionJson);
            db.ReviewThreadComments.Add(oldMention);

            for (var i = 1; i <= 550; i++)
            {
                db.ReviewThreadComments.Add(ReviewThreadComment.Create(
                    thread.Id, seeded.OwnerId, $"Noise comment {i}", _now.AddMinutes(-600 + i), mentionedUserIdsJson: "[]"));
            }
            await db.SaveChangesAsync();
        }

        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var devClient = CreateClient(factory, seeded.DeveloperId);

        var myWorkResp = await devClient.GetAsync($"/api/v1/projects/{seeded.ProjectId}/my-work?page=1&pageSize=20");
        Assert.Equal(HttpStatusCode.OK, myWorkResp.StatusCode);
        var json = await myWorkResp.Content.ReadFromJsonAsync<JsonElement>();
        var data = json.GetProperty("data");
        Assert.Equal(1, data.GetProperty("counts").GetProperty("mentionedDiscussionsTotal").GetInt32());
        Assert.Equal(1, data.GetProperty("mentionedDiscussions").GetArrayLength());
    }

    [Fact]
    public async Task CorrectnessRegressions_ModuleFamiliarityScope_UnitMismatch_BulkAssignAuth_AndVerifiedBranchFindings()
    {
        var seeded = await SeedTeamAsync();
        Guid viewerId;
        string targetKey;
        int targetVersion;

        await using (var db = fixture.CreateContext())
        {
            var tag = Guid.NewGuid().ToString("N")[..8];
            var viewer = User.Create($"viewer-{tag}@godforge.test", "Viewer " + tag, "hash", _now);
            viewer.MarkEmailVerified(_now);
            db.Users.Add(viewer);
            db.OrganizationMembers.Add(OrganizationMember.Create(seeded.OrganizationId, viewer.Id, OrganizationRole.OrganizationMember, seeded.OwnerId, _now));
            db.ProjectMembers.Add(ProjectMember.Create(seeded.ProjectId, seeded.OrganizationId, viewer.Id, ProjectRole.Viewer, ProjectMemberSource.Direct, seeded.OwnerId, _now));
            viewerId = viewer.Id;

            // Configure Developer capacity in POINTS (20 pts/week)
            db.ProjectMemberCapacities.Add(ProjectMemberCapacity.Create(
                seeded.ProjectId, seeded.DeveloperId, 20m, "points", seeded.OwnerId, _now, "[\"gdscript\"]", "available", 100m));

            // 1. Accepted work item truly in module "scripts/combat" + 1 linked PR with TWO reviews by Developer (must deduplicate to 1!)
            var combatDone = WorkItem.Create(
                seeded.ProjectId, 1, "CR-001", "Combat Core", null, WorkItemType.Task, "high",
                WorkItemWorkflowMode.Lightweight, seeded.OwnerId, seeded.DeveloperId, null, seeded.OwnerId,
                null, null, 5m, "points", null, null, null, "[]", "[]", _now, isInApprovedPlan: true,
                relatedModuleKeysJson: "[\"scripts/combat\"]");
            combatDone.TransitionTo(WorkItemStatus.InProgress, combatDone.Version, _now);
            combatDone.TransitionTo(WorkItemStatus.AwaitingAcceptance, combatDone.Version, _now);
            combatDone.TransitionTo(WorkItemStatus.Done, combatDone.Version, _now, seeded.OwnerId);

            // 2. Accepted work item in UNRELATED module "scripts/audio" that merely carries label "scripts/combat" -> MUST BE IGNORED!
            var audioDone = WorkItem.Create(
                seeded.ProjectId, 2, "CR-002", "Audio Noise", null, WorkItemType.Task, "low",
                WorkItemWorkflowMode.Lightweight, seeded.OwnerId, seeded.DeveloperId, null, seeded.OwnerId,
                null, null, 3m, "points", null, null, null, "[\"scripts/combat\"]", "[]", _now, isInApprovedPlan: true,
                relatedModuleKeysJson: "[\"scripts/audio\"]");
            audioDone.TransitionTo(WorkItemStatus.InProgress, audioDone.Version, _now);
            audioDone.TransitionTo(WorkItemStatus.AwaitingAcceptance, audioDone.Version, _now);
            audioDone.TransitionTo(WorkItemStatus.Done, audioDone.Version, _now, seeded.OwnerId);

            // 3. Target task estimated in HOURS (unit mismatch against Developer's POINTS capacity) in "scripts/combat"
            var targetTask = WorkItem.Create(
                seeded.ProjectId, 3, "CR-003", "Combat Boss Phase", null, WorkItemType.Task, "high",
                WorkItemWorkflowMode.Lightweight, seeded.OwnerId, null, null, seeded.OwnerId,
                null, null, 6m, "hours", null, null, null, "[]", "[]", _now, isInApprovedPlan: true,
                relatedModuleKeysJson: "[\"scripts/combat\"]");
            targetKey = targetTask.Key;
            targetVersion = targetTask.Version;

            db.WorkItems.AddRange(combatDone, audioDone, targetTask);

            var repo = GitRepository.CreateHosted(seeded.ProjectId, "https://git.local/o/r.git", "ext-1", "main", false, _now);
            db.GitRepositories.Add(repo);

            var prCombat = PullRequestProjection.Create(seeded.ProjectId, repo.Id, 1, 101, "Combat PR", null, PullRequestState.Merged, false, "feature/combat", "main", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee", seeded.OwnerId, "owner", null, PullRequestMergeableState.Mergeable, _now, _now);
            var prAudio = PullRequestProjection.Create(seeded.ProjectId, repo.Id, 2, 102, "Audio PR", null, PullRequestState.Merged, false, "feature/audio", "main", "cccccccccccccccccccccccccccccccccccccccc", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "ffffffffffffffffffffffffffffffffffffffff", seeded.OwnerId, "owner", null, PullRequestMergeableState.Mergeable, _now, _now);
            db.PullRequests.AddRange(prCombat, prAudio);

            db.WorkItemGitLinks.AddRange(
                WorkItemGitLink.Create(seeded.ProjectId, combatDone.Id, repo.Id, WorkItemGitLinkTargetType.PullRequest, "feature/combat", null, prCombat.Id, WorkItemGitLinkMethod.Manual, null, seeded.OwnerId, _now, isDeliveryEvidence: true),
                WorkItemGitLink.Create(seeded.ProjectId, audioDone.Id, repo.Id, WorkItemGitLinkTargetType.PullRequest, "feature/audio", null, prAudio.Id, WorkItemGitLinkMethod.Manual, null, seeded.OwnerId, _now, isDeliveryEvidence: true));

            // Two reviews by Developer on prCombat (must deduplicate to 1) + 1 review on prAudio (unrelated module -> must NOT count!)
            db.PullRequestReviews.AddRange(
                PullRequestReview.Create(prCombat.Id, seeded.ProjectId, seeded.DeveloperId, PullRequestReviewDecision.Comment, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "r1", null, _now),
                PullRequestReview.Create(prCombat.Id, seeded.ProjectId, seeded.DeveloperId, PullRequestReviewDecision.Approve, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "r2", null, _now.AddMinutes(5)),
                PullRequestReview.Create(prAudio.Id, seeded.ProjectId, seeded.DeveloperId, PullRequestReviewDecision.Approve, "cccccccccccccccccccccccccccccccccccccccc", "r3", null, _now));

            // Unverified global critical finding (NO BranchFindingState) MUST NOT be stamped with default branch in /risks!
            var unverifiedFinding = FindingState.Create(seeded.ProjectId, "unverified-global-key", "CYCLIC_DEPENDENCY", "res://scripts/unverified.gd", null, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "critical", _now);
            // Verified branch-scoped critical finding on "feature/combat" MUST appear with branch="feature/combat" and its commit SHA!
            var verifiedFinding = FindingState.Create(seeded.ProjectId, "verified-branch-key", "CYCLIC_DEPENDENCY", "res://scripts/combat/boss.gd", null, "dddddddddddddddddddddddddddddddddddddddd", "critical", _now);
            var branchFinding = BranchFindingState.CreateObserved(seeded.ProjectId, repo.Id, "feature/combat", "verified-branch-key", verifiedFinding.Id, "dddddddddddddddddddddddddddddddddddddddd", false, _now);
            db.FindingStates.AddRange(unverifiedFinding, verifiedFinding);
            db.BranchFindingStates.Add(branchFinding);

            await db.SaveChangesAsync();
        }

        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = CreateClient(factory, seeded.OwnerId);

        // A. Recommendations: verify module familiarity isolation + PR review dedupe + unit mismatch!
        var recJson = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/work-items/{targetKey}/recommendations");
        var assignees = recJson.GetProperty("data").GetProperty("assigneeRecommendations").EnumerateArray().ToList();
        var devRec = assignees.Single(a => a.GetProperty("userId").GetGuid() == seeded.DeveloperId);

        Assert.True(devRec.GetProperty("hasUnitMismatch").GetBoolean());
        Assert.Equal("unit_mismatch", devRec.GetProperty("capacityState").GetString());
        Assert.Equal(50m, devRec.GetProperty("capacityFitScore").GetDecimal());
        var moduleExp = devRec.GetProperty("explanations").EnumerateArray()
            .Single(e => e.GetProperty("key").GetString() == "delivery.recommend.moduleFamiliar");
        Assert.Equal("1", moduleExp.GetProperty("params").GetProperty("accepted").GetString()); // ONLY combatDone, NOT audioDone!
        Assert.Equal("1", moduleExp.GetProperty("params").GetProperty("reviews").GetString());  // Deduplicated prCombat ONLY, NOT prAudio!

        // Viewer MUST NOT appear in eligible assignee or reviewer recommendations.
        Assert.DoesNotContain(assignees, a => a.GetProperty("userId").GetGuid() == viewerId);

        // B. Bulk assign MUST reject Viewer (lacks WorkItemsUpdate permission).
        var bulkViewerResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/bulk-assign", new
        {
            items = new[] { new { key = targetKey, expectedVersion = targetVersion } },
            primaryAssigneeUserId = viewerId
        });
        Assert.Equal(HttpStatusCode.BadRequest, bulkViewerResp.StatusCode);

        // C. Project Risks MUST include verified BranchFindingState with exact branch & commit, and NEVER fabricate default branch for unverified global finding!
        var risksJson = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/risks");
        var findingRisks = risksJson.GetProperty("data").EnumerateArray()
            .Where(r => r.GetProperty("category").GetString() == "critical_technical_finding")
            .ToList();
        Assert.Single(findingRisks);
        var onlyFindingRisk = findingRisks[0];
        Assert.Equal("feature/combat", onlyFindingRisk.GetProperty("target").GetProperty("branchName").GetString());
        Assert.Equal("dddddddddddddddddddddddddddddddddddddddd", onlyFindingRisk.GetProperty("target").GetProperty("commitSha").GetString());
    }

    private sealed record SeededTeam(Guid OrganizationId, Guid ProjectId, Guid OwnerId, Guid DeveloperId, Guid OutsiderId);

    private async Task<SeededTeam> SeedTeamAsync()
    {
        await using var db = fixture.CreateContext();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var owner = User.Create($"owner-{tag}@godforge.test", "Owner " + tag, "hash", _now);
        owner.MarkEmailVerified(_now);
        var dev = User.Create($"dev-{tag}@godforge.test", "Dev " + tag, "hash", _now);
        dev.MarkEmailVerified(_now);
        var outsider = User.Create($"out-{tag}@godforge.test", "Outsider " + tag, "hash", _now);
        outsider.MarkEmailVerified(_now);
        db.Users.AddRange(owner, dev, outsider);

        var org = Organization.Create("Org " + tag, "org-" + tag, owner.Id, _now);
        db.Organizations.Add(org);
        db.OrganizationMembers.AddRange(
            OrganizationMember.CreateOwner(org.Id, owner.Id, _now),
            OrganizationMember.Create(org.Id, dev.Id, OrganizationRole.OrganizationMember, owner.Id, _now));

        var project = Project.Create(org.Id, "Game " + tag, "game-" + tag, "Godot 4.3", "4.4", ProjectVisibility.Private, owner.Id, _now);
        db.Projects.Add(project);
        db.ProjectMembers.AddRange(
            ProjectMember.Create(project.Id, org.Id, owner.Id, ProjectRole.ProjectOwner, ProjectMemberSource.Direct, owner.Id, _now),
            ProjectMember.Create(project.Id, org.Id, dev.Id, ProjectRole.Developer, ProjectMemberSource.Direct, owner.Id, _now));

        await db.SaveChangesAsync();
        return new(org.Id, project.Id, owner.Id, dev.Id, outsider.Id);
    }

    private static HttpClient CreateClient(PostgresWebApplicationFactory factory, Guid userId)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId.ToString());
        return client;
    }
}
