using System.Text.Json;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Delivery;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Delivery;

public sealed partial class DeliveryPlatformService
{
    public async Task<Result<PagedResult<PullRequestSummaryDto>>> ListPullRequestsAsync(
        Guid projectId, Guid actorId, string? state, string? branch, int page, int pageSize, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var query = db.PullRequests.AsNoTracking().Where(p => p.ProjectId == projectId);
        if (!string.IsNullOrWhiteSpace(state) && Enum.TryParse<PullRequestState>(state, true, out var parsedState))
            query = query.Where(p => p.State == parsedState);
        if (!string.IsNullOrWhiteSpace(branch))
            query = query.Where(p => p.SourceBranch == branch.Trim() || p.TargetBranch == branch.Trim());

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 50);
        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(p => p.State == PullRequestState.Open)
            .ThenByDescending(p => p.UpdatedAt)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .ToListAsync(ct);

        var items = await ProjectPullRequestSummariesAsync(projectId, rows, ct);
        return new PagedResult<PullRequestSummaryDto>(items, safePage, safeSize, total);
    }

    internal const int PrSyncPageSize = 50;
    internal const int MaxPrSyncPages = 10;

    public async Task<Result<PullRequestSyncResultDto>> SyncPullRequestsAsync(
        Guid projectId, Guid actorId, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.RepositorySync, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var repo = await db.GitRepositories.AsNoTracking()
            .FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
        if (repo is null)
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is not connected.");
        if (repo.Mode != RepositoryMode.InternalHosted || string.IsNullOrWhiteSpace(repo.HostedRepositoryId) || !hostedGit.IsConfigured)
            return ApplicationError.Conflict("HOSTED_WRITE_UNSUPPORTED", "Pull request synchronization requires a connected GodForge hosted repository.");

        var remotePrs = new List<ProviderPullRequestDto>();
        var seenNumbers = new HashSet<long>();
        var isComplete = true;
        var pagesFetched = 0;
        string? completenessNote = null;

        for (var page = 1; page <= MaxPrSyncPages; page++)
        {
            IReadOnlyList<ProviderPullRequestDto> batch;
            try
            {
                batch = await hostedGit.ListPullRequestsAsync(repo.HostedRepositoryId, "all", page, PrSyncPageSize, ct);
            }
            catch (HostedGitException ex)
            {
                if (page == 1)
                    return ApplicationError.Conflict(ex.Code, $"Could not synchronize pull requests from Forgejo ({ex.Code}).");

                isComplete = false;
                completenessNote = $"Stopped after page {pagesFetched} due to Forgejo provider error ({ex.Code}); synchronization is incomplete.";
                break;
            }

            pagesFetched = page;
            var addedThisPage = 0;
            foreach (var pr in batch)
            {
                if (seenNumbers.Add(pr.Number))
                {
                    remotePrs.Add(pr);
                    addedThisPage++;
                }
            }

            if (batch.Count < PrSyncPageSize || addedThisPage == 0)
            {
                isComplete = true;
                break;
            }

            if (page == MaxPrSyncPages)
            {
                isComplete = false;
                completenessNote = $"Reached the {MaxPrSyncPages * PrSyncPageSize} pull request sync page bound ({MaxPrSyncPages} pages); additional pull requests may exist in Forgejo.";
            }
        }

        var synced = new List<PullRequestProjection>();
        foreach (var remote in remotePrs)
        {
            var proj = await UpsertPullRequestProjectionAsync(projectId, repo, remote, null, ct, forceAuthoritative: true);
            synced.Add(proj);
        }

        await db.SaveChangesAsync(ct);
        foreach (var proj in synced)
        {
            await AutoLinkPullRequestWorkItemsAsync(projectId, repo.Id, proj, ct);
        }

        await PublishRealtimeAsync("pull_request.updated", projectId: projectId, ct: ct);
        var summaries = await ProjectPullRequestSummariesAsync(projectId, synced, ct);
        return new PullRequestSyncResultDto(summaries, isComplete, pagesFetched, MaxPrSyncPages, completenessNote);
    }

    public async Task<Result<PullRequestDetailDto>> GetPullRequestDetailAsync(
        Guid projectId, Guid actorId, Guid pullRequestId, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PULL_REQUEST_NOT_FOUND", ct);
        if (err is not null) return err;

        var pr = await db.PullRequests.FirstOrDefaultAsync(p => p.Id == pullRequestId && p.ProjectId == projectId, ct);
        if (pr is null) return ApplicationError.NotFound("PULL_REQUEST_NOT_FOUND", "Pull request was not found.");

        return await BuildPullRequestDetailAsync(projectId, pr, ct);
    }

    public async Task<Result<PullRequestDetailDto>> CreatePullRequestAsync(
        Guid projectId, Guid actorId, CreatePullRequestRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.PullRequestsCreate, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Trim().Length > 300)
            return ApplicationError.Validation("VALIDATION_ERROR", "Pull request title is required (1-300 chars).");
        if (string.IsNullOrWhiteSpace(request.SourceBranch) || string.IsNullOrWhiteSpace(request.TargetBranch))
            return ApplicationError.Validation("VALIDATION_ERROR", "SourceBranch and TargetBranch are required.");
        if (string.Equals(request.SourceBranch.Trim(), request.TargetBranch.Trim(), StringComparison.Ordinal))
            return ApplicationError.Validation("VALIDATION_ERROR", "Source branch and target branch must be different.");

        var repo = await db.GitRepositories.AsNoTracking()
            .FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
        if (repo is null)
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is not connected.");
        if (repo.Mode != RepositoryMode.InternalHosted || string.IsNullOrWhiteSpace(repo.HostedRepositoryId) || !hostedGit.IsConfigured)
            return ApplicationError.Conflict("HOSTED_WRITE_UNSUPPORTED", "Creating pull requests is only supported on GodForge hosted repositories.");

        ProviderPullRequestDto createdRemote;
        try
        {
            createdRemote = await hostedGit.CreatePullRequestAsync(
                repo.HostedRepositoryId,
                new ProviderCreatePullRequestRequest(request.Title.Trim(), request.Description, request.SourceBranch.Trim(), request.TargetBranch.Trim(), request.IsDraft),
                ct);
        }
        catch (HostedGitException ex)
        {
            return ApplicationError.Conflict(ex.Code, $"Forgejo rejected pull request creation ({ex.Code}).");
        }

        var pr = await UpsertPullRequestProjectionAsync(projectId, repo, createdRemote, actorId, ct);
        var now = clock.UtcNow;

        // Assign requested active eligible reviewers (never Viewers or non-members).
        var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
        var prTarget = new CanonicalNotificationCatalog.NotificationTargetDto("pull_request", orgId, projectId, pr.Id.ToString(), $"#{pr.ProviderPrNumber}");
        var notifiedReviewers = new List<Guid>();
        if (request.ReviewerUserIds is { Count: > 0 })
        {
            foreach (var revId in request.ReviewerUserIds.Distinct())
            {
                if (!await IsEligibleReviewerAsync(projectId, revId, ct))
                    continue;
                db.PullRequestReviewers.Add(PullRequestReviewer.Create(pr.Id, projectId, revId, actorId, now));
                if (revId != actorId)
                {
                    if (await SendAuthorizedNotificationAsync(
                        revId, projectId, "pr_review_requested",
                        $"Review requested on PR #{pr.ProviderPrNumber}",
                        pr.Title,
                        CanonicalNotificationCatalog.BuildCanonicalLink(prTarget) ?? $"/projects/{projectId}/pull-requests?pr={pr.Id}",
                        $"pr_review_req:{pr.Id:N}:{revId:N}",
                        actorId,
                        new Dictionary<string, string> { ["number"] = pr.ProviderPrNumber.ToString(), ["title"] = pr.Title },
                        prTarget,
                        "review_pr",
                        ct: ct))
                    {
                        notifiedReviewers.Add(revId);
                    }
                }
            }
        }

        // Link explicit finding keys onto branch finding states.
        if (request.FindingKeys is { Count: > 0 })
        {
            var keys = request.FindingKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).Distinct().ToList();
            var branchStates = await db.BranchFindingStates
                .Where(b => b.ProjectId == projectId && keys.Contains(b.StableFindingKey))
                .ToListAsync(ct);
            foreach (var bs in branchStates)
                bs.LinkFixContext(pr.HeadCommitSha, pr.Id, now);
        }

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.PullRequestCreated, "pull_request", pr.Id, "succeeded",
            new { pr.ProviderPrNumber, pr.SourceBranch, pr.TargetBranch, pr.HeadCommitSha }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.PullRequestCreated, "pull_request", pr.ProviderPrNumber.ToString(), ActivityStatus.Succeeded, correlationId, null, ct);

        await db.SaveChangesAsync(ct);

        // Link explicit + auto-detected work items.
        // Developers propose links as informational (IsDeliveryEvidence=false); only governance roles designate mandatory delivery evidence.
        await AutoLinkPullRequestWorkItemsAsync(projectId, repo.Id, pr, ct);
        if (request.WorkItemKeys is { Count: > 0 })
        {
            var canGovernLinks = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsManageGovernance, ct) ||
                                 await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAccept, ct);
            foreach (var key in request.WorkItemKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                await AddWorkItemGitLinkAsync(
                    projectId,
                    actorId,
                    key.Trim(),
                    new AddWorkItemGitLinkRequestDto(
                        "pull_request",
                        pr.SourceBranch,
                        pr.HeadCommitSha,
                        pr.Id,
                        IsDeliveryEvidence: canGovernLinks,
                        Reason: canGovernLinks ? "Designated as delivery evidence on pull request creation" : null),
                    correlationId,
                    ct);
            }
        }

        foreach (var revId in notifiedReviewers)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: revId, ct: ct);
        await PublishRealtimeAsync("pull_request.updated", projectId: projectId, ct: ct);

        return await BuildPullRequestDetailAsync(projectId, pr, ct);
    }

    public async Task<Result<PullRequestDetailDto>> AssignPullRequestReviewersAsync(
        Guid projectId, Guid actorId, Guid pullRequestId, IReadOnlyList<Guid> reviewerUserIds, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsSelectReviewer, "PULL_REQUEST_NOT_FOUND", ct);
        if (err is not null) return err;

        var pr = await db.PullRequests.FirstOrDefaultAsync(p => p.Id == pullRequestId && p.ProjectId == projectId, ct);
        if (pr is null) return ApplicationError.NotFound("PULL_REQUEST_NOT_FOUND", "Pull request was not found.");

        var existing = await db.PullRequestReviewers.Where(r => r.PullRequestId == pr.Id).ToListAsync(ct);
        var existingByUser = existing.ToDictionary(r => r.UserId);
        var now = clock.UtcNow;
        var notified = new List<Guid>();

        var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
        var prTarget = new CanonicalNotificationCatalog.NotificationTargetDto("pull_request", orgId, projectId, pr.Id.ToString(), $"#{pr.ProviderPrNumber}");
        foreach (var userId in reviewerUserIds.Distinct())
        {
            if (!await IsEligibleReviewerAsync(projectId, userId, ct))
                return ApplicationError.Validation("VALIDATION_ERROR", "All assigned reviewers must be active project members with review permission.");

            if (existingByUser.TryGetValue(userId, out var current))
            {
                if (current.Status == PullRequestReviewerStatus.NeedsReassignment)
                    current.ResetToPending(now);
            }
            else
            {
                db.PullRequestReviewers.Add(PullRequestReviewer.Create(pr.Id, projectId, userId, actorId, now));
                if (userId != actorId)
                {
                    if (await SendAuthorizedNotificationAsync(
                        userId, projectId, "pr_review_requested",
                        $"Review requested on PR #{pr.ProviderPrNumber}",
                        pr.Title,
                        CanonicalNotificationCatalog.BuildCanonicalLink(prTarget) ?? $"/projects/{projectId}/pull-requests?pr={pr.Id}",
                        $"pr_review_req:{pr.Id:N}:{userId:N}:{now:yyyyMMddHH}",
                        actorId,
                        new Dictionary<string, string> { ["number"] = pr.ProviderPrNumber.ToString(), ["title"] = pr.Title },
                        prTarget,
                        "review_pr",
                        ct: ct))
                    {
                        notified.Add(userId);
                    }
                }
            }
        }

        await db.SaveChangesAsync(ct);
        foreach (var uid in notified)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: uid, ct: ct);
        await PublishRealtimeAsync("pull_request.updated", projectId: projectId, ct: ct);

        return await BuildPullRequestDetailAsync(projectId, pr, ct);
    }

    public async Task<Result<PullRequestDetailDto>> SubmitPullRequestReviewAsync(
        Guid projectId, Guid actorId, Guid pullRequestId, SubmitPullRequestReviewRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.ReviewsCreate, "PULL_REQUEST_NOT_FOUND", ct);
        if (err is not null) return err;

        var decision = (request.Decision ?? string.Empty).Trim().ToLowerInvariant().Replace("-", "_") switch
        {
            "approve" or "approved" => PullRequestReviewDecision.Approve,
            "request_changes" or "requestchanges" => PullRequestReviewDecision.RequestChanges,
            "comment" => PullRequestReviewDecision.Comment,
            _ => (PullRequestReviewDecision?)null
        };
        if (decision is null)
            return ApplicationError.Validation("VALIDATION_ERROR", "Review decision must be comment, approve, or request_changes.");

        if (decision == PullRequestReviewDecision.Approve && !await HasDeliveryPermissionAsync(actorId, projectId, Permissions.ReviewsApprove, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to approve pull requests.");

        var expectedHeadSha = request.ExpectedHeadCommitSha?.Trim();
        if (string.IsNullOrWhiteSpace(expectedHeadSha))
            return ApplicationError.Validation("PULL_REQUEST_HEAD_SHA_REQUIRED", "ExpectedHeadCommitSha is required to bind a code review to the viewed commit.");

        var pr = await db.PullRequests.FirstOrDefaultAsync(p => p.Id == pullRequestId && p.ProjectId == projectId, ct);
        if (pr is null) return ApplicationError.NotFound("PULL_REQUEST_NOT_FOUND", "Pull request was not found.");
        if (pr.State != PullRequestState.Open)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Cannot submit a review on a closed or merged pull request.");

        var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.Id == pr.RepositoryId, ct);
        if (repo is { Mode: RepositoryMode.InternalHosted } && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured)
        {
            try
            {
                var latest = await hostedGit.GetPullRequestAsync(repo.HostedRepositoryId, pr.ProviderPrNumber, ct);
                if (latest is not null)
                {
                    var headChanged = pr.ApplyProviderState(
                        latest.Title, latest.Body, ParsePrState(latest.State, latest.Merged), latest.IsDraft,
                        latest.SourceBranch, latest.TargetBranch, latest.HeadCommitSha, latest.BaseCommitSha,
                        latest.MergeCommitSha, MapMergeable(latest.Mergeable), latest.HtmlUrl,
                        latest.UpdatedAt, latest.MergedAt, latest.ClosedAt, clock.UtcNow, forceAuthoritative: true);
                    if (headChanged)
                        await InvalidateStaleApprovalsAsync(projectId, pr, ct);
                    if (headChanged || pr.State != PullRequestState.Open)
                        await db.SaveChangesAsync(ct);
                    if (pr.State != PullRequestState.Open)
                        return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "Cannot submit a review on a closed or merged pull request.");
                }
            }
            catch (HostedGitException)
            {
                // Fall back to locally synchronized head SHA comparison when provider lookup is temporarily unavailable.
            }
        }

        if (!string.Equals(expectedHeadSha, pr.HeadCommitSha, StringComparison.OrdinalIgnoreCase))
            return ApplicationError.Conflict("PULL_REQUEST_HEAD_CHANGED", "Pull request head commit changed while you were reviewing. Reload the latest diff and review again.");

        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        if (decision == PullRequestReviewDecision.Approve && policy.PreventSelfApproval && pr.AuthorUserId == actorId)
            return ApplicationError.Forbidden("PULL_REQUEST_SELF_APPROVAL_FORBIDDEN", "Project review policy prohibits authors from approving their own pull requests.");

        var requiredRoles = DeserializeStringList(policy.RequiredReviewerRolesJson);
        if (decision == PullRequestReviewDecision.Approve && requiredRoles.Count > 0)
        {
            var memberRole = await db.ProjectMembers.AsNoTracking()
                .Where(m => m.ProjectId == projectId && m.UserId == actorId && m.Status == MembershipStatus.Active)
                .Select(m => m.Role.ToString())
                .FirstOrDefaultAsync(ct);
            if (memberRole is null || !requiredRoles.Any(r => string.Equals(r, memberRole, StringComparison.OrdinalIgnoreCase)))
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", $"Approval requires one of the configured reviewer roles: {string.Join(", ", requiredRoles)}.");
        }

        long? providerReviewId = null;
        if (repo is { Mode: RepositoryMode.InternalHosted } && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured)
        {
            try
            {
                var providerEvent = decision switch
                {
                    PullRequestReviewDecision.Approve => "APPROVED",
                    PullRequestReviewDecision.RequestChanges => "REQUEST_CHANGES",
                    _ => "COMMENT"
                };
                providerReviewId = await hostedGit.SubmitPullRequestReviewAsync(
                    repo.HostedRepositoryId,
                    pr.ProviderPrNumber,
                    new ProviderSubmitReviewRequest(providerEvent, request.Body, pr.HeadCommitSha),
                    ct);
            }
            catch (HostedGitException)
            {
                // Local review bound to exact head SHA still records cleanly; sync state reflects provider divergence if needed.
            }
        }

        var now = clock.UtcNow;
        var review = PullRequestReview.Create(pr.Id, projectId, actorId, decision.Value, pr.HeadCommitSha, request.Body, providerReviewId, now);
        db.PullRequestReviews.Add(review);

        var reviewerEntry = await db.PullRequestReviewers.FirstOrDefaultAsync(r => r.PullRequestId == pr.Id && r.UserId == actorId, ct);
        if (reviewerEntry is null)
        {
            reviewerEntry = PullRequestReviewer.Create(pr.Id, projectId, actorId, actorId, now);
            db.PullRequestReviewers.Add(reviewerEntry);
        }
        reviewerEntry.RecordDecision(decision.Value, now);

        // Record code review contribution for profile analytics.
        var contribKey = $"pr_review:{pr.Id:N}:{review.Id:N}";
        db.Contributions.Add(Contribution.Create(actorId, projectId, pr.RepositoryId, "code_review", "godforge", contribKey, now, "godforge_actor_authenticated", now, "godforge"));

        var authorNotified = false;
        if (pr.AuthorUserId.HasValue && pr.AuthorUserId.Value != actorId)
        {
            var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
            var prTarget = new CanonicalNotificationCatalog.NotificationTargetDto("pull_request", orgId, projectId, pr.Id.ToString(), $"#{pr.ProviderPrNumber}");
            var eventType = decision switch
            {
                PullRequestReviewDecision.Approve => "pr_approved",
                PullRequestReviewDecision.RequestChanges => "pr_changes_requested",
                _ => "pr_review_submitted"
            };
            var title = decision switch
            {
                PullRequestReviewDecision.Approve => $"PR #{pr.ProviderPrNumber} approved",
                PullRequestReviewDecision.RequestChanges => $"Changes requested on PR #{pr.ProviderPrNumber}",
                _ => $"New review comment on PR #{pr.ProviderPrNumber}"
            };
            authorNotified = await SendAuthorizedNotificationAsync(
                pr.AuthorUserId.Value,
                projectId,
                eventType,
                title,
                request.Body ?? pr.Title,
                CanonicalNotificationCatalog.BuildCanonicalLink(prTarget) ?? $"/projects/{projectId}/pull-requests?pr={pr.Id}",
                $"pr_review:{review.Id:N}",
                actorId,
                new Dictionary<string, string> { ["number"] = pr.ProviderPrNumber.ToString(), ["title"] = pr.Title },
                prTarget,
                decision == PullRequestReviewDecision.RequestChanges ? "address_changes" : "open_pr",
                ct: ct);
        }

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.PullRequestReviewed, "pull_request", pr.Id, "succeeded",
            new { pr.ProviderPrNumber, decision = decision.Value.ToString(), pr.HeadCommitSha }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.PullRequestReviewed, "pull_request", pr.ProviderPrNumber.ToString(), ActivityStatus.Succeeded, correlationId, null, ct);

        await db.SaveChangesAsync(ct);
        if (authorNotified && pr.AuthorUserId.HasValue)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: pr.AuthorUserId.Value, ct: ct);

        await PublishRealtimeAsync("pull_request.updated", projectId: projectId, ct: ct);

        return await BuildPullRequestDetailAsync(projectId, pr, ct);
    }

    public async Task<Result<PullRequestDetailDto>> MergePullRequestAsync(
        Guid projectId, Guid actorId, Guid pullRequestId, MergePullRequestRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.PullRequestsMerge, "PULL_REQUEST_NOT_FOUND", ct);
        if (err is not null) return err;

        var pr = await db.PullRequests.FirstOrDefaultAsync(p => p.Id == pullRequestId && p.ProjectId == projectId, ct);
        if (pr is null) return ApplicationError.NotFound("PULL_REQUEST_NOT_FOUND", "Pull request was not found.");
        if (pr.State != PullRequestState.Open)
            return ApplicationError.Conflict("PULL_REQUEST_MERGE_BLOCKED", $"Pull request #{pr.ProviderPrNumber} is already {pr.State.ToString().ToLowerInvariant()}.");

        var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.Id == pr.RepositoryId, ct);
        if (repo is null || repo.Mode != RepositoryMode.InternalHosted || string.IsNullOrWhiteSpace(repo.HostedRepositoryId) || !hostedGit.IsConfigured)
            return ApplicationError.Conflict("HOSTED_WRITE_UNSUPPORTED", "Merging is only supported on GodForge hosted repositories backed by Forgejo.");

        // Reconcile latest provider state right before evaluating merge gates — fail closed if provider state is missing or unavailable (Section 4).
        ProviderPullRequestDto? latest;
        try
        {
            latest = await hostedGit.GetPullRequestAsync(repo.HostedRepositoryId, pr.ProviderPrNumber, ct);
        }
        catch (HostedGitException ex)
        {
            pr.MarkSyncState(ProviderSyncState.ReconciliationRequired, ex.Code, clock.UtcNow);
            await db.SaveChangesAsync(ct);
            return ApplicationError.Conflict(ex.Code, "Could not verify latest pull request state from Forgejo before merging.");
        }

        if (latest is null)
        {
            pr.MarkSyncState(ProviderSyncState.ReconciliationRequired, "REPOSITORY_PROVIDER_NOT_FOUND", clock.UtcNow);
            await db.SaveChangesAsync(ct);
            return ApplicationError.Conflict("PULL_REQUEST_MERGE_BLOCKED", "Pull request state is unavailable on Forgejo; refusing to merge blindly.");
        }

        // If the provider already merged this PR (e.g. recovered from prior local DB write failure), reconcile idempotently without duplicate merge!
        if (latest.Merged)
        {
            pr.RecordProviderMerged(actorId, latest.MergeCommitSha, latest.MergedAt ?? clock.UtcNow);
            await db.SaveChangesAsync(ct);
            await PublishRealtimeAsync("pull_request.updated", projectId: projectId, ct: ct);
            return await BuildPullRequestDetailAsync(projectId, pr, ct);
        }

        var headChanged = pr.ApplyProviderState(
            latest.Title, latest.Body, ParsePrState(latest.State, latest.Merged), latest.IsDraft,
            latest.SourceBranch, latest.TargetBranch, latest.HeadCommitSha, latest.BaseCommitSha,
            latest.MergeCommitSha, MapMergeable(latest.Mergeable), latest.HtmlUrl,
            latest.UpdatedAt, latest.MergedAt, latest.ClosedAt, clock.UtcNow, forceAuthoritative: true);
        if (headChanged)
        {
            await InvalidateStaleApprovalsAsync(projectId, pr, ct);
        }
        await db.SaveChangesAsync(ct);

        // Enforce explicit head SHA binding if caller supplied ExpectedHeadCommitSha (prevents merging an unreviewed push).
        if (!string.IsNullOrWhiteSpace(request.ExpectedHeadCommitSha) &&
            !string.Equals(request.ExpectedHeadCommitSha.Trim(), pr.HeadCommitSha, StringComparison.OrdinalIgnoreCase))
        {
            return ApplicationError.Conflict(
                "PULL_REQUEST_HEAD_MISMATCH",
                $"Pull request head moved to {pr.HeadCommitSha[..Math.Min(8, pr.HeadCommitSha.Length)]}; review the new commit before merging.");
        }

        var detail = await BuildPullRequestDetailAsync(projectId, pr, ct);
        if (!detail.MergeReadiness.CanMerge)
        {
            return ApplicationError.Conflict(
                "PULL_REQUEST_MERGE_BLOCKED",
                "Merge blocked: " + string.Join("; ", detail.MergeReadiness.BlockerReasons));
        }

        // Execute real conditional merge against Forgejo pinned to exact reviewed HeadCommitSha — NEVER fake a merge in PostgreSQL.
        var pinnedHeadSha = pr.HeadCommitSha;
        ProviderMergePullRequestResult mergeOutcome;
        try
        {
            mergeOutcome = await hostedGit.MergePullRequestAsync(
                repo.HostedRepositoryId,
                pr.ProviderPrNumber,
                new ProviderMergePullRequestRequest(request.MergeMethod, request.MergeTitle, request.MergeMessage, request.DeleteSourceBranch, pinnedHeadSha),
                ct);
        }
        catch (HostedGitException ex) when (ex.Code == "PULL_REQUEST_HEAD_MISMATCH")
        {
            // Head changed concurrently in Forgejo during merge preparation — reconcile and invalidate stale approvals!
            try
            {
                var afterRace = await hostedGit.GetPullRequestAsync(repo.HostedRepositoryId, pr.ProviderPrNumber, ct);
                if (afterRace is not null)
                {
                    var moved = pr.ApplyProviderState(
                        afterRace.Title, afterRace.Body, ParsePrState(afterRace.State, afterRace.Merged), afterRace.IsDraft,
                        afterRace.SourceBranch, afterRace.TargetBranch, afterRace.HeadCommitSha, afterRace.BaseCommitSha,
                        afterRace.MergeCommitSha, MapMergeable(afterRace.Mergeable), afterRace.HtmlUrl,
                        afterRace.UpdatedAt, afterRace.MergedAt, afterRace.ClosedAt, clock.UtcNow, forceAuthoritative: true);
                    if (moved) await InvalidateStaleApprovalsAsync(projectId, pr, ct);
                }
            }
            catch (HostedGitException) { pr.MarkSyncState(ProviderSyncState.ReconciliationRequired, ex.Code, clock.UtcNow); }
            await db.SaveChangesAsync(ct);
            return ApplicationError.Conflict("PULL_REQUEST_HEAD_MISMATCH", "Pull request head changed during merge preparation; unreviewed commits were NOT merged. Stale approvals have been invalidated.");
        }
        catch (HostedGitException ex)
        {
            pr.MarkSyncState(ProviderSyncState.ReconciliationRequired, ex.Code, clock.UtcNow);
            await db.SaveChangesAsync(ct);
            return ApplicationError.Conflict("PULL_REQUEST_MERGE_BLOCKED", $"Forgejo rejected merge ({ex.Code}).");
        }

        var now = clock.UtcNow;
        var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
        var mergeNotified = false;

        async Task ApplyLocalMergeStateAsync(PullRequestProjection targetPr)
        {
            targetPr.RecordProviderMerged(actorId, mergeOutcome.MergeCommitSha, now);

            // Update linked branch finding states with the PR merge commit reference (does NOT falsely mark target branch verified fixed until analyzed!).
            var linkedFindings = await db.BranchFindingStates
                .Where(b => b.ProjectId == projectId && b.LinkedPullRequestId == targetPr.Id)
                .ToListAsync(ct);
            foreach (var bf in linkedFindings)
                bf.LinkFixContext(mergeOutcome.MergeCommitSha ?? targetPr.HeadCommitSha, targetPr.Id, now);

            if (targetPr.AuthorUserId.HasValue && targetPr.AuthorUserId.Value != actorId)
            {
                var prTarget = new CanonicalNotificationCatalog.NotificationTargetDto("pull_request", orgId, projectId, targetPr.Id.ToString(), $"#{targetPr.ProviderPrNumber}");
                mergeNotified = await SendAuthorizedNotificationAsync(
                    targetPr.AuthorUserId.Value,
                    projectId,
                    "pr_merged",
                    $"PR #{targetPr.ProviderPrNumber} merged into {targetPr.TargetBranch}",
                    targetPr.Title,
                    CanonicalNotificationCatalog.BuildCanonicalLink(prTarget) ?? $"/projects/{projectId}/pull-requests?pr={targetPr.Id}",
                    $"pr_merged:{targetPr.Id:N}",
                    actorId,
                    new Dictionary<string, string> { ["number"] = targetPr.ProviderPrNumber.ToString(), ["title"] = targetPr.Title, ["branch"] = targetPr.TargetBranch },
                    prTarget,
                    "open_pr",
                    ct: ct);
            }

            await audit.WriteAuditAsync(actorId, projectId, ActivityActions.PullRequestMerged, "pull_request", targetPr.Id, "succeeded",
                new { targetPr.ProviderPrNumber, targetPr.SourceBranch, targetPr.TargetBranch, reviewedHeadSha = pinnedHeadSha, mergeCommitSha = targetPr.MergeCommitSha, request.MergeMethod }, ct);
            await activity.WriteAsync(projectId, actorId, ActivityActions.PullRequestMerged, "pull_request", targetPr.ProviderPrNumber.ToString(), ActivityStatus.Succeeded, correlationId, null, ct);
        }

        await ApplyLocalMergeStateAsync(pr);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Forgejo frequently dispatches the pull_request merged webhook while MergePullRequestAsync is still returning,
            // advancing PullRequestProjection.Version concurrently. Reload on a clean tracker and persist once with the latest row version.
            db.ChangeTracker.Clear();
            var reloaded = await db.PullRequests.FirstOrDefaultAsync(p => p.Id == pr.Id, ct);
            if (reloaded is null)
                return ApplicationError.Conflict("FORGEJO_RECONCILIATION_INCOMPLETE", "Pull request merged in Forgejo; local state has been queued for reconciliation.");

            mergeNotified = false;
            await ApplyLocalMergeStateAsync(reloaded);
            try
            {
                await db.SaveChangesAsync(ct);
                pr = reloaded;
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                var fallback = await db.PullRequests.FirstOrDefaultAsync(p => p.Id == pr.Id, ct);
                if (fallback is not null)
                {
                    fallback.RecordProviderMerged(actorId, mergeOutcome.MergeCommitSha, now);
                    fallback.MarkSyncState(ProviderSyncState.ReconciliationRequired, "LOCAL_MERGE_PERSIST_RETRY", now);
                    await db.SaveChangesAsync(ct);
                }
                return ApplicationError.Conflict("FORGEJO_RECONCILIATION_INCOMPLETE", "Pull request merged in Forgejo; local state has been queued for reconciliation.");
            }
        }
        catch (DbUpdateException)
        {
            // Provider merge already succeeded; mark reconciliation required on a clean tracker so subsequent sync reconciles without duplicate merge.
            db.ChangeTracker.Clear();
            var reloaded = await db.PullRequests.FirstOrDefaultAsync(p => p.Id == pr.Id, ct);
            if (reloaded is not null)
            {
                reloaded.RecordProviderMerged(actorId, mergeOutcome.MergeCommitSha, now);
                reloaded.MarkSyncState(ProviderSyncState.ReconciliationRequired, "LOCAL_MERGE_PERSIST_RETRY", now);
                await db.SaveChangesAsync(ct);
            }
            return ApplicationError.Conflict("FORGEJO_RECONCILIATION_INCOMPLETE", "Pull request merged in Forgejo; local state has been queued for reconciliation.");
        }

        if (mergeNotified && pr.AuthorUserId.HasValue)
            await PublishRealtimeAsync("notification.created", projectId: projectId, userId: pr.AuthorUserId.Value, ct: ct);
        await PublishRealtimeAsync("pull_request.updated", projectId: projectId, ct: ct);

        return await BuildPullRequestDetailAsync(projectId, pr, ct);
    }

    public async Task HandlePullRequestWebhookAsync(
        Guid projectId, Guid repositoryId, string eventType, string rawPayloadJson, string correlationId, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawPayloadJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("pull_request", out var prEl) || prEl.ValueKind != JsonValueKind.Object)
                return;

            var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.Id == repositoryId && r.ProjectId == projectId, ct);
            if (repo is null) return;

            var number = prEl.GetProperty("number").GetInt64();
            var id = prEl.TryGetProperty("id", out var idp) && idp.TryGetInt64(out var parsedId) ? parsedId : number;
            var title = prEl.TryGetProperty("title", out var tp) ? tp.GetString() ?? string.Empty : string.Empty;
            var body = prEl.TryGetProperty("body", out var bp) ? bp.GetString() ?? string.Empty : string.Empty;
            var merged = prEl.TryGetProperty("merged", out var mp) && mp.ValueKind == JsonValueKind.True;
            var stateStr = prEl.TryGetProperty("state", out var sp) ? sp.GetString() ?? "open" : "open";
            var isDraft = (prEl.TryGetProperty("draft", out var dp) && dp.ValueKind == JsonValueKind.True) || title.StartsWith("WIP:", StringComparison.OrdinalIgnoreCase);

            var head = prEl.GetProperty("head");
            var @base = prEl.GetProperty("base");
            var sourceBranch = head.GetProperty("ref").GetString() ?? string.Empty;
            var headSha = head.GetProperty("sha").GetString() ?? string.Empty;
            var targetBranch = @base.GetProperty("ref").GetString() ?? string.Empty;
            var baseSha = @base.GetProperty("sha").GetString() ?? string.Empty;
            var mergeSha = prEl.TryGetProperty("merge_commit_sha", out var msp) && msp.ValueKind == JsonValueKind.String ? msp.GetString() : null;
            var htmlUrl = prEl.TryGetProperty("html_url", out var hup) ? hup.GetString() : null;
            bool? mergeable = prEl.TryGetProperty("mergeable", out var mgp) && mgp.ValueKind is JsonValueKind.True or JsonValueKind.False ? mgp.GetBoolean() : null;

            long? authorProviderId = null;
            string? authorLogin = null;
            if (prEl.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object)
            {
                if (u.TryGetProperty("id", out var uid) && uid.TryGetInt64(out var parsedUid) && parsedUid > 0) authorProviderId = parsedUid;
                if (u.TryGetProperty("login", out var ulog)) authorLogin = ulog.GetString();
            }

            DateTimeOffset? webhookUpdatedAt = prEl.TryGetProperty("updated_at", out var uap) && uap.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(uap.GetString(), out var parsedWebhookUa) ? parsedWebhookUa : null;
            DateTimeOffset? webhookMergedAt = prEl.TryGetProperty("merged_at", out var map) && map.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(map.GetString(), out var parsedWebhookMa) ? parsedWebhookMa : (merged ? clock.UtcNow : null);

            var remoteDto = new ProviderPullRequestDto(
                number, id, title, body, merged ? "merged" : stateStr, isDraft, merged,
                sourceBranch, targetBranch, headSha, baseSha, mergeSha,
                authorProviderId, authorLogin, htmlUrl, mergeable, webhookUpdatedAt, webhookMergedAt, null);

            var proj = await UpsertPullRequestProjectionAsync(projectId, repo, remoteDto, null, ct);
            await db.SaveChangesAsync(ct);

            await AutoLinkPullRequestWorkItemsAsync(projectId, repositoryId, proj, ct);
            await PublishRealtimeAsync("pull_request.updated", projectId: projectId, ct: ct);
        }
        catch (JsonException) { }
    }

    private async Task<PullRequestProjection> UpsertPullRequestProjectionAsync(
        Guid projectId, GitRepository repo, ProviderPullRequestDto remote, Guid? fallbackAuthorUserId, CancellationToken ct, bool forceAuthoritative = false)
    {
        var now = clock.UtcNow;
        Guid? resolvedAuthor = fallbackAuthorUserId;
        if (!resolvedAuthor.HasValue && remote.AuthorProviderId is > 0)
        {
            resolvedAuthor = await db.ForgejoIdentities.AsNoTracking()
                .Where(f => f.ProviderUserId == remote.AuthorProviderId.Value && f.Status == ForgejoIdentityStatus.Ready)
                .Select(f => (Guid?)f.UserId)
                .FirstOrDefaultAsync(ct);
        }

        var existing = await db.PullRequests.FirstOrDefaultAsync(p => p.RepositoryId == repo.Id && p.ProviderPrNumber == remote.Number, ct);
        var prState = ParsePrState(remote.State, remote.Merged);
        var mergeable = MapMergeable(remote.Mergeable);

        if (existing is null)
        {
            var created = PullRequestProjection.Create(
                projectId, repo.Id, remote.Number, remote.Id, remote.Title, remote.Body,
                prState, remote.IsDraft, remote.SourceBranch, remote.TargetBranch,
                remote.HeadCommitSha, remote.BaseCommitSha, remote.MergeCommitSha,
                resolvedAuthor, remote.AuthorLogin, remote.HtmlUrl, mergeable, remote.UpdatedAt, now);
            db.PullRequests.Add(created);
            return created;
        }

        var headChanged = existing.ApplyProviderState(
            remote.Title, remote.Body, prState, remote.IsDraft, remote.SourceBranch, remote.TargetBranch,
            remote.HeadCommitSha, remote.BaseCommitSha, remote.MergeCommitSha, mergeable, remote.HtmlUrl,
            remote.UpdatedAt, remote.MergedAt, remote.ClosedAt, now, forceAuthoritative: forceAuthoritative);

        if (headChanged)
        {
            await InvalidateStaleApprovalsAsync(projectId, existing, ct);
        }

        return existing;
    }

    private async Task InvalidateStaleApprovalsAsync(Guid projectId, PullRequestProjection pr, CancellationToken ct)
    {
        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        if (!policy.InvalidateApprovalsOnPush) return;

        var now = clock.UtcNow;
        var priorApprovals = await db.PullRequestReviews
            .Where(r => r.PullRequestId == pr.Id && r.Decision == PullRequestReviewDecision.Approve && !r.IsStale && r.ReviewedHeadSha != pr.HeadCommitSha)
            .ToListAsync(ct);

        foreach (var rev in priorApprovals)
        {
            rev.Invalidate(pr.HeadCommitSha, now);
        }

        var approvedReviewers = await db.PullRequestReviewers
            .Where(r => r.PullRequestId == pr.Id && r.Status == PullRequestReviewerStatus.Approved)
            .ToListAsync(ct);
        foreach (var reviewer in approvedReviewers)
            reviewer.ResetToPending(now);
    }

    private async Task AutoLinkPullRequestWorkItemsAsync(Guid projectId, Guid repositoryId, PullRequestProjection pr, CancellationToken ct)
    {
        await AutoLinkGitArtifactAsync(projectId, repositoryId, "pull_request", pr.SourceBranch, pr.HeadCommitSha, pr.Id, "branch_name", pr.SourceBranch, ct);
        await AutoLinkGitArtifactAsync(projectId, repositoryId, "pull_request", pr.SourceBranch, pr.HeadCommitSha, pr.Id, "pr_title", pr.Title, ct);
        await AutoLinkGitArtifactAsync(projectId, repositoryId, "pull_request", pr.SourceBranch, pr.HeadCommitSha, pr.Id, "pr_description", pr.Description, ct);

        // Also scan ALL paginated PR commits so commit-message work item keys auto-link the PR as delivery evidence too.
        var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.Id == repositoryId, ct);
        if (repo is { Mode: RepositoryMode.InternalHosted } && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured)
        {
            try
            {
                var prCommitsResult = await FetchAllPullRequestCommitsAsync(repo.HostedRepositoryId, pr.ProviderPrNumber, ct);
                foreach (var c in prCommitsResult.Items)
                {
                    await AutoLinkGitArtifactAsync(projectId, repositoryId, "commit", pr.SourceBranch, c.Sha, null, "commit_message", c.Message, ct);
                    await AutoLinkGitArtifactAsync(projectId, repositoryId, "pull_request", pr.SourceBranch, pr.HeadCommitSha, pr.Id, "commit_message", c.Message, ct);
                }
            }
            catch (HostedGitException) { }
        }
    }

    private sealed record PagedRetrievalResult<T>(List<T> Items, bool IsComplete, int MaxItems);

    private async Task<PagedRetrievalResult<ProviderPullRequestFileDto>> FetchAllPullRequestFilesAsync(string providerId, long prNumber, CancellationToken ct)
    {
        const int pageSize = 100;
        const int maxPages = 20;
        var all = new List<ProviderPullRequestFileDto>();
        var isComplete = true;
        for (var page = 1; page <= maxPages; page++)
        {
            var batch = await hostedGit.GetPullRequestFilesAsync(providerId, prNumber, page, pageSize, ct);
            if (batch.Count == 0) break;
            all.AddRange(batch);
            if (batch.Count < pageSize) break;
            if (page == maxPages)
            {
                // Probe one item past the configured cap so we never misreport a truncated PR as complete.
                var extra = await hostedGit.GetPullRequestFilesAsync(providerId, prNumber, maxPages + 1, 1, ct);
                if (extra.Count > 0) isComplete = false;
            }
        }
        return new PagedRetrievalResult<ProviderPullRequestFileDto>(all, isComplete, maxPages * pageSize);
    }

    private async Task<PagedRetrievalResult<RepositoryCommitDto>> FetchAllPullRequestCommitsAsync(string providerId, long prNumber, CancellationToken ct)
    {
        const int pageSize = 100;
        const int maxPages = 20;
        var all = new List<RepositoryCommitDto>();
        var isComplete = true;
        for (var page = 1; page <= maxPages; page++)
        {
            var batch = await hostedGit.GetPullRequestCommitsAsync(providerId, prNumber, page, pageSize, ct);
            if (batch.Count == 0) break;
            all.AddRange(batch);
            if (batch.Count < pageSize) break;
            if (page == maxPages)
            {
                var extra = await hostedGit.GetPullRequestCommitsAsync(providerId, prNumber, maxPages + 1, 1, ct);
                if (extra.Count > 0) isComplete = false;
            }
        }
        return new PagedRetrievalResult<RepositoryCommitDto>(all, isComplete, maxPages * pageSize);
    }

    private sealed record CanonicalPrReviewEvaluation(
        int ValidApprovals,
        int ActiveChangeRequests,
        IReadOnlyList<PullRequestReview> LatestReviewsOnHead);

    private async Task<Dictionary<Guid, CanonicalPrReviewEvaluation>> EvaluateCanonicalPullRequestReviewsAsync(
        Guid projectId,
        ProjectDeliveryPolicy policy,
        IReadOnlyList<PullRequestProjection> prs,
        IReadOnlyDictionary<Guid, List<PullRequestReview>>? preloadedReviewsByPr,
        CancellationToken ct)
    {
        if (prs.Count == 0)
            return new Dictionary<Guid, CanonicalPrReviewEvaluation>();

        var prIds = prs.Select(p => p.Id).ToList();
        Dictionary<Guid, List<PullRequestReview>> reviewsByPr;
        if (preloadedReviewsByPr is not null)
        {
            reviewsByPr = preloadedReviewsByPr.ToDictionary(kv => kv.Key, kv => kv.Value);
        }
        else
        {
            reviewsByPr = (await db.PullRequestReviews.AsNoTracking()
                    .Where(r => r.ProjectId == projectId && prIds.Contains(r.PullRequestId))
                    .ToListAsync(ct))
                .GroupBy(r => r.PullRequestId)
                .ToDictionary(g => g.Key, g => g.ToList());
        }

        var project = await db.Projects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == projectId && p.DeletedAt == null, ct);

        var activeProjectMembers = project is null
            ? new Dictionary<Guid, ProjectRole>()
            : await (
                from pm in db.ProjectMembers.AsNoTracking()
                join om in db.OrganizationMembers.AsNoTracking()
                    on new { OrgId = project.OrganizationId, pm.UserId }
                    equals new { OrgId = om.OrganizationId, om.UserId }
                join u in db.Users.AsNoTracking() on pm.UserId equals u.Id
                where pm.ProjectId == projectId
                      && pm.Status == MembershipStatus.Active
                      && om.Status == MembershipStatus.Active
                      && u.Status == UserStatus.Active
                      && u.DeletedAt == null
                select new { pm.UserId, pm.Role }
            ).ToDictionaryAsync(x => x.UserId, x => x.Role, ct);

        var requiredRoles = DeserializeStringList(policy.RequiredReviewerRolesJson);

        bool IsAuthorizedApprover(Guid reviewerUserId)
        {
            if (!activeProjectMembers.TryGetValue(reviewerUserId, out var role))
                return false;
            if (!RolePermissions.GetPermissionsForRole(role).Contains(Permissions.ReviewsApprove))
                return false;
            if (requiredRoles.Count > 0 && !requiredRoles.Any(r => string.Equals(r, role.ToString(), StringComparison.OrdinalIgnoreCase)))
                return false;
            return true;
        }

        var result = new Dictionary<Guid, CanonicalPrReviewEvaluation>(prs.Count);
        foreach (var pr in prs)
        {
            var prReviews = reviewsByPr.GetValueOrDefault(pr.Id) ?? [];
            var latestByReviewer = prReviews
                .Where(r => !r.IsStale && string.Equals(r.ReviewedHeadSha, pr.HeadCommitSha, StringComparison.OrdinalIgnoreCase))
                .GroupBy(r => r.ReviewerUserId)
                .Select(g => g.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).First())
                .ToList();

            var validApprovals = latestByReviewer.Count(r =>
                r.Decision == PullRequestReviewDecision.Approve &&
                IsAuthorizedApprover(r.ReviewerUserId) &&
                (!policy.PreventSelfApproval || r.ReviewerUserId != pr.AuthorUserId));

            var activeChangeRequests = latestByReviewer.Count(r =>
                r.Decision == PullRequestReviewDecision.RequestChanges &&
                activeProjectMembers.ContainsKey(r.ReviewerUserId));

            result[pr.Id] = new CanonicalPrReviewEvaluation(validApprovals, activeChangeRequests, latestByReviewer);
        }

        return result;
    }

    private async Task<List<PullRequestSummaryDto>> ProjectPullRequestSummariesAsync(
        Guid projectId,
        IReadOnlyList<PullRequestProjection> rows,
        CancellationToken ct,
        ProjectDeliveryPolicy? existingPolicy = null,
        IReadOnlyDictionary<Guid, CanonicalPrReviewEvaluation>? precomputedEvaluations = null)
    {
        if (rows.Count == 0) return [];
        var prIds = rows.Select(r => r.Id).ToList();
        var names = await LoadUserNamesAsync(rows.Select(r => r.AuthorUserId), ct);

        var policy = existingPolicy ?? await GetOrCreatePolicyAsync(projectId, ct);
        var evaluations = precomputedEvaluations
            ?? await EvaluateCanonicalPullRequestReviewsAsync(projectId, policy, rows, null, ct);

        var threadCounts = await db.ReviewThreads.AsNoTracking()
            .Where(t => t.ProjectId == projectId && t.PullRequestId != null && prIds.Contains(t.PullRequestId.Value) && t.Status == ReviewThreadStatus.Open)
            .GroupBy(t => t.PullRequestId!.Value)
            .Select(g => new { PrId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.PrId, x => x.Count, ct);

        var workItemCounts = await db.WorkItemGitLinks.AsNoTracking()
            .Where(l => l.ProjectId == projectId && l.PullRequestId != null && prIds.Contains(l.PullRequestId.Value))
            .GroupBy(l => l.PullRequestId!.Value)
            .Select(g => new { PrId = g.Key, Count = g.Select(x => x.WorkItemId).Distinct().Count() })
            .ToDictionaryAsync(x => x.PrId, x => x.Count, ct);

        return rows.Select(p => new PullRequestSummaryDto(
            p.Id, p.ProjectId, p.RepositoryId, p.ProviderPrNumber, p.Title, p.State.ToString().ToLowerInvariant(),
            p.IsDraft, p.SourceBranch, p.TargetBranch, p.HeadCommitSha, p.BaseCommitSha, p.MergeCommitSha,
            p.AuthorUserId, p.AuthorUserId.HasValue ? names.GetValueOrDefault(p.AuthorUserId.Value) : null,
            p.AuthorExternalLogin, p.ProviderUrl, p.MergeableState.ToString().ToLowerInvariant(),
            p.SyncState.ToString().ToLowerInvariant(),
            evaluations.TryGetValue(p.Id, out var eval) ? eval.ValidApprovals : 0,
            threadCounts.GetValueOrDefault(p.Id, 0),
            workItemCounts.GetValueOrDefault(p.Id, 0),
            p.UpdatedAt, p.MergedAt)).ToList();
    }

    private async Task<PullRequestDetailDto> BuildPullRequestDetailAsync(Guid projectId, PullRequestProjection pr, CancellationToken ct)
    {
        var repo = await db.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.Id == pr.RepositoryId, ct);
        var providerWriteSupported = repo is { Mode: RepositoryMode.InternalHosted } && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured;

        // Refresh transient non-mergeable state directly from Forgejo (Forgejo computes mergeability asynchronously after push).
        if (providerWriteSupported && pr.State == PullRequestState.Open && pr.MergeableState != PullRequestMergeableState.Mergeable)
        {
            try
            {
                var livePr = await hostedGit.GetPullRequestAsync(repo!.HostedRepositoryId!, pr.ProviderPrNumber, ct);
                if (livePr is not null)
                {
                    var headChanged = pr.ApplyProviderState(
                        livePr.Title, livePr.Body, ParsePrState(livePr.State, livePr.Merged), livePr.IsDraft,
                        livePr.SourceBranch, livePr.TargetBranch, livePr.HeadCommitSha, livePr.BaseCommitSha, livePr.MergeCommitSha,
                        MapMergeable(livePr.Mergeable), livePr.HtmlUrl, livePr.UpdatedAt, livePr.MergedAt, livePr.ClosedAt,
                        clock.UtcNow, forceAuthoritative: true);
                    if (headChanged) await InvalidateStaleApprovalsAsync(projectId, pr, ct);
                    try
                    {
                        await db.SaveChangesAsync(ct);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        // Concurrent webhook/sync already persisted an updated projection; reload cleanly for read response.
                        db.ChangeTracker.Clear();
                        pr = await db.PullRequests.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pr.Id, ct) ?? pr;
                    }
                }
            }
            catch (HostedGitException) { }
        }

        var reviewers = await db.PullRequestReviewers.AsNoTracking().Where(r => r.PullRequestId == pr.Id).ToListAsync(ct);
        var reviews = await db.PullRequestReviews.AsNoTracking().Where(r => r.PullRequestId == pr.Id).OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).ToListAsync(ct);
        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var canonicalReviews = await EvaluateCanonicalPullRequestReviewsAsync(
            projectId,
            policy,
            [pr],
            new Dictionary<Guid, List<PullRequestReview>> { [pr.Id] = reviews },
            ct);
        var summary = (await ProjectPullRequestSummariesAsync(projectId, [pr], ct, policy, canonicalReviews)).Single();

        IReadOnlyList<ProviderPullRequestFileDto> files = [];
        IReadOnlyList<RepositoryCommitDto> commits = [];
        ParsedUnifiedDiffDto? diff = null;
        var filesComplete = true;
        var commitsComplete = true;
        int? maxRetrievedFiles = null;
        int? maxRetrievedCommits = null;
        var completenessNotes = new List<string>();

        if (providerWriteSupported)
        {
            try
            {
                var filesRes = await FetchAllPullRequestFilesAsync(repo!.HostedRepositoryId!, pr.ProviderPrNumber, ct);
                files = filesRes.Items;
                filesComplete = filesRes.IsComplete;
                maxRetrievedFiles = filesRes.MaxItems;
                if (!filesComplete)
                    completenessNotes.Add($"Changed files list reached the configured retrieval cap ({filesRes.MaxItems} files); additional files exist in Forgejo.");
            }
            catch (HostedGitException)
            {
                filesComplete = false;
                completenessNotes.Add("Changed files could not be retrieved from Forgejo; list is incomplete.");
            }

            try
            {
                var commitsRes = await FetchAllPullRequestCommitsAsync(repo!.HostedRepositoryId!, pr.ProviderPrNumber, ct);
                commits = commitsRes.Items;
                commitsComplete = commitsRes.IsComplete;
                maxRetrievedCommits = commitsRes.MaxItems;
                if (!commitsComplete)
                    completenessNotes.Add($"Commit history reached the configured retrieval cap ({commitsRes.MaxItems} commits); additional commits exist in Forgejo.");
            }
            catch (HostedGitException)
            {
                commitsComplete = false;
                completenessNotes.Add("Commit history could not be retrieved from Forgejo; list is incomplete.");
            }

            try
            {
                var rawDiff = await hostedGit.GetPullRequestRawDiffAsync(repo!.HostedRepositoryId!, pr.ProviderPrNumber, ct);
                diff = ReviewAnchorEvolutionEngine.ParseUnifiedDiff(pr.BaseCommitSha, pr.HeadCommitSha, rawDiff);
            }
            catch (HostedGitException) { }
        }

        var memberRoles = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.Status == MembershipStatus.Active)
            .ToDictionaryAsync(m => m.UserId, m => m.Role.ToString(), ct);
        var names = await LoadUserNamesAsync(reviewers.Select(r => (Guid?)r.UserId).Concat(reviews.Select(r => (Guid?)r.ReviewerUserId)), ct);

        var reviewerDtos = reviewers.Select(r => new PullRequestReviewerDto(
            r.UserId, names.GetValueOrDefault(r.UserId, "Member"),
            memberRoles.GetValueOrDefault(r.UserId, "Removed"), PullRequestReviewer.ToApiStatus(r.Status), r.RequestedAt, r.RespondedAt)).ToList();

        var reviewDtos = reviews.Select(r => new PullRequestReviewDto(
            r.Id, r.ReviewerUserId, names.GetValueOrDefault(r.ReviewerUserId, "Member"),
            r.Decision.ToString().ToLowerInvariant(), r.ReviewedHeadSha, r.Body,
            r.IsStale || !string.Equals(r.ReviewedHeadSha, pr.HeadCommitSha, StringComparison.OrdinalIgnoreCase),
            r.InvalidatedByCommitSha, r.InvalidatedAt, r.CreatedAt)).ToList();

        // Threads on this PR.
        var threads = await db.ReviewThreads.AsNoTracking()
            .Where(t => t.ProjectId == projectId && t.PullRequestId == pr.Id)
            .OrderByDescending(t => t.UpdatedAt)
            .ToListAsync(ct);
        var threadDtos = await ProjectThreadDtosAsync(projectId, threads, ct);

        // Linked work items & findings.
        var linkedWorkItemIds = await db.WorkItemGitLinks.AsNoTracking()
            .Where(l => l.ProjectId == projectId && l.PullRequestId == pr.Id)
            .Select(l => l.WorkItemId)
            .Distinct()
            .ToListAsync(ct);
        var linkedWorkItems = linkedWorkItemIds.Count == 0
            ? new List<WorkItemSummaryDto>()
            : await ProjectWorkItemSummariesAsync(projectId,
                await db.WorkItems.AsNoTracking().Where(w => linkedWorkItemIds.Contains(w.Id)).ToListAsync(ct), ct);

        var linkedFindingKeys = await db.BranchFindingStates.AsNoTracking()
            .Where(b => b.ProjectId == projectId && b.LinkedPullRequestId == pr.Id)
            .Select(b => b.StableFindingKey)
            .Distinct()
            .ToListAsync(ct);

        // Base vs Head deterministic static analysis comparison (Part 25).
        var analysis = await BuildPullRequestAnalysisComparisonAsync(projectId, pr, ct);

        // Evaluate merge readiness & explicit blocker reasons (Part 8) using the exact same canonical review evaluation.
        var mergeReadiness = await EvaluateMergeReadinessAsync(projectId, repo, pr, policy, canonicalReviews[pr.Id], threads, analysis, providerWriteSupported, ct);

        return new PullRequestDetailDto(
            summary,
            pr.Description,
            pr.LastSyncError,
            pr.LastSyncedAt,
            providerWriteSupported,
            reviewerDtos,
            reviewDtos,
            files,
            diff,
            commits,
            linkedWorkItems,
            linkedFindingKeys,
            threadDtos,
            analysis,
            mergeReadiness,
            filesComplete,
            commitsComplete,
            maxRetrievedFiles,
            maxRetrievedCommits,
            completenessNotes.Count > 0 ? string.Join(" ", completenessNotes) : null);
    }

    private async Task<PullRequestAnalysisComparisonDto> BuildPullRequestAnalysisComparisonAsync(
        Guid projectId, PullRequestProjection pr, CancellationToken ct)
    {
        var baseSnap = await db.RepositorySnapshots.AsNoTracking()
            .Where(s => s.RepositoryId == pr.RepositoryId && s.CommitHash == pr.BaseCommitSha)
            .OrderByDescending(s => s.CreatedAt).FirstOrDefaultAsync(ct);
        var headSnap = await db.RepositorySnapshots.AsNoTracking()
            .Where(s => s.RepositoryId == pr.RepositoryId && s.CommitHash == pr.HeadCommitSha)
            .OrderByDescending(s => s.CreatedAt).FirstOrDefaultAsync(ct);

        var baseReport = baseSnap is null ? null : await db.HealthReports.AsNoTracking()
            .Where(r => r.ProjectId == projectId && r.SnapshotId == baseSnap.Id)
            .OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct);
        var headReport = headSnap is null ? null : await db.HealthReports.AsNoTracking()
            .Where(r => r.ProjectId == projectId && r.SnapshotId == headSnap.Id)
            .OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct);

        if (headReport is null)
        {
            return new PullRequestAnalysisComparisonDto(
                baseReport is not null, false, pr.BaseCommitSha, pr.HeadCommitSha,
                baseReport?.Score, null, null, 0, 0, 0, 0, 0, 0, 0, false,
                "Head revision has not been analyzed yet. Trigger analysis on the PR head commit to evaluate static quality gates.",
                [], []);
        }

        var baseOccurrences = baseSnap is null ? [] : await db.FindingOccurrences.AsNoTracking()
            .Where(o => o.ProjectId == projectId && o.SnapshotId == baseSnap.Id && !o.IsSuppressed).ToListAsync(ct);
        var headOccurrences = await db.FindingOccurrences.AsNoTracking()
            .Where(o => o.ProjectId == projectId && o.SnapshotId == headSnap!.Id && !o.IsSuppressed).ToListAsync(ct);

        // Fallback to health_issues if occurrences were created before branch-aware upgrade.
        var baseKeys = baseOccurrences.Select(o => o.StableFindingKey).ToHashSet(StringComparer.Ordinal);
        var headKeys = headOccurrences.Select(o => o.StableFindingKey).ToHashSet(StringComparer.Ordinal);

        var newFindings = headOccurrences.Where(o => !baseKeys.Contains(o.StableFindingKey)).ToList();
        var resolvedFindings = baseOccurrences.Where(o => !headKeys.Contains(o.StableFindingKey)).ToList();
        var newCriticals = newFindings.Count(f => string.Equals(f.Severity, "critical", StringComparison.OrdinalIgnoreCase));

        var baseGraph = baseSnap is null ? null : await db.DependencyGraphSnapshots.AsNoTracking()
            .Where(g => g.ProjectId == projectId && g.SnapshotId == baseSnap.Id).OrderByDescending(g => g.CreatedAt).FirstOrDefaultAsync(ct);
        var headGraph = await db.DependencyGraphSnapshots.AsNoTracking()
            .Where(g => g.ProjectId == projectId && g.SnapshotId == headSnap!.Id).OrderByDescending(g => g.CreatedAt).FirstOrDefaultAsync(ct);

        var baseMeta = baseSnap is null ? null : await db.MetadataRuns.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.SnapshotId == baseSnap.Id).OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(ct);
        var headMeta = await db.MetadataRuns.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.SnapshotId == headSnap!.Id).OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(ct);

        var newCycles = Math.Max(0, (headGraph?.CycleCount ?? 0) - (baseGraph?.CycleCount ?? 0));
        var addedResources = Math.Max(0, ((headMeta?.SceneCount ?? 0) + (headMeta?.ResourceCount ?? 0)) - ((baseMeta?.SceneCount ?? 0) + (baseMeta?.ResourceCount ?? 0)));
        var removedResources = Math.Max(0, ((baseMeta?.SceneCount ?? 0) + (baseMeta?.ResourceCount ?? 0)) - ((headMeta?.SceneCount ?? 0) + (headMeta?.ResourceCount ?? 0)));
        var changedDeps = Math.Abs((headMeta?.DependencyCount ?? 0) - (baseMeta?.DependencyCount ?? 0));

        var policy = await GetOrCreatePolicyAsync(projectId, ct);
        var gatePassed = (!policy.BlockOnCriticalFindings || (headReport.CriticalCount == 0 && newCriticals == 0));

        var coverage = baseReport is null
            ? "Deterministic static analysis completed for head revision (base revision not analyzed; showing head findings). Potential impact is static only and does not prove runtime behavior."
            : "Deterministic static comparison between analyzed base and head revisions. Static checks do not execute Godot runtime code or replace functional acceptance.";

        return new PullRequestAnalysisComparisonDto(
            baseReport is not null,
            true,
            pr.BaseCommitSha,
            pr.HeadCommitSha,
            baseReport?.Score,
            headReport.Score,
            baseReport is not null ? headReport.Score - baseReport.Score : null,
            newFindings.Count,
            newCriticals,
            resolvedFindings.Count,
            newCycles,
            addedResources,
            removedResources,
            changedDeps,
            gatePassed,
            coverage,
            newFindings.Take(20).Select(f => $"[{f.Severity}] {f.RuleCode}: {f.Message}").ToList(),
            resolvedFindings.Take(20).Select(f => $"[{f.Severity}] {f.RuleCode}: {f.Message}").ToList());
    }

    private async Task<PullRequestMergeReadinessDto> EvaluateMergeReadinessAsync(
        Guid projectId,
        GitRepository? repo,
        PullRequestProjection pr,
        ProjectDeliveryPolicy policy,
        CanonicalPrReviewEvaluation reviewEvaluation,
        IReadOnlyList<ReviewThread> threads,
        PullRequestAnalysisComparisonDto analysis,
        bool providerWriteSupported,
        CancellationToken ct)
    {
        var gates = new List<PullRequestMergeGateItemDto>();
        var blockers = new List<string>();

        if (pr.State != PullRequestState.Open)
        {
            blockers.Add($"Pull request is {pr.State.ToString().ToLowerInvariant()}.");
        }
        if (pr.IsDraft)
        {
            gates.Add(new("draft_status", false, "Pull request is still marked as Draft."));
            blockers.Add("Draft pull requests cannot be merged.");
        }
        else
        {
            gates.Add(new("draft_status", true, "Pull request is ready for review."));
        }

        if (!providerWriteSupported)
        {
            gates.Add(new("provider_write", false, "Linked repository is read-only in GodForge."));
            blockers.Add("External linked repositories must be merged on their upstream Git provider.");
        }
        else
        {
            gates.Add(new("provider_write", true, "Hosted Forgejo repository supports real merges."));
        }

        if (pr.MergeableState == PullRequestMergeableState.Conflicting)
        {
            gates.Add(new("merge_conflicts", false, "Pull request has merge conflicts in Forgejo."));
            blockers.Add("Resolve Git merge conflicts before merging.");
        }
        else if (pr.MergeableState == PullRequestMergeableState.Unknown || pr.MergeableState == PullRequestMergeableState.Blocked)
        {
            gates.Add(new("merge_conflicts", false, $"Forgejo mergeability is '{pr.MergeableState.ToString().ToLowerInvariant()}'; failing closed until confirmed mergeable."));
            blockers.Add("Forgejo has not confirmed mergeability (synchronize PR before merging).");
        }
        else
        {
            gates.Add(new("merge_conflicts", true, "Forgejo confirmed pull request is mergeable without conflicts."));
        }

        var validApprovals = reviewEvaluation.ValidApprovals;
        var activeChangeRequests = reviewEvaluation.ActiveChangeRequests;

        var approvalsOk = validApprovals >= policy.RequiredApprovals;
        gates.Add(new("required_approvals", approvalsOk, $"{validApprovals} of {policy.RequiredApprovals} valid approval(s) on current head {pr.HeadCommitSha[..Math.Min(8, pr.HeadCommitSha.Length)]}."));
        if (!approvalsOk)
            blockers.Add($"Requires {policy.RequiredApprovals} current approval(s) on head {pr.HeadCommitSha[..Math.Min(8, pr.HeadCommitSha.Length)]} ({validApprovals} present).");

        var noChangeReq = activeChangeRequests == 0;
        gates.Add(new("change_requests", noChangeReq, noChangeReq ? "No open change requests." : $"{activeChangeRequests} reviewer(s) requested changes."));
        if (!noChangeReq)
            blockers.Add($"{activeChangeRequests} active change request(s) must be addressed.");

        var unresolvedCount = threads.Count(t => t.Status == ReviewThreadStatus.Open);
        var threadsOk = !policy.RequireResolvedDiscussions || unresolvedCount == 0;
        gates.Add(new("resolved_discussions", threadsOk, threadsOk ? "All review discussions resolved." : $"{unresolvedCount} unresolved discussion thread(s)."));
        if (!threadsOk)
            blockers.Add($"{unresolvedCount} unresolved discussion thread(s) must be resolved.");

        if (policy.RequireAnalysisChecks)
        {
            var analysisOk = analysis.HeadAnalyzed && analysis.QualityGatePassed;
            gates.Add(new("static_analysis", analysisOk,
                !analysis.HeadAnalyzed
                    ? "Head commit has not completed deterministic static analysis."
                    : analysis.QualityGatePassed
                        ? "Deterministic static analysis passed configured quality gate."
                        : $"{analysis.NewCriticalFindingCount} new critical finding(s) block merge."));
            if (!analysisOk)
                blockers.Add(!analysis.HeadAnalyzed ? "Static analysis on PR head commit is required." : "Blocking critical findings detected by static analysis.");
        }

        if (policy.RequireTargetBranchProtection && providerWriteSupported && repo is not null)
        {
            bool isProtected = false;
            try { isProtected = await hostedGit.ProtectionAsync(repo.HostedRepositoryId!, pr.TargetBranch, null, ct); }
            catch (HostedGitException) { }
            gates.Add(new("target_branch_protection", isProtected, isProtected ? $"Target branch '{pr.TargetBranch}' is protected." : $"Target branch '{pr.TargetBranch}' lacks branch protection."));
            if (!isProtected)
                blockers.Add($"Policy requires branch protection on target branch '{pr.TargetBranch}'.");
        }

        return new PullRequestMergeReadinessDto(
            CanMerge: blockers.Count == 0,
            ProviderWriteSupported: providerWriteSupported,
            ValidApprovals: validApprovals,
            RequiredApprovals: policy.RequiredApprovals,
            ActiveChangeRequests: activeChangeRequests,
            UnresolvedThreads: unresolvedCount,
            Gates: gates,
            BlockerReasons: blockers);
    }

    private static PullRequestState ParsePrState(string state, bool merged)
    {
        if (merged || string.Equals(state, "merged", StringComparison.OrdinalIgnoreCase))
            return PullRequestState.Merged;
        return string.Equals(state, "closed", StringComparison.OrdinalIgnoreCase)
            ? PullRequestState.Closed
            : PullRequestState.Open;
    }

    private static PullRequestMergeableState MapMergeable(bool? mergeable) => mergeable switch
    {
        true => PullRequestMergeableState.Mergeable,
        false => PullRequestMergeableState.Conflicting,
        null => PullRequestMergeableState.Unknown
    };
}
