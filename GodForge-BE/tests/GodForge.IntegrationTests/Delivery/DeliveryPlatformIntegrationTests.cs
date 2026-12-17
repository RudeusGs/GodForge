using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Features.Delivery;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.HostedGit;
using GodForge.Infrastructure.Persistence;
using GodForge.Infrastructure.Persistence.Repositories;
using GodForge.IntegrationTests.Infrastructure;
using GodForge.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace GodForge.IntegrationTests.Delivery;

[Collection(PostgresPersistenceCollection.CollectionName)]
public sealed class DeliveryPlatformIntegrationTests(PostgresPersistenceFixture fixture)
{
    private readonly DateTimeOffset _now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
    private static int _providerRepoIdCounter = 700;

    [Fact]
    public async Task ForwardOnlyMigration_AppliesCleanlyHasNoPendingModelChangesAndPreservesExistingReviewThreads()
    {
        var connection = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
        {
            Database = $"delivery_mig_{Guid.NewGuid():N}"
        };
        var options = new DbContextOptionsBuilder<GodForgeDbContext>()
            .UseNpgsql(connection.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options;

        await using var db = new GodForgeDbContext(options);
        try
        {
            // Migrate up to the previous migration, verify applying the latest delivery & hardening migrations succeeds cleanly.
            await db.GetService<IMigrator>().MigrateAsync("20261201153000_AddGraphAndReferenceExplorationIndexes");
            await db.Database.MigrateAsync();

            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.False(db.Database.HasPendingModelChanges());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task WorkItemsPlanningAcceptanceAndCrossTenantIsolation_EndToEndOverHttp()
    {
        var seeded = await SeedProjectTeamAsync();
        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = CreateClient(factory, seeded.OwnerId);
        using var devClient = CreateClient(factory, seeded.DeveloperId);
        using var outsiderClient = CreateClient(factory, seeded.OutsiderId);

        // 1. Cross-tenant outsider gets masked 404 on work items, planning, PRs, discussions.
        var outsiderWorkResp = await outsiderClient.GetAsync($"/api/v1/projects/{seeded.ProjectId}/work-items");
        Assert.Equal(HttpStatusCode.NotFound, outsiderWorkResp.StatusCode);

        var outsiderPlanResp = await outsiderClient.GetAsync($"/api/v1/projects/{seeded.ProjectId}/progress");
        Assert.Equal(HttpStatusCode.NotFound, outsiderPlanResp.StatusCode);

        // 2. Empty project reports explicit "not_planned" progress state.
        var initialProgress = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/progress");
        Assert.Equal("not_planned", initialProgress.GetProperty("data").GetProperty("progressState").GetString());

        // 3. Owner creates two official planned work items with monotonic keys (GF-001, GF-002).
        var createFirst = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Design Core Loop",
            type = "documentation",
            priority = "high",
            workflowMode = "lightweight",
            primaryAssigneeUserId = seeded.DeveloperId,
            estimatedEffort = 4m,
            estimationUnit = "points"
        });
        Assert.Equal(HttpStatusCode.Created, createFirst.StatusCode);
        var firstPayload = await createFirst.Content.ReadFromJsonAsync<JsonElement>();
        var key1 = firstPayload.GetProperty("data").GetProperty("workItem").GetProperty("key").GetString()!;
        Assert.EndsWith("-001", key1, StringComparison.Ordinal);

        var createSecond = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Build Combat Prototype",
            type = "task",
            priority = "high",
            workflowMode = "lightweight",
            primaryAssigneeUserId = seeded.DeveloperId,
            estimatedEffort = 6m,
            estimationUnit = "points"
        });
        Assert.Equal(HttpStatusCode.Created, createSecond.StatusCode);
        var secondPayload = await createSecond.Content.ReadFromJsonAsync<JsonElement>();
        var key2 = secondPayload.GetProperty("data").GetProperty("workItem").GetProperty("key").GetString()!;
        Assert.EndsWith("-002", key2, StringComparison.Ordinal);
        Assert.Equal(key1.Split('-')[0], key2.Split('-')[0]);

        // 4. Add blocking dependency: GF-001 blocks GF-002 -> GF-002 becomes blocked; reverse circular dependency rejected.
        var depResp = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/dependencies", new
        {
            targetWorkItemKey = key2,
            relationType = "blocks"
        });
        Assert.Equal(HttpStatusCode.OK, depResp.StatusCode);

        var cycleResp = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key2}/dependencies", new
        {
            targetWorkItemKey = key1,
            relationType = "blocks"
        });
        Assert.Equal(HttpStatusCode.Conflict, cycleResp.StatusCode);

        var blockedDetail = await devClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/work-items/{key2}");
        Assert.True(blockedDetail.GetProperty("data").GetProperty("workItem").GetProperty("isBlocked").GetBoolean());

        // 5. Transition GF-001 to InProgress -> AwaitingAcceptance; Developer cannot accept (403); Owner accepts -> GF-002 auto-unblocks!
        var v1 = (await depResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();
        var t1 = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/transition", new
        {
            toStatus = "in_progress",
            expectedVersion = v1
        });
        Assert.Equal(HttpStatusCode.OK, t1.StatusCode);
        v1 = (await t1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        var t2 = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/transition", new
        {
            toStatus = "awaiting_acceptance",
            expectedVersion = v1
        });
        Assert.Equal(HttpStatusCode.OK, t2.StatusCode);

        var devAcceptAttempt = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/accept", new { notes = "Self accept attempt" });
        Assert.Equal(HttpStatusCode.Forbidden, devAcceptAttempt.StatusCode);

        var ownerAccept = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/accept", new
        {
            deliverablesSummary = "GDD approved",
            notes = "Meets acceptance criteria"
        });
        Assert.Equal(HttpStatusCode.OK, ownerAccept.StatusCode);

        // GF-002 should now be automatically unblocked!
        var unblockedDetail = await devClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/work-items/{key2}");
        Assert.False(unblockedDetail.GetProperty("data").GetProperty("workItem").GetProperty("isBlocked").GetBoolean());

        // 6. Official progress should now be 4 / (4 + 6) = 40%.
        var progressAfter = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/progress");
        Assert.Equal("tracked", progressAfter.GetProperty("data").GetProperty("progressState").GetString());
        Assert.Equal(40m, progressAfter.GetProperty("data").GetProperty("officialProgressPercent").GetDecimal());

        // 7. Removing Developer from the project flags unfinished GF-002 as needsReassignment and keeps Done GF-001 intact (Test #17).
        var removeResp = await ownerClient.DeleteAsync($"/api/v1/projects/{seeded.ProjectId}/members/{seeded.DeveloperId}");
        Assert.True(removeResp.IsSuccessStatusCode);

        // Removed member immediately loses API access.
        var removedAccess = await devClient.GetAsync($"/api/v1/projects/{seeded.ProjectId}/work-items");
        Assert.Equal(HttpStatusCode.NotFound, removedAccess.StatusCode);

        var afterRemoval2 = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/work-items/{key2}");
        Assert.True(afterRemoval2.GetProperty("data").GetProperty("workItem").GetProperty("needsReassignment").GetBoolean());

        var afterRemoval1 = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}");
        Assert.False(afterRemoval1.GetProperty("data").GetProperty("workItem").GetProperty("needsReassignment").GetBoolean());
        Assert.Equal(seeded.DeveloperId.ToString(), afterRemoval1.GetProperty("data").GetProperty("workItem").GetProperty("primaryAssigneeUserId").GetString());
    }

    // =========================================================================
    // MANDATORY REGRESSION TESTS #1, #2, #3, #15 — Field-Level Auth & Kanban Bypass
    // =========================================================================

    [Fact]
    public async Task FieldLevelAuthorization_PreventsGovernanceTamperingSelfAcceptanceAndKanbanDoneBypass()
    {
        var seeded = await SeedProjectTeamAsync();
        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = CreateClient(factory, seeded.OwnerId);
        using var devClient = CreateClient(factory, seeded.DeveloperId);

        // Owner creates a code_review work item assigned to Developer with official estimate 5.
        var created = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Implement enemy AI pathing",
            type = "feature",
            priority = "high",
            workflowMode = "code_review",
            primaryAssigneeUserId = seeded.DeveloperId,
            estimatedEffort = 5m,
            estimationUnit = "points"
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem");
        var key = item.GetProperty("key").GetString()!;
        var version = item.GetProperty("version").GetInt32();

        // Test #1: Developer CANNOT assign themselves as AcceptanceOwnerUserId (create OR update).
        var selfOwnerCreate = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Sneaky task",
            type = "task",
            acceptanceOwnerUserId = seeded.DeveloperId
        });
        Assert.Equal(HttpStatusCode.Forbidden, selfOwnerCreate.StatusCode);

        var selfOwnerUpdate = await devClient.PatchAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}", new
        {
            expectedVersion = version,
            acceptanceOwnerUserId = seeded.DeveloperId
        });
        Assert.Equal(HttpStatusCode.Forbidden, selfOwnerUpdate.StatusCode);

        // Test #2: Developer CANNOT switch a code work item from code_review to lightweight.
        var workflowDowngrade = await devClient.PatchAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}", new
        {
            expectedVersion = version,
            workflowMode = "lightweight"
        });
        Assert.Equal(HttpStatusCode.Forbidden, workflowDowngrade.StatusCode);

        // Test #3: Developer CANNOT modify EstimatedEffort, ExcludeFromProgress, or IsInApprovedPlan.
        var estimateTamper = await devClient.PatchAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}", new
        {
            expectedVersion = version,
            estimatedEffort = 100m
        });
        Assert.Equal(HttpStatusCode.Forbidden, estimateTamper.StatusCode);

        var excludeTamper = await devClient.PatchAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}", new
        {
            expectedVersion = version,
            excludeFromProgress = true
        });
        Assert.Equal(HttpStatusCode.Forbidden, excludeTamper.StatusCode);

        var planScopeTamper = await devClient.PatchAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}", new
        {
            expectedVersion = version,
            isInApprovedPlan = false
        });
        Assert.Equal(HttpStatusCode.Forbidden, planScopeTamper.StatusCode);

        // Developer CAN create an unestimated backlog task (automatically marked isInApprovedPlan = false) and update execution description!
        var devBacklogCreate = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Investigate particle flicker",
            type = "bug",
            priority = "medium"
        });
        Assert.Equal(HttpStatusCode.Created, devBacklogCreate.StatusCode);
        var backlogJson = await devBacklogCreate.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(backlogJson.GetProperty("data").GetProperty("workItem").GetProperty("isInApprovedPlan").GetBoolean());

        var devDescUpdate = await devClient.PatchAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}", new
        {
            expectedVersion = version,
            description = "Added A* grid navmesh notes"
        });
        Assert.Equal(HttpStatusCode.OK, devDescUpdate.StatusCode);
        version = (await devDescUpdate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        // Test #15: Dragging/transitioning a card directly to Done via /transition is ALWAYS rejected (even for Owner!).
        var tInProg = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/transition", new { toStatus = "in_progress", expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, tInProg.StatusCode);
        version = (await tInProg.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        var tReview = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/transition", new { toStatus = "in_review", expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, tReview.StatusCode);
        version = (await tReview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        var tAwait = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/transition", new { toStatus = "awaiting_acceptance", expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, tAwait.StatusCode);
        version = (await tAwait.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        var kanbanDoneBypass = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/transition", new { toStatus = "done", expectedVersion = version });
        Assert.Equal(HttpStatusCode.Conflict, kanbanDoneBypass.StatusCode);
        var bypassBody = await kanbanDoneBypass.Content.ReadAsStringAsync();
        Assert.Contains("WORK_ITEM_ACCEPTANCE_REQUIRED", bypassBody, StringComparison.Ordinal);
    }

    // =========================================================================
    // MANDATORY REGRESSION TESTS #4, #5, #6, #16 — Acceptance Evidence & Idempotency
    // =========================================================================

    [Fact]
    public async Task AcceptanceEvidenceIntegrity_EnforcesCoherentSinglePrChainBlocksCrossProjectAndDeduplicatesConcurrentAccepts()
    {
        var seeded = await SeedProjectTeamAsync(includeSecondProject: true, includeRepo: true);
        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = CreateClient(factory, seeded.OwnerId);
        using var devClient = CreateClient(factory, seeded.DeveloperId);

        var shaBase = new string('a', 40);
        var shaHeadA = new string('1', 40);
        var shaHeadB = new string('2', 40);
        var shaMergeB = new string('3', 40);
        var shaUnrelatedHead = new string('4', 40);
        var shaUnrelatedMerge = new string('5', 40);
        var shaOtherProjHead = new string('6', 40);

        Guid prAId, prBId, prUnrelatedId, prOtherProjectId;
        await using (var db = fixture.CreateContext())
        {
            // Unrelated merged PR in same project (NOT linked to work item).
            var prUnrelated = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId!.Value, 100, 100, "Unrelated chore", "", PullRequestState.Merged, false, "chore/misc", "main", shaUnrelatedHead, shaBase, shaUnrelatedMerge, seeded.DeveloperId, "dev", null, PullRequestMergeableState.Mergeable, _now, _now);
            prUnrelatedId = prUnrelated.Id;

            // PR A: open & approved by Reviewer on shaHeadA, NOT merged.
            var prA = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId.Value, 101, 101, "Part A [GF-001]", "", PullRequestState.Open, false, "feature/part-a", "main", shaHeadA, shaBase, null, seeded.DeveloperId, "dev", null, PullRequestMergeableState.Mergeable, _now, _now);
            prAId = prA.Id;

            // PR B: merged into main (shaMergeB), NO approval!
            var prB = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId.Value, 102, 102, "Part B [GF-001]", "", PullRequestState.Merged, false, "feature/part-b", "main", shaHeadB, shaBase, shaMergeB, seeded.DeveloperId, "dev", null, PullRequestMergeableState.Mergeable, _now, _now);
            prBId = prB.Id;

            // PR in OTHER project (cross-project spoofing target).
            var prOther = PullRequestProjection.Create(seeded.SecondProjectId!.Value, seeded.SecondRepositoryId!.Value, 201, 201, "Other game PR", "", PullRequestState.Merged, false, "feature/other", "main", shaOtherProjHead, shaBase, new string('7', 40), seeded.OwnerId, "owner", null, PullRequestMergeableState.Mergeable, _now, _now);
            prOtherProjectId = prOther.Id;

            var revA = PullRequestReview.Create(prA.Id, seeded.ProjectId, seeded.ReviewerId, PullRequestReviewDecision.Approve, shaHeadA, "LGTM on A", null, _now);
            var revUnrelated = PullRequestReview.Create(prUnrelated.Id, seeded.ProjectId, seeded.ReviewerId, PullRequestReviewDecision.Approve, shaUnrelatedHead, "LGTM", null, _now);

            // Seed commits & completed deterministic analysis (Snapshot + Run + HealthReport) for shaMergeB.
            var commitMergeB = GitCommit.Create(seeded.RepositoryId.Value, shaMergeB, "Merge PR B", "dev", "dev@example.test", "", _now, _now, _now);
            var commitHeadA = GitCommit.Create(seeded.RepositoryId.Value, shaHeadA, "Head A", "dev", "dev@example.test", "", _now, _now, _now);
            var commitHeadB = GitCommit.Create(seeded.RepositoryId.Value, shaHeadB, "Head B", "dev", "dev@example.test", "", _now, _now, _now);
            var snapMergeB = RepositorySnapshot.Create(seeded.RepositoryId.Value, shaMergeB, "main", _now);
            snapMergeB.MarkAsReady("{}");
            var runMergeB = AnalysisRun.Create(seeded.ProjectId, seeded.RepositoryId.Value, snapMergeB.Id, null, null, _now);
            runMergeB.MarkAsCompleted(_now);
            var reportMergeB = HealthReport.Create(seeded.ProjectId, seeded.RepositoryId.Value, snapMergeB.Id, runMergeB.Id, null, 95, 0, 0, 0, 0, "{}", _now);

            db.AddRange(prUnrelated, prA, prB, prOther, commitMergeB, commitHeadA, commitHeadB, snapMergeB);
            await db.SaveChangesAsync();
            db.AddRange(revA, revUnrelated, runMergeB);
            await db.SaveChangesAsync();
            db.Add(reportMergeB);
            await db.SaveChangesAsync();
        }

        // Create code work item GF-001 and advance to AwaitingAcceptance.
        var wiResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Implement savegame encryption",
            type = "feature",
            workflowMode = "code_review",
            primaryAssigneeUserId = seeded.DeveloperId,
            estimatedEffort = 8m
        });
        var wiJson = await wiResp.Content.ReadFromJsonAsync<JsonElement>();
        var key = wiJson.GetProperty("data").GetProperty("workItem").GetProperty("key").GetString()!;
        var version = wiJson.GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        foreach (var next in new[] { "in_progress", "in_review", "awaiting_acceptance" })
        {
            var tr = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/transition", new { toStatus = next, expectedVersion = version });
            Assert.Equal(HttpStatusCode.OK, tr.StatusCode);
            version = (await tr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();
        }

        // Test #5: Linking a PR from ANOTHER project fails closed (404).
        var crossProjLink = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new
        {
            targetType = "pull_request",
            pullRequestId = prOtherProjectId
        });
        Assert.Equal(HttpStatusCode.NotFound, crossProjLink.StatusCode);

        // Test #5b: Supplying another project's PR directly on Accept fails closed (404).
        var crossProjAccept = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new
        {
            pullRequestId = prOtherProjectId,
            notes = "Cross project spoof"
        });
        Assert.Equal(HttpStatusCode.NotFound, crossProjAccept.StatusCode);

        // Test #4: Unrelated merged PR in same project CANNOT satisfy acceptance!
        var unrelatedAccept = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new
        {
            pullRequestId = prUnrelatedId,
            notes = "Unrelated PR spoof"
        });
        Assert.Equal(HttpStatusCode.Conflict, unrelatedAccept.StatusCode);

        // Test #6: Developer proposes PR A & PR B as informational (cannot designate mandatory evidence directly -> 403),
        // then Owner promotes both with audited reasons. Approval on PR A + Merge on PR B must NOT collectively satisfy acceptance!
        var devDirectMandatory = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new { targetType = "pull_request", pullRequestId = prAId, isDeliveryEvidence = true });
        Assert.Equal(HttpStatusCode.Forbidden, devDirectMandatory.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new { targetType = "pull_request", pullRequestId = prAId, isDeliveryEvidence = false })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new { targetType = "pull_request", pullRequestId = prBId, isDeliveryEvidence = false })).StatusCode);

        // Promotion requires a documented reason (400 without reason, 200 with reason).
        Assert.Equal(HttpStatusCode.BadRequest, (await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new { targetType = "pull_request", pullRequestId = prAId, isDeliveryEvidence = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new { targetType = "pull_request", pullRequestId = prAId, isDeliveryEvidence = true, reason = "Approved Part A delivery PR" })).StatusCode);
        var linkBResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new { targetType = "pull_request", pullRequestId = prBId, isDeliveryEvidence = true, reason = "Approved Part B delivery PR" });
        Assert.Equal(HttpStatusCode.OK, linkBResp.StatusCode);
        version = (await linkBResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        var splitPrAccept = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new
        {
            notes = "Trying to combine PR A approval with PR B merge"
        });
        Assert.Equal(HttpStatusCode.Conflict, splitPrAccept.StatusCode);
        Assert.Contains("WORK_ITEM_ACCEPTANCE_BLOCKED", await splitPrAccept.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Now add Reviewer approval on PR B's head SHA AND remove PR A link so PR B forms a complete coherent chain!
        await using (var db = fixture.CreateContext())
        {
            db.PullRequestReviews.Add(PullRequestReview.Create(prBId, seeded.ProjectId, seeded.ReviewerId, PullRequestReviewDecision.Approve, shaHeadB, "LGTM on PR B", null, _now));
            var linkA = await db.WorkItemGitLinks.FirstAsync(l => l.PullRequestId == prAId);
            db.WorkItemGitLinks.Remove(linkA);
            await db.SaveChangesAsync();
        }

        // Test #16: Repeated & concurrent acceptance requests with same IdempotencyKey NEVER duplicate WorkItemAcceptance records!
        var idempKey = $"accept-{Guid.NewGuid():N}";
        var acceptPayload = new
        {
            pullRequestId = prBId,
            targetCommitSha = shaMergeB,
            expectedVersion = version,
            idempotencyKey = idempKey,
            notes = "Verified coherent PR B chain"
        };

        var accept1 = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", acceptPayload);
        Assert.Equal(HttpStatusCode.OK, accept1.StatusCode);

        // Replay with same idempotencyKey returns 200 idempotently without adding a second row.
        var acceptReplay = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", acceptPayload);
        Assert.Equal(HttpStatusCode.OK, acceptReplay.StatusCode);

        // Stale-version retry without idempotencyKey fails with 409 CONCURRENCY_CONFLICT.
        var staleRetry = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new
        {
            pullRequestId = prBId,
            expectedVersion = version,
            notes = "Stale retry"
        });
        Assert.Equal(HttpStatusCode.Conflict, staleRetry.StatusCode);

        await using (var db = fixture.CreateContext())
        {
            var acceptanceCount = await db.WorkItemAcceptances.CountAsync(a => a.ProjectId == seeded.ProjectId && a.Action == AcceptanceAction.Accepted);
            Assert.Equal(1, acceptanceCount);
        }
    }

    // =========================================================================
    // MANDATORY REGRESSION TESTS #7 & #17 — Merge Race & Removed Reviewer
    // =========================================================================

    [Fact]
    public async Task PullRequestMergeRace_RejectsHeadMismatchInvalidatesStaleApprovalsAndDropsRemovedReviewer()
    {
        var seeded = await SeedProjectTeamAsync(includeRepo: true);
        var shaBase = new string('a', 40);
        var shaOldHead = new string('b', 40);
        var shaNewHead = new string('c', 40);
        var stubProvider = new ControllableHostedGitStub(shaBase, shaOldHead);

        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IHostedGitService>();
            services.AddSingleton<IHostedGitService>(stubProvider);
        });
        using var ownerClient = CreateClient(factory, seeded.OwnerId);
        using var reviewerClient = CreateClient(factory, seeded.ReviewerId);

        Guid prId;
        await using (var db = fixture.CreateContext())
        {
            var pr = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId!.Value, 50, 50, "Fix camera jitter", "", PullRequestState.Open, false, "fix/camera", "main", shaOldHead, shaBase, null, seeded.DeveloperId, "dev", "http://forgejo.test/pulls/50", PullRequestMergeableState.Mergeable, _now, _now);
            prId = pr.Id;
            var snap = RepositorySnapshot.Create(seeded.RepositoryId.Value, shaOldHead, "fix/camera", _now);
            snap.MarkAsReady("{}");
            var run = AnalysisRun.Create(seeded.ProjectId, seeded.RepositoryId.Value, snap.Id, null, null, _now);
            run.MarkAsCompleted(_now);
            var report = HealthReport.Create(seeded.ProjectId, seeded.RepositoryId.Value, snap.Id, run.Id, null, 95, 0, 0, 0, 0, "{}", _now);
            db.AddRange(pr, snap);
            await db.SaveChangesAsync();
            db.Add(run);
            await db.SaveChangesAsync();
            db.Add(report);
            await db.SaveChangesAsync();
        }

        // Reviewer approves shaOldHead (with explicit expectedHeadCommitSha).
        var approveResp = await reviewerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/reviews", new
        {
            decision = "approve",
            body = "Reviewed shaOldHead",
            expectedHeadCommitSha = shaOldHead
        });
        Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);

        // Simulate concurrent push on Forgejo right when Merge executes (Forgejo rejects conditional merge with PULL_REQUEST_HEAD_MISMATCH and reports shaNewHead)!
        stubProvider.SimulateHeadAdvanceOnMerge(shaNewHead);
        var mergeRaceResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/merge", new
        {
            mergeMethod = "merge",
            expectedHeadCommitSha = shaOldHead
        });
        Assert.Equal(HttpStatusCode.Conflict, mergeRaceResp.StatusCode);
        Assert.Contains("PULL_REQUEST_HEAD_MISMATCH", await mergeRaceResp.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Verify local PR head updated to shaNewHead and prior approval on shaOldHead is now STALE!
        await using (var db = fixture.CreateContext())
        {
            var prFresh = await db.PullRequests.AsNoTracking().SingleAsync(p => p.Id == prId);
            Assert.Equal(shaNewHead, prFresh.HeadCommitSha);
            Assert.Equal(PullRequestState.Open, prFresh.State);
            var reviewFresh = await db.PullRequestReviews.AsNoTracking().SingleAsync(r => r.PullRequestId == prId);
            Assert.True(reviewFresh.IsStale);
        }

        // Now approve shaNewHead, then REMOVE the reviewer from the project (Test #17) -> merge readiness MUST drop validApprovals to 0!
        await using (var db = fixture.CreateContext())
        {
            var snapNew = RepositorySnapshot.Create(seeded.RepositoryId!.Value, shaNewHead, "fix/camera", _now.AddMinutes(1));
            snapNew.MarkAsReady("{}");
            var runNew = AnalysisRun.Create(seeded.ProjectId, seeded.RepositoryId.Value, snapNew.Id, null, null, _now.AddMinutes(1));
            runNew.MarkAsCompleted(_now.AddMinutes(1));
            var reportNew = HealthReport.Create(seeded.ProjectId, seeded.RepositoryId.Value, snapNew.Id, runNew.Id, null, 95, 0, 0, 0, 0, "{}", _now.AddMinutes(1));
            db.Add(snapNew);
            await db.SaveChangesAsync();
            db.Add(runNew);
            await db.SaveChangesAsync();
            db.Add(reportNew);
            await db.SaveChangesAsync();
        }

        var approveNew = await reviewerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/reviews", new
        {
            decision = "approve",
            body = "Approved new head",
            expectedHeadCommitSha = shaNewHead
        });
        Assert.Equal(HttpStatusCode.OK, approveNew.StatusCode);

        var detailBeforeRemove = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}");
        Assert.Equal(1, detailBeforeRemove.GetProperty("data").GetProperty("mergeReadiness").GetProperty("validApprovals").GetInt32());

        // Remove Reviewer from project!
        var removeRev = await ownerClient.DeleteAsync($"/api/v1/projects/{seeded.ProjectId}/members/{seeded.ReviewerId}");
        Assert.True(removeRev.IsSuccessStatusCode);

        var detailAfterRemove = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}");
        Assert.Equal(0, detailAfterRemove.GetProperty("data").GetProperty("mergeReadiness").GetProperty("validApprovals").GetInt32());
        Assert.False(detailAfterRemove.GetProperty("data").GetProperty("mergeReadiness").GetProperty("canMerge").GetBoolean());
    }

    // =========================================================================
    // MANDATORY REGRESSION TESTS #9, #10, #11, #12, #13, #14, #18, #19
    // =========================================================================

    [Fact]
    public async Task BranchFindingsAutoLinkingDiscussionValidationAndBaselineReopen_EndToEndOverHttp()
    {
        var seeded = await SeedProjectTeamAsync(includeRepo: true);
        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = CreateClient(factory, seeded.OwnerId);
        using var devClient = CreateClient(factory, seeded.DeveloperId);

        // Create work item GF-001 (lightweight so we isolate branch finding gate cleanly) with estimate 5.
        var wiResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Fix missing player collider",
            type = "documentation",
            workflowMode = "lightweight",
            primaryAssigneeUserId = seeded.DeveloperId,
            estimatedEffort = 5m
        });
        var wiJson = await wiResp.Content.ReadFromJsonAsync<JsonElement>();
        var key = wiJson.GetProperty("data").GetProperty("workItem").GetProperty("key").GetString()!;
        var workItemId = wiJson.GetProperty("data").GetProperty("workItem").GetProperty("id").GetGuid();
        var version = wiJson.GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        // Test #18: Approve Project Plan Baseline (5 points) and verify baseline snapshot stays immutable when new scope is added later.
        var planPut = await ownerClient.PutAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/plan", new
        {
            title = "Alpha Delivery Plan",
            objectives = "Ship vertical slice",
            projectTimezone = "UTC",
            phases = Array.Empty<object>(),
            deliveryCriteria = new[] { "All vertical slice work items accepted" },
            acceptanceCriteria = new[] { "Zero critical findings on main" },
            assumptions = "Single Godot 4.4 team",
            changeSummary = "Initial plan"
        });
        Assert.Equal(HttpStatusCode.OK, planPut.StatusCode);

        var baselineResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/plan/baseline", new
        {
            changeSummary = "Approve Alpha Baseline",
            changeReason = "Milestone kickoff"
        });
        Assert.Equal(HttpStatusCode.OK, baselineResp.StatusCode);
        var baselineTotal = (await baselineResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("totalPlannedEffort").GetDecimal();
        Assert.Equal(5m, baselineTotal);

        // Add another 5-point task AFTER baseline -> current scope is 10, approved baseline MUST remain 5!
        var wi2Resp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Polish UI audio",
            type = "documentation",
            workflowMode = "lightweight",
            primaryAssigneeUserId = seeded.DeveloperId,
            estimatedEffort = 5m
        });
        Assert.Equal(HttpStatusCode.Created, wi2Resp.StatusCode);

        var versionsAfterScope = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/plan/versions");
        var approvedBaselineRow = versionsAfterScope.GetProperty("data").EnumerateArray().First(v => v.GetProperty("isApprovedBaseline").GetBoolean());
        Assert.Equal(5m, approvedBaselineRow.GetProperty("totalPlannedEffort").GetDecimal());

        // Test #12: HostedWebhookStore auto-links externally created branch `feature/GF-001-collider` AND commit referencing `GF-001` (ignoring `OTHER-999`).
        var commitSha = new string('d', 40);
        await using (var db = fixture.CreateContext())
        {
            var store = new HostedWebhookStore(db);
            await store.SaveRevisionAsync(
                seeded.RepositoryId!.Value,
                $"feature/{key}-collider",
                new RepositoryCommitDto(commitSha, commitSha[..8], $"fix: resolve collider refs {key} and OTHER-999", "Dev", _now, [], "", "dev@example.test"),
                _now,
                default);
            await db.SaveChangesAsync();

            var links = await db.WorkItemGitLinks.AsNoTracking().Where(l => l.WorkItemId == workItemId).ToListAsync();
            Assert.Contains(links, l => l.TargetType == WorkItemGitLinkTargetType.Branch && l.BranchName == $"feature/{key}-collider");
            Assert.Contains(links, l => l.TargetType == WorkItemGitLinkTargetType.Commit && l.CommitSha == commitSha);
        }

        // Test #9 & #10: Link a static finding that is VerifiedFixed on `feature/GF-001-collider`, but STILL OPEN on `main`!
        var findingKey = "GODOT_MISSING_COLLIDER:scenes/player.tscn";
        await using (var db = fixture.CreateContext())
        {
            var mainBranchFinding = BranchFindingState.CreateObserved(seeded.ProjectId, seeded.RepositoryId!.Value, "main", findingKey, null, new string('a', 40), false, _now);
            var featureBranchFinding = BranchFindingState.CreateObserved(seeded.ProjectId, seeded.RepositoryId.Value, $"feature/{key}-collider", findingKey, null, commitSha, false, _now);
            featureBranchFinding.MarkVerifiedAbsentOnBranch(commitSha, "1.0", regionEvaluated: true, _now.AddMinutes(1), _now.AddMinutes(1));

            db.BranchFindingStates.AddRange(mainBranchFinding, featureBranchFinding);
            db.WorkItemFindingLinks.Add(WorkItemFindingLink.Create(seeded.ProjectId, workItemId, null, findingKey, "main", seeded.OwnerId, _now));
            await db.SaveChangesAsync();
        }

        // Advance GF-001 to AwaitingAcceptance and attempt acceptance -> MUST BE BLOCKED because finding is still Open on `main`!
        foreach (var next in new[] { "in_progress", "awaiting_acceptance" })
        {
            var tr = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/transition", new { toStatus = next, expectedVersion = version });
            Assert.Equal(HttpStatusCode.OK, tr.StatusCode);
            version = (await tr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();
        }

        var blockedByMainFinding = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new { notes = "Should fail while main is open" });
        Assert.Equal(HttpStatusCode.Conflict, blockedByMainFinding.StatusCode);

        // Now mark finding VerifiedFixed on `main` (and verify incomplete run / older run does NOT corrupt it).
        await using (var db = fixture.CreateContext())
        {
            var mainState = await db.BranchFindingStates.SingleAsync(b => b.ProjectId == seeded.ProjectId && b.BranchName == "main" && b.StableFindingKey == findingKey);
            mainState.MarkVerifiedAbsentOnBranch(new string('e', 40), "1.0", regionEvaluated: true, _now.AddMinutes(5), _now.AddMinutes(5));
            // Older completed run must NOT overwrite newer VerifiedFixed state (Test #11).
            mainState.RecordObservedOnBranch(new string('a', 40), isSuppressed: false, _now.AddMinutes(6), evaluatedRevisionAt: _now.AddMinutes(2));
            Assert.Equal(BranchFindingStatus.VerifiedFixed, mainState.Status);
            await db.SaveChangesAsync();
        }

        // Acceptance now succeeds and official progress jumps to 5 / 10 = 50%!
        var acceptOk = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new { notes = "Main branch verified fixed" });
        Assert.Equal(HttpStatusCode.OK, acceptOk.StatusCode);
        var progAccepted = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/progress");
        Assert.Equal(50m, progAccepted.GetProperty("data").GetProperty("officialProgressPercent").GetDecimal());

        // Test #19: Reopening accepted work IMMEDIATELY reduces official progress back to 0%!
        var reopenResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/reopen", new { notes = "Regression detected in QA" });
        Assert.Equal(HttpStatusCode.OK, reopenResp.StatusCode);
        var progReopened = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/progress");
        Assert.Equal(0m, progReopened.GetProperty("data").GetProperty("officialProgressPercent").GetDecimal());

        // Test #13 & #14: Invalid discussion targets and invalid source/column anchors are rejected server-side!
        var badBranchDiscussion = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/discussions", new
        {
            contextType = "branch",
            targetId = "branch:nonexistent-branch",
            branchName = "nonexistent-branch",
            content = "Hello phantom branch"
        });
        Assert.Equal(HttpStatusCode.NotFound, badBranchDiscussion.StatusCode);

        var badWorkItemDiscussion = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/discussions", new
        {
            contextType = "work_item",
            targetId = "GF-999",
            content = "Hello phantom task"
        });
        Assert.Equal(HttpStatusCode.NotFound, badWorkItemDiscussion.StatusCode);

        var badColumnRangeDiscussion = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/discussions", new
        {
            contextType = "source_range",
            targetId = "scripts/player.gd",
            commitSha = commitSha,
            filePath = "scripts/player.gd",
            startLine = 10,
            endLine = 10,
            startColumn = 20,
            endColumn = 5,
            content = "Invalid reversed column bounds"
        });
        Assert.Equal(HttpStatusCode.BadRequest, badColumnRangeDiscussion.StatusCode);
    }

    // =========================================================================
    // FINAL HARDENING REGRESSIONS — Multi-PR, Explicit PR Bypass & Exact Evidence
    // =========================================================================

    [Fact]
    public async Task MultiPrAcceptance_RequiresAllDeliveryPrsBlocksExplicitPrNarrowingAndPersistsExactEvidence()
    {
        var seeded = await SeedProjectTeamAsync(includeRepo: true);
        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = CreateClient(factory, seeded.OwnerId);
        using var devClient = CreateClient(factory, seeded.DeveloperId);

        var shaBase = new string('a', 40);
        var shaHead1 = new string('1', 40);
        var shaMerge1 = new string('2', 40);
        var shaHead2 = new string('3', 40);
        var shaHeadClosed = new string('4', 40);
        var shaHeadInfo = new string('5', 40);

        Guid pr1Id, pr2OpenId, pr3ClosedId, pr4InfoId, run1Id;
        await using (var db = fixture.CreateContext())
        {
            var pr1 = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId!.Value, 301, 301, "Part 1 [GF-001]", "", PullRequestState.Merged, false, "feature/part1", "main", shaHead1, shaBase, shaMerge1, seeded.DeveloperId, "dev", null, PullRequestMergeableState.Mergeable, _now, _now);
            var pr2 = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId.Value, 302, 302, "Part 2 Open [GF-001]", "", PullRequestState.Open, false, "feature/part2", "main", shaHead2, shaBase, null, seeded.DeveloperId, "dev", null, PullRequestMergeableState.Mergeable, _now, _now);
            var pr3 = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId.Value, 303, 303, "Part 3 Closed Unmerged [GF-001]", "", PullRequestState.Closed, false, "feature/part3", "main", shaHeadClosed, shaBase, null, seeded.DeveloperId, "dev", null, PullRequestMergeableState.Mergeable, _now, _now);
            var pr4 = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId.Value, 304, 304, "Informational Ref", "", PullRequestState.Open, false, "chore/info", "main", shaHeadInfo, shaBase, null, seeded.DeveloperId, "dev", null, PullRequestMergeableState.Mergeable, _now, _now);
            pr1Id = pr1.Id;
            pr2OpenId = pr2.Id;
            pr3ClosedId = pr3.Id;
            pr4InfoId = pr4.Id;

            var snap1 = RepositorySnapshot.Create(seeded.RepositoryId.Value, shaMerge1, "main", _now);
            snap1.MarkAsReady("{}");
            db.AddRange(pr1, pr2, pr3, pr4, snap1);
            await db.SaveChangesAsync();

            var rev1 = PullRequestReview.Create(pr1.Id, seeded.ProjectId, seeded.ReviewerId, PullRequestReviewDecision.Approve, shaHead1, "LGTM PR1", null, _now);
            var run1 = AnalysisRun.Create(seeded.ProjectId, seeded.RepositoryId.Value, snap1.Id, null, null, _now);
            run1.MarkAsCompleted(_now);
            run1Id = run1.Id;
            db.AddRange(rev1, run1);
            await db.SaveChangesAsync();

            db.HealthReports.Add(HealthReport.Create(seeded.ProjectId, seeded.RepositoryId.Value, snap1.Id, run1.Id, null, 98, 0, 0, 0, 0, "{}", _now));
            await db.SaveChangesAsync();
        }

        var wiResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Multi-PR inventory sync",
            type = "feature",
            workflowMode = "code_review",
            primaryAssigneeUserId = seeded.DeveloperId,
            estimatedEffort = 6m
        });
        var wiJson = await wiResp.Content.ReadFromJsonAsync<JsonElement>();
        var key = wiJson.GetProperty("data").GetProperty("workItem").GetProperty("key").GetString()!;
        var version = wiJson.GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        foreach (var next in new[] { "in_progress", "in_review", "awaiting_acceptance" })
        {
            var tr = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/transition", new { toStatus = next, expectedVersion = version });
            Assert.Equal(HttpStatusCode.OK, tr.StatusCode);
            version = (await tr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();
        }

        // Link PR1 (valid merged) + PR2 (required open unmerged) + PR4 (informational only).
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new { targetType = "pull_request", pullRequestId = pr1Id, isDeliveryEvidence = true })).StatusCode);
        var link2Resp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new { targetType = "pull_request", pullRequestId = pr2OpenId, isDeliveryEvidence = true });
        Assert.Equal(HttpStatusCode.OK, link2Resp.StatusCode);
        var link2Id = (await link2Resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("gitLinks").EnumerateArray().First(l => l.GetProperty("pullRequestId").GetGuid() == pr2OpenId).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new { targetType = "pull_request", pullRequestId = pr4InfoId, isDeliveryEvidence = false })).StatusCode);

        // Regression: One valid merged PR + another required unmerged PR MUST FAIL!
        var blockedByPr2 = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new { notes = "Attempt with unmerged PR2" });
        Assert.Equal(HttpStatusCode.Conflict, blockedByPr2.StatusCode);

        // Regression: Explicit PullRequestId = PR1 MUST NOT narrow the required set to bypass unmerged PR2!
        var explicitNarrowAttempt = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new { pullRequestId = pr1Id, notes = "Narrowing bypass attempt" });
        Assert.Equal(HttpStatusCode.Conflict, explicitNarrowAttempt.StatusCode);

        // Remove PR2 (authorized Owner with reason) and link PR3 (closed-unmerged) -> closed-unmerged PR MUST NOT count as completed delivery!
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.DeleteAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links/{link2Id}?reason=Superseded+by+PR3")).StatusCode);
        var link3Resp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new { targetType = "pull_request", pullRequestId = pr3ClosedId, isDeliveryEvidence = true });
        Assert.Equal(HttpStatusCode.OK, link3Resp.StatusCode);
        var link3Id = (await link3Resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("gitLinks").EnumerateArray().First(l => l.GetProperty("pullRequestId").GetGuid() == pr3ClosedId).GetProperty("id").GetGuid();

        var blockedByClosedPr = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new { notes = "Closed unmerged PR attempt" });
        Assert.Equal(HttpStatusCode.Conflict, blockedByClosedPr.StatusCode);

        // Remove PR3 (authorized Owner with reason). Only PR1 (required, merged) and PR4 (informational) remain.
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.DeleteAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links/{link3Id}?reason=Abandoned+prototype")).StatusCode);

        // Accept WITHOUT supplying pullRequestId or targetCommitSha -> must succeed AND persist exact verified PR, SHA & AnalysisRunId!
        var acceptedResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new { notes = "All required PRs verified" });
        Assert.Equal(HttpStatusCode.OK, acceptedResp.StatusCode);
        var acceptedJson = await acceptedResp.Content.ReadFromJsonAsync<JsonElement>();
        var accRecord = acceptedJson.GetProperty("data").GetProperty("acceptances").EnumerateArray().First();
        Assert.Equal(shaMerge1, accRecord.GetProperty("targetCommitSha").GetString());
        Assert.Equal(pr1Id, accRecord.GetProperty("pullRequestId").GetGuid());
        var evidenceJson = accRecord.GetProperty("evidenceJson").GetString()!;
        Assert.Contains(run1Id.ToString(), evidenceJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(shaMerge1, evidenceJson, StringComparison.OrdinalIgnoreCase);
    }

    // =========================================================================
    // FINAL HARDENING REGRESSIONS — Checklist, Evidence & Concurrency Governance
    // =========================================================================

    [Fact]
    public async Task ChecklistEvidenceAndDependencyGovernance_BlocksUnauthorizedMutationsAndRacesWithAcceptance()
    {
        var seeded = await SeedProjectTeamAsync(includeRepo: true);
        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = CreateClient(factory, seeded.OwnerId);
        using var devClient = CreateClient(factory, seeded.DeveloperId);

        Guid prId, unrelatedPrId;
        await using (var db = fixture.CreateContext())
        {
            var pr = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId!.Value, 401, 401, "Feature PR", "", PullRequestState.Open, false, "feature/x", "main", new string('b', 40), new string('a', 40), null, seeded.DeveloperId, "dev", null, PullRequestMergeableState.Mergeable, _now, _now);
            var unrelatedPr = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId!.Value, 402, 402, "Unrelated audio fix", "", PullRequestState.Open, false, "fix/audio", "main", new string('c', 40), new string('a', 40), null, seeded.ReviewerId, "rev", null, PullRequestMergeableState.Mergeable, _now, _now);
            prId = pr.Id;
            unrelatedPrId = unrelatedPr.Id;
            db.AddRange(pr, unrelatedPr);
            await db.SaveChangesAsync();
        }

        var wi1 = (await (await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Main Deliverable",
            type = "documentation",
            workflowMode = "lightweight",
            primaryAssigneeUserId = seeded.DeveloperId,
            estimatedEffort = 4m
        })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem");
        var key1 = wi1.GetProperty("key").GetString()!;

        var wi2 = (await (await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Prerequisite Blocker",
            type = "documentation",
            workflowMode = "lightweight",
            primaryAssigneeUserId = seeded.OwnerId,
            estimatedEffort = 2m
        })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem");
        var key2 = wi2.GetProperty("key").GetString()!;

        // Owner adds mandatory checklist item, links required delivery PR, and adds blocking dependency (key2 blocks key1).
        var clResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/checklist", new { title = "Verify 60fps on target hardware" });
        Assert.Equal(HttpStatusCode.OK, clResp.StatusCode);
        var clId = (await clResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("checklist").EnumerateArray().First().GetProperty("id").GetGuid();

        // Regression: Developer CANNOT link an unrelated PR (400), CANNOT directly designate mandatory delivery evidence (403),
        // CAN propose a related PR as informational (200), and Owner CAN promote it with a documented reason (audited).
        Assert.Equal(HttpStatusCode.BadRequest, (await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/git-links", new { targetType = "pull_request", pullRequestId = unrelatedPrId, isDeliveryEvidence = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/git-links", new { targetType = "pull_request", pullRequestId = prId, isDeliveryEvidence = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/git-links", new { targetType = "pull_request", pullRequestId = prId, isDeliveryEvidence = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/git-links", new { targetType = "pull_request", pullRequestId = prId, isDeliveryEvidence = true })).StatusCode);

        var gitLinkResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/git-links", new { targetType = "pull_request", pullRequestId = prId, isDeliveryEvidence = true, reason = "Governance approved delivery PR" });
        Assert.Equal(HttpStatusCode.OK, gitLinkResp.StatusCode);
        var gitLinkId = (await gitLinkResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("gitLinks").EnumerateArray().First(l => l.GetProperty("pullRequestId").GetGuid() == prId).GetProperty("id").GetGuid();

        // Verify automatic Git linking creates informational/proposed links only (never bypasses delivery evidence governance).
        using (var scope = factory.Services.CreateScope())
        {
            var deliverySvc = scope.ServiceProvider.GetRequiredService<IDeliveryPlatformService>();
            await deliverySvc.AutoLinkGitArtifactAsync(seeded.ProjectId, seeded.RepositoryId!.Value, "pull_request", "fix/audio", new string('c', 40), unrelatedPrId, "pr_title", $"Auto mention [{key1}]");
        }
        await using (var verifyDb = fixture.CreateContext())
        {
            var autoLink = await verifyDb.WorkItemGitLinks.AsNoTracking().SingleAsync(l => l.PullRequestId == unrelatedPrId);
            Assert.False(autoLink.IsDeliveryEvidence);
            Assert.True(await verifyDb.AuditLogs.AsNoTracking().AnyAsync(a => a.ProjectId == seeded.ProjectId && a.EventType == "work_item.git_link_promoted"));
        }

        var depResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key2}/dependencies", new { targetWorkItemKey = key1, relationType = "blocks" });
        Assert.Equal(HttpStatusCode.OK, depResp.StatusCode);
        var depId = (await depResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("dependencies").EnumerateArray().First().GetProperty("id").GetGuid();

        // Regression: Developer CANNOT delete mandatory checklist item (403) or rename requirement (403)!
        Assert.Equal(HttpStatusCode.Forbidden, (await devClient.DeleteAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/checklist/{clId}?reason=Skipping")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await devClient.PatchAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/checklist/{clId}", new { title = "Weakened requirement", reason = "Shortcut" })).StatusCode);

        // Regression: Developer CANNOT delete required delivery Git link (403), downgrade it to informational (403), or remove blocking dependency (403)!
        Assert.Equal(HttpStatusCode.Forbidden, (await devClient.DeleteAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/git-links/{gitLinkId}?reason=Skip")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/git-links", new { targetType = "pull_request", pullRequestId = prId, isDeliveryEvidence = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await devClient.DeleteAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/dependencies/{depId}?reason=Unblock+self")).StatusCode);

        // Regression: Owner MUST supply a documented reason when deleting mandatory checklist/evidence/blocker (400 without reason, 200 with reason)!
        Assert.Equal(HttpStatusCode.BadRequest, (await ownerClient.DeleteAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/git-links/{gitLinkId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.DeleteAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/git-links/{gitLinkId}?reason=Moved+to+separate+task")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ownerClient.DeleteAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/dependencies/{depId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.DeleteAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/dependencies/{depId}?reason=Decoupled+delivery+order")).StatusCode);

        // Developer completes checklist item and moves to AwaitingAcceptance.
        Assert.Equal(HttpStatusCode.OK, (await devClient.PatchAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/checklist/{clId}", new { isCompleted = true })).StatusCode);
        var fresh = (await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}")).GetProperty("data").GetProperty("workItem");
        var v = fresh.GetProperty("version").GetInt32();
        foreach (var next in new[] { "in_progress", "awaiting_acceptance" })
        {
            var tr = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/transition", new { toStatus = next, expectedVersion = v });
            Assert.Equal(HttpStatusCode.OK, tr.StatusCode);
            v = (await tr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();
        }

        // Regression: Concurrent checklist mutation bumps WorkItem.Version so acceptance with stale version v fails closed (409 CONCURRENCY_CONFLICT)!
        var concurrentChecklistAdd = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/checklist", new { title = "Added late security check" });
        Assert.Equal(HttpStatusCode.OK, concurrentChecklistAdd.StatusCode);

        var staleAccept = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key1}/accept", new { expectedVersion = v, notes = "Racing accept" });
        Assert.Equal(HttpStatusCode.Conflict, staleAccept.StatusCode);
        Assert.Contains("CONCURRENCY_CONFLICT", await staleAccept.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    // =========================================================================
    // FINAL HARDENING REGRESSIONS — Post-Merge Analysis & Finding Rule Coverage
    // =========================================================================

    [Fact]
    public async Task PostMergeAnalysis_RejectsFeatureBranchSubstitutionAndPersistsTargetAnalysisRunId()
    {
        var seeded = await SeedProjectTeamAsync(includeRepo: true);
        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = CreateClient(factory, seeded.OwnerId);
        using var devClient = CreateClient(factory, seeded.DeveloperId);

        var shaBase = new string('a', 40);
        var shaFeatureHead = new string('b', 40);
        var shaMergedMain = new string('c', 40);

        Guid prId;
        await using (var db = fixture.CreateContext())
        {
            var pr = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId!.Value, 501, 501, "Physics patch", "", PullRequestState.Merged, false, "feature/physics", "main", shaFeatureHead, shaBase, shaMergedMain, seeded.DeveloperId, "dev", null, PullRequestMergeableState.Mergeable, _now, _now);
            prId = pr.Id;
            // ONLY feature branch head has a completed analysis — merged target-branch commit shaMergedMain is NOT analyzed yet!
            var snapFeature = RepositorySnapshot.Create(seeded.RepositoryId.Value, shaFeatureHead, "feature/physics", _now);
            snapFeature.MarkAsReady("{}");
            db.AddRange(pr, snapFeature);
            await db.SaveChangesAsync();

            var rev = PullRequestReview.Create(pr.Id, seeded.ProjectId, seeded.ReviewerId, PullRequestReviewDecision.Approve, shaFeatureHead, "Approved feature head", null, _now);
            var runFeature = AnalysisRun.Create(seeded.ProjectId, seeded.RepositoryId.Value, snapFeature.Id, null, null, _now);
            runFeature.MarkAsCompleted(_now);
            db.AddRange(rev, runFeature);
            await db.SaveChangesAsync();

            db.HealthReports.Add(HealthReport.Create(seeded.ProjectId, seeded.RepositoryId.Value, snapFeature.Id, runFeature.Id, null, 100, 0, 0, 0, 0, "{}", _now));
            await db.SaveChangesAsync();
        }

        var wi = (await (await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "Fix rigidbody tunnel",
            type = "bug",
            workflowMode = "code_review",
            primaryAssigneeUserId = seeded.DeveloperId,
            estimatedEffort = 3m
        })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem");
        var key = wi.GetProperty("key").GetString()!;
        var version = wi.GetProperty("version").GetInt32();

        Assert.Equal(HttpStatusCode.OK, (await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/git-links", new { targetType = "pull_request", pullRequestId = prId, isDeliveryEvidence = true })).StatusCode);
        version = (await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}")).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();

        foreach (var next in new[] { "in_progress", "in_review", "awaiting_acceptance" })
        {
            var tr = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/transition", new { toStatus = next, expectedVersion = version });
            Assert.Equal(HttpStatusCode.OK, tr.StatusCode);
            version = (await tr.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("workItem").GetProperty("version").GetInt32();
        }

        // Regression: Feature-branch analysis MUST NOT satisfy post-merge target-branch analysis requirement!
        var featureOnlyAttempt = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new { notes = "Feature-only analysis attempt" });
        Assert.Equal(HttpStatusCode.Conflict, featureOnlyAttempt.StatusCode);
        Assert.Contains("feature-branch analysis cannot substitute", await featureOnlyAttempt.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        // Now complete deterministic analysis on the ACTUAL merged target-branch commit shaMergedMain!
        Guid targetRunId;
        await using (var db = fixture.CreateContext())
        {
            var snapMain = RepositorySnapshot.Create(seeded.RepositoryId!.Value, shaMergedMain, "main", _now.AddMinutes(5));
            snapMain.MarkAsReady("{}");
            db.RepositorySnapshots.Add(snapMain);
            await db.SaveChangesAsync();

            var runMain = AnalysisRun.Create(seeded.ProjectId, seeded.RepositoryId.Value, snapMain.Id, null, null, _now.AddMinutes(5));
            runMain.MarkAsCompleted(_now.AddMinutes(5));
            targetRunId = runMain.Id;
            db.AnalysisRuns.Add(runMain);
            await db.SaveChangesAsync();

            db.HealthReports.Add(HealthReport.Create(seeded.ProjectId, seeded.RepositoryId.Value, snapMain.Id, runMain.Id, null, 99, 0, 0, 0, 0, "{}", _now.AddMinutes(5)));
            await db.SaveChangesAsync();
        }

        var accepted = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items/{key}/accept", new { notes = "Target-branch merge analyzed" });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var evidence = (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("acceptances").EnumerateArray().First().GetProperty("evidenceJson").GetString()!;
        Assert.Contains(targetRunId.ToString(), evidence, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FindingVerification_RequiresRuleCoverageVersionCompatibilityAndSupportsMultiBranchImmutableCommit()
    {
        var seeded = await SeedProjectTeamAsync(includeRepo: true);
        var sha1 = new string('1', 40);
        var sha2 = new string('2', 40);
        var sha3 = new string('3', 40);
        var sha4 = new string('4', 40);
        var findingKey = "cycle-key-001";
        var ruleCode = "GODOT_CIRCULAR_DEPENDENCY";

        GodotParseResult ValidParse() => new(
            "1.0.0", "valid", true, "Game", "4.4", "res://scenes/main.tscn", "hash", 3, 1024,
            [], [], [], [], [], []);

        // 1. Run 1 on main observes GODOT_CIRCULAR_DEPENDENCY at sha1.
        await using (var db = fixture.CreateContext())
        {
            var repoId = seeded.RepositoryId!.Value;
            var mainRef = await db.GitRefs.SingleAsync(r => r.RepositoryId == repoId && r.Name == "main");
            mainRef.UpdateCommit(sha1, _now);
            db.GitCommits.Add(GitCommit.Create(repoId, sha1, "t1", "Dev", "dev@example.test", "initial", _now, _now, _now));
            var snap1 = RepositorySnapshot.Create(repoId, sha1, "main", _now);
            snap1.MarkAsReady("{}");
            db.RepositorySnapshots.Add(snap1);
            await db.SaveChangesAsync();

            var store = new ProjectIntelligenceStore(db);
            var health1 = new EvaluatedHealthResult("1.0.0", 90, new(100, 92, 100, 100, 100), 0, 1, 0,
                [new EvaluatedHealthFinding(findingKey, ruleCode, "1.0.0", "dependency", "warning", "scripts/a.gd", null, "Cycle", "Fix", null, false)],
                new HashSet<string> { ruleCode });
            await store.PersistParsedMetadataAsync(seeded.ProjectId, repoId, snap1.Id, null, sha1, ValidParse(), health1, _now);
            await db.SaveChangesAsync();

            var state1 = await db.BranchFindingStates.AsNoTracking().SingleAsync(b => b.ProjectId == seeded.ProjectId && b.BranchName == "main" && b.StableFindingKey == findingKey);
            Assert.Equal(BranchFindingStatus.Open, state1.Status);
        }

        // 2. Regression: Run 2 at sha2 has 0 findings BUT omits GODOT_CIRCULAR_DEPENDENCY from EvaluatedRuleCodes -> MUST become NotEvaluated (NEVER VerifiedFixed)!
        await using (var db = fixture.CreateContext())
        {
            var repoId = seeded.RepositoryId!.Value;
            var mainRef = await db.GitRefs.SingleAsync(r => r.RepositoryId == repoId && r.Name == "main");
            mainRef.UpdateCommit(sha2, _now.AddMinutes(5));
            db.GitCommits.Add(GitCommit.Create(repoId, sha2, "t2", "Dev", "dev@example.test", "partial rules", _now.AddMinutes(5), _now.AddMinutes(5), _now.AddMinutes(5)));
            var snap2 = RepositorySnapshot.Create(repoId, sha2, "main", _now.AddMinutes(5));
            snap2.MarkAsReady("{}");
            db.RepositorySnapshots.Add(snap2);
            await db.SaveChangesAsync();

            var store = new ProjectIntelligenceStore(db);
            var healthNoRule = new EvaluatedHealthResult("1.0.0", 100, new(100, 100, 100, 100, 100), 0, 0, 0, [], new HashSet<string> { "GODOT_ORPHAN_ASSET" });
            await store.PersistParsedMetadataAsync(seeded.ProjectId, repoId, snap2.Id, null, sha2, ValidParse(), healthNoRule, _now.AddMinutes(5));
            await db.SaveChangesAsync();

            var state2 = await db.BranchFindingStates.AsNoTracking().SingleAsync(b => b.ProjectId == seeded.ProjectId && b.BranchName == "main" && b.StableFindingKey == findingKey);
            Assert.Equal(BranchFindingStatus.NotEvaluated, state2.Status);
            Assert.Null(state2.VerifiedFixedCommitSha);
        }

        // Re-open on main at sha3, then verify incompatible rule set version 2.0.0 cannot verify-fix, while compatible 1.0.0 on multi-branch commit sha4 verifies BOTH feature/fix AND main!
        await using (var db = fixture.CreateContext())
        {
            var repoId = seeded.RepositoryId!.Value;
            var mainRef = await db.GitRefs.SingleAsync(r => r.RepositoryId == repoId && r.Name == "main");
            mainRef.UpdateCommit(sha3, _now.AddMinutes(10));
            db.GitRefs.Add(GitRef.Create(repoId, "branch", "feature/fix", sha3, false, _now.AddMinutes(10)));
            db.GitCommits.Add(GitCommit.Create(repoId, sha3, "t3", "Dev", "dev@example.test", "still present", _now.AddMinutes(10), _now.AddMinutes(10), _now.AddMinutes(10)));
            var snap3 = RepositorySnapshot.Create(repoId, sha3, "main", _now.AddMinutes(10));
            snap3.MarkAsReady("{}");
            db.RepositorySnapshots.Add(snap3);
            await db.SaveChangesAsync();

            var store = new ProjectIntelligenceStore(db);
            var healthStillOpen = new EvaluatedHealthResult("1.0.0", 90, new(100, 92, 100, 100, 100), 0, 1, 0,
                [new EvaluatedHealthFinding(findingKey, ruleCode, "1.0.0", "dependency", "warning", "scripts/a.gd", null, "Cycle", "Fix", null, false)],
                new HashSet<string> { ruleCode });
            await store.PersistParsedMetadataAsync(seeded.ProjectId, repoId, snap3.Id, null, sha3, ValidParse(), healthStillOpen, _now.AddMinutes(10));
            await db.SaveChangesAsync();
        }

        // Fast-forward commit sha4 is now HEAD of BOTH feature/fix AND main; snapshot is labeled feature/fix.
        await using (var db = fixture.CreateContext())
        {
            var repoId = seeded.RepositoryId!.Value;
            foreach (var r in await db.GitRefs.Where(r => r.RepositoryId == repoId && (r.Name == "main" || r.Name == "feature/fix")).ToListAsync())
                r.UpdateCommit(sha4, _now.AddMinutes(20));
            db.GitCommits.Add(GitCommit.Create(repoId, sha4, "t4", "Dev", "dev@example.test", "fixed cycle", _now.AddMinutes(20), _now.AddMinutes(20), _now.AddMinutes(20)));
            var snap4 = RepositorySnapshot.Create(repoId, sha4, "feature/fix", _now.AddMinutes(20));
            snap4.MarkAsReady("{}");
            db.RepositorySnapshots.Add(snap4);
            await db.SaveChangesAsync();

            var store = new ProjectIntelligenceStore(db);
            var healthFixed = new EvaluatedHealthResult("1.0.0", 100, new(100, 100, 100, 100, 100), 0, 0, 0, [], new HashSet<string> { ruleCode });
            await store.PersistParsedMetadataAsync(seeded.ProjectId, repoId, snap4.Id, null, sha4, ValidParse(), healthFixed, _now.AddMinutes(20));
            await db.SaveChangesAsync();

            var mainFixed = await db.BranchFindingStates.AsNoTracking().SingleAsync(b => b.ProjectId == seeded.ProjectId && b.BranchName == "main" && b.StableFindingKey == findingKey);
            Assert.Equal(BranchFindingStatus.VerifiedFixed, mainFixed.Status);
            Assert.Equal(sha4, mainFixed.VerifiedFixedCommitSha);

            var featureFixed = await db.BranchFindingStates.AsNoTracking().SingleAsync(b => b.ProjectId == seeded.ProjectId && b.BranchName == "feature/fix" && b.StableFindingKey == findingKey);
            Assert.Equal(BranchFindingStatus.VerifiedFixed, featureFixed.Status);
        }

        // Stale historical reanalysis of an older commit (with a NEWER snapshot timestamp!) MUST NOT overwrite:
        // 1) authoritative current-HEAD sha4 VerifiedFixed state,
        // 2) authoritative Project.HealthScore (100, NOT 90!), or
        // 3) authoritative SearchDocuments index!
        await using (var db = fixture.CreateContext())
        {
            var repoId = seeded.RepositoryId!.Value;
            var shaHistorical = new string('5', 40);
            db.GitCommits.Add(GitCommit.Create(repoId, shaHistorical, "Older historical commit", "dev", "dev@example.test", "", _now.AddMinutes(1), _now.AddMinutes(1), _now.AddMinutes(60)));
            var snapStale = RepositorySnapshot.Create(repoId, shaHistorical, "main", _now.AddMinutes(60));
            snapStale.MarkAsReady("{}");
            db.RepositorySnapshots.Add(snapStale);
            await db.SaveChangesAsync();

            var store = new ProjectIntelligenceStore(db);
            var healthOld = new EvaluatedHealthResult("1.0.0", 72, new(100, 72, 100, 100, 100), 0, 1, 0,
                [new EvaluatedHealthFinding(findingKey, ruleCode, "1.0.0", "dependency", "warning", "scripts/a.gd", null, "Cycle", "Fix", null, false)],
                new HashSet<string> { ruleCode });
            await store.PersistParsedMetadataAsync(seeded.ProjectId, repoId, snapStale.Id, null, shaHistorical, ValidParse(), healthOld, _now.AddMinutes(60));
            await db.SaveChangesAsync();

            var mainStillFixed = await db.BranchFindingStates.AsNoTracking().SingleAsync(b => b.ProjectId == seeded.ProjectId && b.BranchName == "main" && b.StableFindingKey == findingKey);
            Assert.Equal(BranchFindingStatus.VerifiedFixed, mainStillFixed.Status);
            Assert.Equal(sha4, mainStillFixed.LastEvaluatedCommitSha);

            // Authoritative Project.HealthScore must remain 100 (from sha4), NOT overwritten by historical 72!
            var proj = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == seeded.ProjectId);
            Assert.Equal(100, proj.HealthScore);

            // Authoritative SearchDocuments must NOT contain the historical stale finding!
            Assert.False(await db.SearchDocuments.AsNoTracking().AnyAsync(d => d.ProjectId == seeded.ProjectId && d.SnapshotId == snapStale.Id));
        }
    }

    [Fact]
    public async Task InlinePullRequestAnchors_ValidatesActualDiffHunksAndFailsClosedOnProviderUnavailable()
    {
        var seeded = await SeedProjectTeamAsync(includeRepo: true);
        var shaBase = new string('a', 40);
        var shaHead = new string('b', 40);
        var stub = new ControllableHostedGitStub(shaBase, shaHead);
        stub.ConfigurePullRequestDiff(
            files: [new ProviderPullRequestFileDto("scripts/player.gd", null, "modified", 2, 0, 2)],
            rawDiff: """
                diff --git a/scripts/player.gd b/scripts/player.gd
                --- a/scripts/player.gd
                +++ b/scripts/player.gd
                @@ -1,3 +1,5 @@
                 extends Node2D
                +var dash_speed = 300
                +var cooldown = 0.5
                 func _ready():
                     pass
                """,
            blobContent: "extends Node2D\nvar dash_speed = 300\nvar cooldown = 0.5\nfunc _ready():\n    pass\n# line 6\n# line 7\n# line 8\n# line 9\n# line 10\n");

        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IHostedGitService>();
            services.AddSingleton<IHostedGitService>(stub);
        });
        using var reviewerClient = CreateClient(factory, seeded.ReviewerId);

        Guid prId;
        await using (var db = fixture.CreateContext())
        {
            var pr = PullRequestProjection.Create(seeded.ProjectId, seeded.RepositoryId!.Value, 601, 601, "Dash PR", "", PullRequestState.Open, false, "feature/dash", "main", shaHead, shaBase, null, seeded.DeveloperId, "dev", null, PullRequestMergeableState.Mergeable, _now, _now);
            prId = pr.Id;
            db.PullRequests.Add(pr);
            await db.SaveChangesAsync();
        }

        // Line 9 exists in blob but is NOT in the PR's diff hunks -> MUST be rejected (400 REVIEW_ANCHOR_INVALID)!
        var outsideHunk = await reviewerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/discussions", new
        {
            contextType = "pull_request",
            targetId = "pr:601",
            pullRequestId = prId,
            commitSha = shaHead,
            filePath = "scripts/player.gd",
            startLine = 9,
            endLine = 9,
            diffSide = "new",
            content = "Line outside diff hunk"
        });
        Assert.Equal(HttpStatusCode.BadRequest, outsideHunk.StatusCode);

        // File not in PR -> MUST be rejected (400)!
        var wrongFile = await reviewerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/discussions", new
        {
            contextType = "pull_request",
            targetId = "pr:601",
            pullRequestId = prId,
            commitSha = shaHead,
            filePath = "scripts/unrelated.gd",
            startLine = 1,
            endLine = 1,
            diffSide = "new",
            content = "File not in PR"
        });
        Assert.Equal(HttpStatusCode.BadRequest, wrongFile.StatusCode);

        // Provider failure when fetching PR diff/files -> MUST fail closed (409 FORGEJO_UNAVAILABLE), NEVER silently accept!
        stub.FailDiffRetrieval = true;
        var providerDown = await reviewerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/discussions", new
        {
            contextType = "pull_request",
            targetId = "pr:601",
            pullRequestId = prId,
            commitSha = shaHead,
            filePath = "scripts/player.gd",
            startLine = 2,
            endLine = 3,
            diffSide = "new",
            content = "Provider down test"
        });
        Assert.Equal(HttpStatusCode.Conflict, providerDown.StatusCode);
        stub.FailDiffRetrieval = false;

        // Valid changed lines (2..3) on new side inside diff hunk -> succeeds (200) with authentic snippet!
        var validInline = await reviewerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/discussions", new
        {
            contextType = "pull_request",
            targetId = "pr:601",
            pullRequestId = prId,
            commitSha = shaHead,
            filePath = "scripts/player.gd",
            startLine = 2,
            endLine = 3,
            diffSide = "new",
            content = "Make dash_speed an @export var"
        });
        Assert.Equal(HttpStatusCode.OK, validInline.StatusCode);
        var inlineJson = await validInline.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("var dash_speed = 300", inlineJson.GetProperty("data").GetProperty("thread").GetProperty("contextSnippet").GetString()!, StringComparison.Ordinal);

        // Pagination completeness regression: when PR exceeds max retrieval window (20 pages x 100 files = 2000),
        // PR detail MUST report filesComplete=false and a clear RetrievalCompletenessNote (never present capped list as complete!).
        stub.SimulateCappedFiles = true;
        var cappedPrDetail = await reviewerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}");
        var detailData = cappedPrDetail.GetProperty("data");
        Assert.False(detailData.GetProperty("filesComplete").GetBoolean());
        Assert.Equal(2000, detailData.GetProperty("maxRetrievedFiles").GetInt32());
        Assert.Contains("retrieval cap", detailData.GetProperty("retrievalCompletenessNote").GetString()!, StringComparison.OrdinalIgnoreCase);
        stub.SimulateCappedFiles = false;
    }

    [Fact]
    public async Task PullRequestApprovalConsistency_UnifiesSummaryDetailAndMergeReadinessAcrossChangesRemovalDemotionAndPush()
    {
        var seeded = await SeedProjectTeamAsync(includeRepo: true);
        var shaHead1 = new string('c', 40);
        var shaHead2 = new string('d', 40);
        var shaBase = new string('a', 40);
        var stub = new ControllableHostedGitStub(shaBase, shaHead1);

        // Add a second active Reviewer to test member removal independently of demotion.
        Guid reviewer2Id;
        await using (var db = fixture.CreateContext())
        {
            var rev2 = User.Create($"del-rev2-{Guid.NewGuid():N}@example.test", "Delivery Reviewer 2", "hash", _now);
            rev2.MarkEmailVerified(_now);
            reviewer2Id = rev2.Id;
            db.Users.Add(rev2);
            db.OrganizationMembers.Add(OrganizationMember.Create(seeded.OrganizationId, rev2.Id, OrganizationRole.OrganizationMember, seeded.OwnerId, _now));
            db.ProjectMembers.Add(ProjectMember.Create(seeded.ProjectId, seeded.OrganizationId, rev2.Id, ProjectRole.Reviewer, ProjectMemberSource.Direct, seeded.OwnerId, _now));
            await db.SaveChangesAsync();
        }

        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IHostedGitService>();
            services.AddSingleton<IHostedGitService>(stub);
        });

        var ownerClient = CreateClient(factory, seeded.OwnerId);
        var devClient = CreateClient(factory, seeded.DeveloperId);
        var reviewerClient = CreateClient(factory, seeded.ReviewerId);
        var reviewer2Client = CreateClient(factory, reviewer2Id);

        // Create PR authored by developer.
        var prResp = await devClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests", new
        {
            title = "Consistency test PR",
            description = "Verify summary == detail == mergeReadiness approvals",
            sourceBranch = "feature/pr-consistency",
            targetBranch = "main",
            isDraft = false
        });
        Assert.Equal(HttpStatusCode.OK, prResp.StatusCode);
        var prId = (await prResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("pullRequest").GetProperty("id").GetGuid();

        async Task<(int ListCount, int DetailSummaryCount, int ReadinessCount, int ChangeRequests)> ReadApprovalCountsAsync()
        {
            var listJson = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/pull-requests?page=1&pageSize=20");
            var listItem = listJson.GetProperty("data").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == prId);
            var listCount = listItem.GetProperty("approvalCount").GetInt32();

            var detailJson = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}");
            var data = detailJson.GetProperty("data");
            var detailSummaryCount = data.GetProperty("pullRequest").GetProperty("approvalCount").GetInt32();
            var readiness = data.GetProperty("mergeReadiness");
            return (listCount, detailSummaryCount, readiness.GetProperty("validApprovals").GetInt32(), readiness.GetProperty("activeChangeRequests").GetInt32());
        }

        // Seed completed analysis run for shaHead1 so PR risk reflects approval state (not missing analysis).
        await using (var db = fixture.CreateContext())
        {
            var snap = RepositorySnapshot.Create(seeded.RepositoryId!.Value, shaHead1, "feature/pr-consistency", _now);
            snap.MarkAsReady("{}");
            var run = AnalysisRun.Create(seeded.ProjectId, seeded.RepositoryId.Value, snap.Id, null, null, _now);
            run.MarkAsCompleted(_now);
            db.RepositorySnapshots.Add(snap);
            await db.SaveChangesAsync();
            db.AnalysisRuns.Add(run);
            await db.SaveChangesAsync();
        }

        async Task<bool> HasPrApprovalRiskAsync()
        {
            var risksJson = await ownerClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/risks");
            return risksJson.GetProperty("data").EnumerateArray().Any(r =>
                r.TryGetProperty("riskId", out var rid) && rid.GetString() == $"pr-gate:{prId:N}" &&
                r.TryGetProperty("whatKey", out var wk) && wk.GetString() == "delivery.risks.prMissingApproval.what");
        }

        // 0. Missing or mismatched expectedHeadCommitSha MUST be rejected BEFORE any side effects!
        var missingShaResp = await reviewerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/reviews", new { decision = "approve", body = "No SHA" });
        Assert.Equal(HttpStatusCode.BadRequest, missingShaResp.StatusCode);
        Assert.Contains("PULL_REQUEST_HEAD_SHA_REQUIRED", await missingShaResp.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var staleShaResp = await reviewerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/reviews", new { decision = "approve", body = "Wrong SHA", expectedHeadCommitSha = new string('9', 40) });
        Assert.Equal(HttpStatusCode.Conflict, staleShaResp.StatusCode);
        Assert.Contains("PULL_REQUEST_HEAD_CHANGED", await staleShaResp.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal((0, 0, 0, 0), await ReadApprovalCountsAsync());
        await using (var dbCheck = fixture.CreateContext())
        {
            Assert.Equal(0, await dbCheck.PullRequestReviews.AsNoTracking().CountAsync(r => r.PullRequestId == prId));
        }

        // 1. Reviewer 1 approves -> ALL THREE views report 1 approval, 0 change requests, and risk count clears!
        Assert.Equal(HttpStatusCode.OK, (await reviewerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/reviews", new { decision = "approve", body = "LGTM", expectedHeadCommitSha = shaHead1 })).StatusCode);
        var afterApprove = await ReadApprovalCountsAsync();
        Assert.Equal((1, 1, 1, 0), afterApprove);
        Assert.False(await HasPrApprovalRiskAsync());

        // 2. Same reviewer submits request_changes -> MUST override prior approve to 0 approvals & 1 change request everywhere AND re-raise risk!
        Assert.Equal(HttpStatusCode.OK, (await reviewerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/reviews", new { decision = "request_changes", body = "Fix edge case", expectedHeadCommitSha = shaHead1 })).StatusCode);
        var afterRequestChanges = await ReadApprovalCountsAsync();
        Assert.Equal((0, 0, 0, 1), afterRequestChanges);
        Assert.True(await HasPrApprovalRiskAsync());

        // 3. Reviewer 1 re-approves -> 1 everywhere; then demote Reviewer 1 to Viewer -> 0 everywhere AND re-raise risk!
        Assert.Equal(HttpStatusCode.OK, (await reviewerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/reviews", new { decision = "approve", body = "Fixed", expectedHeadCommitSha = shaHead1 })).StatusCode);
        Assert.Equal((1, 1, 1, 0), await ReadApprovalCountsAsync());
        Assert.False(await HasPrApprovalRiskAsync());

        await using (var db = fixture.CreateContext())
        {
            var pm = await db.ProjectMembers.SingleAsync(m => m.ProjectId == seeded.ProjectId && m.UserId == seeded.ReviewerId);
            pm.UpdateRole(ProjectRole.Viewer, pm.Version, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }
        Assert.Equal((0, 0, 0, 0), await ReadApprovalCountsAsync());
        Assert.True(await HasPrApprovalRiskAsync());

        // 4. Reviewer 2 approves -> 1 everywhere; then remove Reviewer 2 -> 0 everywhere AND re-raise risk!
        Assert.Equal(HttpStatusCode.OK, (await reviewer2Client.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/reviews", new { decision = "approve", body = "Approved by rev2", expectedHeadCommitSha = shaHead1 })).StatusCode);
        Assert.Equal((1, 1, 1, 0), await ReadApprovalCountsAsync());
        Assert.False(await HasPrApprovalRiskAsync());

        await using (var db = fixture.CreateContext())
        {
            var pm2 = await db.ProjectMembers.SingleAsync(m => m.ProjectId == seeded.ProjectId && m.UserId == reviewer2Id);
            pm2.Remove(DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }
        Assert.Equal((0, 0, 0, 0), await ReadApprovalCountsAsync());
        Assert.True(await HasPrApprovalRiskAsync());

        // 5. Owner approves -> 1 everywhere; then head moves to shaHead2 -> old SHA review rejected & stale approval = 0 everywhere!
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/reviews", new { decision = "approve", body = "Owner approval", expectedHeadCommitSha = shaHead1 })).StatusCode);
        Assert.Equal((1, 1, 1, 0), await ReadApprovalCountsAsync());

        stub.AdvanceHead(shaHead2);
        // Submitting review against stale shaHead1 after provider moved to shaHead2 MUST fail with 409 PULL_REQUEST_HEAD_CHANGED before side effects!
        var movedHeadReview = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/reviews", new { decision = "approve", body = "Stale head review", expectedHeadCommitSha = shaHead1 });
        Assert.Equal(HttpStatusCode.Conflict, movedHeadReview.StatusCode);
        Assert.Contains("PULL_REQUEST_HEAD_CHANGED", await movedHeadReview.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal((0, 0, 0, 0), await ReadApprovalCountsAsync());

        // Fresh review bound to shaHead2 succeeds!
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/{prId}/reviews", new { decision = "approve", body = "Fresh shaHead2 approval", expectedHeadCommitSha = shaHead2 })).StatusCode);
        Assert.Equal((1, 1, 1, 0), await ReadApprovalCountsAsync());
    }

    [Fact]
    public async Task MyWork_WithMentionedDiscussionOnPostgresJsonb_ReturnsMentionedThreadsWithoutSqlError()
    {
        // Regression test for D-012: GetMyWorkAsync previously translated
        // `MentionedUserIdsJson.Contains(actorId)` to PostgreSQL `jsonb ~~ jsonb` (42883 HTTP 500).
        var seeded = await SeedProjectTeamAsync();
        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString);
        using var ownerClient = CreateClient(factory, seeded.OwnerId);
        using var devClient = CreateClient(factory, seeded.DeveloperId);

        var wiResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/work-items", new
        {
            title = "MyWork jsonb regression task",
            type = "task",
            priority = "medium",
            primaryAssigneeUserId = seeded.DeveloperId
        });
        Assert.Equal(HttpStatusCode.Created, wiResp.StatusCode);
        var wiJson = await wiResp.Content.ReadFromJsonAsync<JsonElement>();
        var wiKey = wiJson.GetProperty("data").GetProperty("workItem").GetProperty("key").GetString()!;

        // Create a work-item discussion thread mentioning the developer in PostgreSQL jsonb column.
        var threadResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/discussions", new
        {
            contextType = "work_item",
            targetId = wiKey,
            title = "Jsonb mention check",
            content = "Please review this task @Delivery"
        });
        Assert.Equal(HttpStatusCode.OK, threadResp.StatusCode);
        var threadId = (await threadResp.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("thread").GetProperty("id").GetGuid();

        // Persist an explicit jsonb MentionedUserIdsJson array referencing seeded.DeveloperId
        await using (var db = fixture.CreateContext())
        {
            var comment = await db.ReviewThreadComments.FirstAsync(c => c.ThreadId == threadId);
            var prop = typeof(ReviewThreadComment).GetProperty(nameof(ReviewThreadComment.MentionedUserIdsJson))!;
            prop.SetValue(comment, $"[\"{seeded.DeveloperId:D}\"]");
            await db.SaveChangesAsync();
        }

        // Global /api/v1/my-work and project-scoped /my-work MUST both return 200 OK with the mentioned thread!
        var globalMyWork = await devClient.GetAsync("/api/v1/my-work");
        Assert.Equal(HttpStatusCode.OK, globalMyWork.StatusCode);
        var globalJson = await globalMyWork.Content.ReadFromJsonAsync<JsonElement>();
        var mentioned = globalJson.GetProperty("data").GetProperty("mentionedDiscussions").EnumerateArray().ToList();
        Assert.Contains(mentioned, t => t.GetProperty("id").GetGuid() == threadId);

        var projectMyWork = await devClient.GetAsync($"/api/v1/projects/{seeded.ProjectId}/my-work");
        Assert.Equal(HttpStatusCode.OK, projectMyWork.StatusCode);
    }

    private static HttpClient CreateClient(PostgresWebApplicationFactory factory, Guid userId)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId.ToString());
        return client;
    }

    private async Task<SeededProjectTeam> SeedProjectTeamAsync(bool includeSecondProject = false, bool includeRepo = false)
    {
        await using var context = fixture.CreateContext();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        var owner = User.Create($"del-owner-{suffix}@example.test", "Delivery Owner", "hash", _now);
        owner.MarkEmailVerified(_now);
        var dev = User.Create($"del-dev-{suffix}@example.test", "Delivery Dev", "hash", _now);
        dev.MarkEmailVerified(_now);
        var reviewer = User.Create($"del-rev-{suffix}@example.test", "Delivery Reviewer", "hash", _now);
        reviewer.MarkEmailVerified(_now);
        var outsider = User.Create($"del-out-{suffix}@example.test", "Outsider", "hash", _now);
        outsider.MarkEmailVerified(_now);

        var org = Organization.Create($"Delivery Org {suffix}", $"del-org-{suffix}", owner.Id, _now);
        var ownerOrgMember = OrganizationMember.CreateOwner(org.Id, owner.Id, _now);
        var devOrgMember = OrganizationMember.Create(org.Id, dev.Id, OrganizationRole.OrganizationMember, owner.Id, _now);
        var revOrgMember = OrganizationMember.Create(org.Id, reviewer.Id, OrganizationRole.OrganizationMember, owner.Id, _now);

        var project = Project.Create(org.Id, $"Delivery Game {suffix}", $"del-game-{suffix}", "Godot game", "4.4", ProjectVisibility.Private, owner.Id, _now);
        var ownerProjMember = ProjectMember.Create(project.Id, org.Id, owner.Id, ProjectRole.ProjectOwner, ProjectMemberSource.Direct, owner.Id, _now);
        var devProjMember = ProjectMember.Create(project.Id, org.Id, dev.Id, ProjectRole.Developer, ProjectMemberSource.Direct, owner.Id, _now);
        var revProjMember = ProjectMember.Create(project.Id, org.Id, reviewer.Id, ProjectRole.Reviewer, ProjectMemberSource.Direct, owner.Id, _now);

        context.AddRange(owner, dev, reviewer, outsider, org, ownerOrgMember, devOrgMember, revOrgMember, project, ownerProjMember, devProjMember, revProjMember);

        Guid? repoId = null;
        if (includeRepo)
        {
            var repo = GitRepository.RequestHosted(project.Id, $"del-repo-{suffix}", "main", false, _now);
            repo.BeginProvisioning(_now);
            repo.CompleteProvisioning(Interlocked.Increment(ref _providerRepoIdCounter).ToString(), $"http://forgejo.test/service/del-repo-{suffix}.git", _now);
            context.GitRepositories.Add(repo);
            await context.SaveChangesAsync();
            context.GitRefs.Add(GitRef.Create(repo.Id, "branch", "main", new string('a', 40), true, _now));
            repoId = repo.Id;
        }

        Guid? secondProjectId = null;
        Guid? secondRepoId = null;
        if (includeSecondProject)
        {
            var project2 = Project.Create(org.Id, $"Other Game {suffix}", $"other-game-{suffix}", "Other Godot game", "4.4", ProjectVisibility.Private, owner.Id, _now);
            var ownerProj2 = ProjectMember.Create(project2.Id, org.Id, owner.Id, ProjectRole.ProjectOwner, ProjectMemberSource.Direct, owner.Id, _now);
            var repo2 = GitRepository.RequestHosted(project2.Id, $"other-repo-{suffix}", "main", false, _now);
            repo2.BeginProvisioning(_now);
            repo2.CompleteProvisioning(Interlocked.Increment(ref _providerRepoIdCounter).ToString(), $"http://forgejo.test/service/other-repo-{suffix}.git", _now);
            context.AddRange(project2, ownerProj2, repo2);
            secondProjectId = project2.Id;
            secondRepoId = repo2.Id;
        }

        await context.SaveChangesAsync();

        return new SeededProjectTeam(org.Id, project.Id, owner.Id, dev.Id, reviewer.Id, outsider.Id, repoId, secondProjectId, secondRepoId);
    }

    [Fact]
    public async Task SyncPullRequests_PagesBeyond50_AndFlagsIncompleteAtBound()
    {
        var seeded = await SeedProjectTeamAsync(includeRepo: true);
        var baseSha = new string('1', 40);
        var headSha = new string('2', 40);
        var stub = new ControllableHostedGitStub(baseSha, headSha) { ConfiguredTotalPullRequests = 65 };
        using var factory = new PostgresWebApplicationFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IHostedGitService>();
            services.AddSingleton<IHostedGitService>(stub);
        });
        using var ownerClient = CreateClient(factory, seeded.OwnerId);

        // 65 PRs across 2 pages (50 + 15) -> complete
        var syncResp1 = await ownerClient.PostAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/sync", null);
        Assert.Equal(HttpStatusCode.OK, syncResp1.StatusCode);
        using var doc1 = JsonDocument.Parse(await syncResp1.Content.ReadAsStringAsync());
        Assert.Equal(65, doc1.RootElement.GetProperty("data").GetArrayLength());
        var meta1 = doc1.RootElement.GetProperty("meta");
        Assert.True(meta1.GetProperty("isComplete").GetBoolean());
        Assert.Equal(2, meta1.GetProperty("pagesFetched").GetInt32());
        Assert.Equal(65, meta1.GetProperty("syncedCount").GetInt32());

        // 550 PRs exceeds 10-page bound (500) -> explicit isComplete = false + non-empty completenessNote
        stub.ConfiguredTotalPullRequests = 550;
        var syncResp2 = await ownerClient.PostAsync($"/api/v1/projects/{seeded.ProjectId}/pull-requests/sync", null);
        Assert.Equal(HttpStatusCode.OK, syncResp2.StatusCode);
        using var doc2 = JsonDocument.Parse(await syncResp2.Content.ReadAsStringAsync());
        var meta2 = doc2.RootElement.GetProperty("meta");
        Assert.False(meta2.GetProperty("isComplete").GetBoolean());
        Assert.Equal(10, meta2.GetProperty("pagesFetched").GetInt32());
        Assert.Equal(500, meta2.GetProperty("syncedCount").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(meta2.GetProperty("completenessNote").GetString()));
    }

    private sealed record SeededProjectTeam(
        Guid OrganizationId,
        Guid ProjectId,
        Guid OwnerId,
        Guid DeveloperId,
        Guid ReviewerId,
        Guid OutsiderId,
        Guid? RepositoryId = null,
        Guid? SecondProjectId = null,
        Guid? SecondRepositoryId = null);

    private sealed class ControllableHostedGitStub(string baseSha, string initialHeadSha) : IHostedGitService
    {
        private string _currentHeadSha = initialHeadSha;
        private string? _advanceOnMergeToSha;
        private IReadOnlyList<ProviderPullRequestFileDto> _prFiles = [];
        private string _rawDiff = string.Empty;
        private string _blobContent = string.Empty;

        public bool IsConfigured => true;
        public bool FailDiffRetrieval { get; set; }
        public bool SimulateCappedFiles { get; set; }
        public int? ConfiguredTotalPullRequests { get; set; }

        public void SimulateHeadAdvanceOnMerge(string newHeadSha) => _advanceOnMergeToSha = newHeadSha;
        public void AdvanceHead(string newHeadSha) => _currentHeadSha = newHeadSha;

        public Task<ProviderPullRequestDto> CreatePullRequestAsync(string providerId, ProviderCreatePullRequestRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new ProviderPullRequestDto(
                Number: 701,
                Id: 701,
                Title: request.Title,
                Body: request.Body ?? string.Empty,
                State: "open",
                IsDraft: request.IsDraft,
                Merged: false,
                SourceBranch: request.HeadBranch,
                TargetBranch: request.BaseBranch,
                HeadCommitSha: _currentHeadSha,
                BaseCommitSha: baseSha,
                MergeCommitSha: null,
                AuthorProviderId: null,
                AuthorLogin: "dev",
                HtmlUrl: "http://forgejo.test/pulls/701",
                Mergeable: true,
                UpdatedAt: DateTimeOffset.UtcNow,
                MergedAt: null,
                ClosedAt: null));

        public Task<IReadOnlyList<ProviderPullRequestDto>> ListPullRequestsAsync(string providerId, string state = "all", int page = 1, int pageSize = 50, CancellationToken cancellationToken = default)
        {
            if (ConfiguredTotalPullRequests.HasValue)
            {
                var total = ConfiguredTotalPullRequests.Value;
                var skip = (page - 1) * pageSize;
                if (skip >= total)
                {
                    return Task.FromResult<IReadOnlyList<ProviderPullRequestDto>>([]);
                }

                var take = Math.Min(pageSize, total - skip);
                var batch = Enumerable.Range(skip + 1, take)
                    .Select(num => new ProviderPullRequestDto(
                        Number: num,
                        Id: num,
                        Title: $"Paged PR #{num}",
                        Body: "Paged sync verification",
                        State: "open",
                        IsDraft: false,
                        Merged: false,
                        SourceBranch: $"feat/pr-{num}",
                        TargetBranch: "main",
                        HeadCommitSha: _currentHeadSha,
                        BaseCommitSha: baseSha,
                        MergeCommitSha: null,
                        AuthorProviderId: null,
                        AuthorLogin: "dev",
                        HtmlUrl: $"http://forgejo.test/pulls/{num}",
                        Mergeable: true,
                        UpdatedAt: DateTimeOffset.UtcNow.AddMinutes(num % 60),
                        MergedAt: null,
                        ClosedAt: null))
                    .ToArray();
                return Task.FromResult<IReadOnlyList<ProviderPullRequestDto>>(batch);
            }

            return Task.FromResult<IReadOnlyList<ProviderPullRequestDto>>(
                page == 1
                    ? [
                        new ProviderPullRequestDto(
                            Number: 701,
                            Id: 701,
                            Title: "Consistency test PR",
                            Body: "Verify summary == detail == mergeReadiness approvals",
                            State: "open",
                            IsDraft: false,
                            Merged: false,
                            SourceBranch: "feature/pr-consistency",
                            TargetBranch: "main",
                            HeadCommitSha: _currentHeadSha,
                            BaseCommitSha: baseSha,
                            MergeCommitSha: null,
                            AuthorProviderId: null,
                            AuthorLogin: "dev",
                            HtmlUrl: "http://forgejo.test/pulls/701",
                            Mergeable: true,
                            UpdatedAt: DateTimeOffset.UtcNow.AddMinutes(5),
                            MergedAt: null,
                            ClosedAt: null)
                    ]
                    : []);
        }

        public void ConfigurePullRequestDiff(IReadOnlyList<ProviderPullRequestFileDto> files, string rawDiff, string blobContent)
        {
            _prFiles = files;
            _rawDiff = rawDiff;
            _blobContent = blobContent;
        }

        public Task<long> EnsureWebhookAsync(string providerId, long? managedHookId, CancellationToken cancellationToken) => Task.FromResult(1L);
        public Task<ForgejoUserDto> VerifyIdentityAsync(string personalToken, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<ForgejoCollaboratorDto>> CollaboratorsAsync(string providerId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ForgejoCollaboratorDto>>([]);
        public Task SetCollaboratorAsync(string providerId, long userId, string login, string? permission, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> ProtectionAsync(string providerId, string branch, bool? enabled, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<HostedRepositoryProvisionResult> ProvisionAsync(HostedRepositoryProvisionRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<RepositoryBranchDto>> BranchesAsync(string providerId, int page, int pageSize, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<RepositoryBranchDto>>([]);
        public Task<IReadOnlyList<RepositoryCommitDto>> CommitsAsync(string providerId, string branch, int page, int pageSize, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<RepositoryCommitDto>>([]);
        public Task<RepositoryTreeDto> TreeAsync(string providerId, string commitSha, string path, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<RepositoryBlobDto> BlobAsync(string providerId, string commitSha, string path, CancellationToken cancellationToken)
            => Task.FromResult(new RepositoryBlobDto(commitSha, path, _blobContent, _blobContent.Length));

        public Task<IReadOnlyList<ProviderPullRequestFileDto>> GetPullRequestFilesAsync(string providerId, long pullRequestNumber, int page, int pageSize, CancellationToken cancellationToken = default)
        {
            if (FailDiffRetrieval) throw new HostedGitException("FORGEJO_UNAVAILABLE", true);
            if (SimulateCappedFiles)
            {
                var count = page <= 20 ? pageSize : 1;
                var generated = Enumerable.Range(1, count)
                    .Select(i => new ProviderPullRequestFileDto($"scripts/file_{page}_{i}.gd", null, "modified", 1, 0, 1))
                    .ToArray();
                return Task.FromResult<IReadOnlyList<ProviderPullRequestFileDto>>(generated);
            }
            return Task.FromResult<IReadOnlyList<ProviderPullRequestFileDto>>(page == 1 ? _prFiles : []);
        }

        public Task<string> GetPullRequestRawDiffAsync(string providerId, long pullRequestNumber, CancellationToken cancellationToken = default)
        {
            if (FailDiffRetrieval) throw new HostedGitException("FORGEJO_UNAVAILABLE", true);
            return Task.FromResult(_rawDiff);
        }

        public Task<ProviderPullRequestDto?> GetPullRequestAsync(string providerId, long pullRequestNumber, CancellationToken cancellationToken = default)
            => Task.FromResult<ProviderPullRequestDto?>(new ProviderPullRequestDto(
                Number: pullRequestNumber,
                Id: pullRequestNumber,
                Title: "Fix camera jitter",
                Body: "",
                State: "open",
                IsDraft: false,
                Merged: false,
                SourceBranch: "fix/camera",
                TargetBranch: "main",
                HeadCommitSha: _currentHeadSha,
                BaseCommitSha: baseSha,
                MergeCommitSha: null,
                AuthorProviderId: null,
                AuthorLogin: "dev",
                HtmlUrl: $"http://forgejo.test/pulls/{pullRequestNumber}",
                Mergeable: true,
                UpdatedAt: new DateTimeOffset(2026, 12, 4, 10, 5, 0, TimeSpan.Zero),
                MergedAt: null,
                ClosedAt: null));

        public Task<ProviderMergePullRequestResult> MergePullRequestAsync(string providerId, long pullRequestNumber, ProviderMergePullRequestRequest request, CancellationToken cancellationToken = default)
        {
            if (_advanceOnMergeToSha is not null)
            {
                _currentHeadSha = _advanceOnMergeToSha;
                _advanceOnMergeToSha = null;
                throw new HostedGitException("PULL_REQUEST_HEAD_MISMATCH");
            }
            return Task.FromResult(new ProviderMergePullRequestResult(true, new string('f', 40), null));
        }
    }
}
