using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Delivery;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Application.Features.Repositories;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Delivery;

public sealed partial class DeliveryPlatformService
{
    public async Task<Result<IReadOnlyList<RepositoryBranchDto>>> GetEnrichedBranchesAsync(
        Guid projectId, Guid actorId, int page, int pageSize, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        var repo = await db.GitRepositories.AsNoTracking()
            .FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
        if (repo is null) return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is not connected.");

        IReadOnlyList<RepositoryBranchDto> rawBranches;
        if (repo.Mode == RepositoryMode.InternalHosted && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured)
        {
            try
            {
                rawBranches = await hostedGit.BranchesAsync(repo.HostedRepositoryId, Math.Max(1, page), Math.Clamp(pageSize, 1, 100), ct);
            }
            catch (HostedGitException)
            {
                rawBranches = await LoadPersistedBranchesAsync(repo, ct);
            }
        }
        else if (repo.Mode == RepositoryMode.ExternalLinked)
        {
            try
            {
                rawBranches = await linkedBrowser.BranchesAsync(repo.Id, repo.DefaultBranch, Math.Max(1, page), Math.Clamp(pageSize, 1, 100), ct);
            }
            catch (HostedGitException)
            {
                rawBranches = await LoadPersistedBranchesAsync(repo, ct);
            }
        }
        else
        {
            rawBranches = await LoadPersistedBranchesAsync(repo, ct);
        }

        // Enrich with last synced timestamp, latest analyzed commit per branch, freshness, open PR counts, unresolved threads, and ahead/behind.
        var refsByName = await db.GitRefs.AsNoTracking()
            .Where(r => r.RepositoryId == repo.Id && r.Type == "branch")
            .ToDictionaryAsync(r => r.Name, r => r.UpdatedAt, StringComparer.Ordinal, ct);

        var latestSnapshots = await (
            from s in db.RepositorySnapshots.AsNoTracking()
            join ar in db.AnalysisRuns.AsNoTracking() on s.Id equals ar.SnapshotId
            where s.RepositoryId == repo.Id && ar.Status == RunStatus.Completed
            orderby ar.StartedAt descending
            select new { s.BranchName, s.CommitHash, ar.StartedAt }
        ).ToListAsync(ct);

        var analyzedByBranch = new Dictionary<string, string>(StringComparer.Ordinal);
        var analyzedShas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var snap in latestSnapshots)
        {
            analyzedShas.Add(snap.CommitHash);
            if (!string.IsNullOrWhiteSpace(snap.BranchName) && !analyzedByBranch.ContainsKey(snap.BranchName))
                analyzedByBranch[snap.BranchName] = snap.CommitHash;
        }

        var openPrCounts = await db.PullRequests.AsNoTracking()
            .Where(p => p.ProjectId == projectId && p.State == PullRequestState.Open)
            .GroupBy(p => p.SourceBranch)
            .Select(g => new { Branch = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Branch, x => x.Count, StringComparer.Ordinal, ct);

        var unresolvedThreadCounts = await db.ReviewThreads.AsNoTracking()
            .Where(t => t.ProjectId == projectId && t.Status == ReviewThreadStatus.Open && t.BranchName != null)
            .GroupBy(t => t.BranchName!)
            .Select(g => new { Branch = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Branch, x => x.Count, StringComparer.Ordinal, ct);

        var enriched = new List<RepositoryBranchDto>(rawBranches.Count);
        foreach (var b in rawBranches)
        {
            analyzedByBranch.TryGetValue(b.Name, out var latestAnalyzed);
            var isFresh = analyzedShas.Contains(b.CommitSha);
            var effectiveAnalyzed = isFresh ? b.CommitSha : latestAnalyzed;
            var freshness = isFresh ? "fresh" : effectiveAnalyzed is not null ? "stale" : "not_analyzed";

            int? aheadBy = null;
            int? behindBy = null;
            if (!b.IsDefault && rawBranches.Count <= 25)
            {
                if (repo.Mode == RepositoryMode.InternalHosted && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured)
                {
                    try
                    {
                        var cmp = await hostedGit.CompareRefsAsync(repo.HostedRepositoryId, repo.DefaultBranch, b.Name, ct);
                        if (cmp is not null)
                        {
                            aheadBy = cmp.AheadBy;
                            behindBy = cmp.BehindBy;
                        }
                    }
                    catch (HostedGitException) { }
                }
                else if (repo.Mode == RepositoryMode.ExternalLinked)
                {
                    var ab = await linkedBrowser.AheadBehindAsync(repo.Id, repo.DefaultBranch, b.Name, ct);
                    if (ab.HasValue)
                    {
                        aheadBy = ab.Value.Ahead;
                        behindBy = ab.Value.Behind;
                    }
                }
            }

            refsByName.TryGetValue(b.Name, out var syncedAt);
            enriched.Add(b with
            {
                LastSyncedAt = syncedAt != default ? syncedAt : repo.LastSyncedAt,
                LatestAnalyzedCommitSha = effectiveAnalyzed,
                AnalysisFreshness = freshness,
                AheadBy = b.IsDefault ? 0 : aheadBy,
                BehindBy = b.IsDefault ? 0 : behindBy,
                OpenPullRequestCount = openPrCounts.GetValueOrDefault(b.Name, 0),
                UnresolvedThreadCount = unresolvedThreadCounts.GetValueOrDefault(b.Name, 0)
            });
        }

        return enriched;
    }

    private async Task<IReadOnlyList<RepositoryBranchDto>> LoadPersistedBranchesAsync(GitRepository repo, CancellationToken ct)
    {
        var refs = await db.GitRefs.AsNoTracking()
            .Where(r => r.RepositoryId == repo.Id && r.Type == "branch")
            .OrderByDescending(r => r.IsDefault)
            .ThenBy(r => r.Name)
            .ToListAsync(ct);

        return refs.Select(r => new RepositoryBranchDto(r.Name, r.CommitHash, r.IsDefault, false, r.UpdatedAt)).ToArray();
    }

    public async Task<Result<RepositoryBranchDto>> CreateBranchAsync(
        Guid projectId, Guid actorId, CreateBranchRequestDto request, string correlationId, CancellationToken ct = default)
    {
        var err = await RequireDeliveryPermissionAsync(actorId, projectId, Permissions.BranchesCreate, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        if (!RepositoryInput.ValidBranch(request.Name))
            return ApplicationError.Validation("REPOSITORY_REF_INVALID", "Branch name is invalid.");
        if (!RepositoryInput.ValidBranch(request.BaseRevision) && !RepositoryInput.ValidSha(request.BaseRevision))
            return ApplicationError.Validation("REPOSITORY_REF_INVALID", "Base revision must be a valid branch name or 40-character commit SHA.");

        var repo = await db.GitRepositories.FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
        if (repo is null)
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is not connected.");
        if (repo.Mode != RepositoryMode.InternalHosted || string.IsNullOrWhiteSpace(repo.HostedRepositoryId))
            return ApplicationError.Conflict("HOSTED_WRITE_UNSUPPORTED", "Creating branches is only supported for GodForge hosted repositories.");

        RepositoryBranchDto created;
        try
        {
            created = await hostedGit.CreateBranchAsync(repo.HostedRepositoryId, request.Name.Trim(), request.BaseRevision.Trim(), ct);
        }
        catch (HostedGitException ex) when (ex.Code == "BRANCH_ALREADY_EXISTS")
        {
            return ApplicationError.Conflict("BRANCH_ALREADY_EXISTS", $"Branch '{request.Name}' already exists in Forgejo.");
        }
        catch (HostedGitException ex)
        {
            return ApplicationError.Conflict(ex.Code, $"Provider rejected branch creation ({ex.Code}).");
        }

        var now = clock.UtcNow;
        var existingRef = await db.GitRefs.FirstOrDefaultAsync(r => r.RepositoryId == repo.Id && r.Type == "branch" && r.Name == created.Name, ct);
        if (existingRef is null)
            db.GitRefs.Add(GitRef.Create(repo.Id, "branch", created.Name, created.CommitSha, created.IsDefault, now));
        else
            existingRef.UpdateCommit(created.CommitSha, now);

        await audit.WriteAuditAsync(actorId, projectId, ActivityActions.BranchCreated, "branch", repo.Id, "succeeded",
            new { created.Name, created.CommitSha, request.BaseRevision }, ct);
        await activity.WriteAsync(projectId, actorId, ActivityActions.BranchCreated, "branch", created.Name, ActivityStatus.Succeeded, correlationId, null, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Forgejo's create webhook may have concurrently inserted/updated the same GitRef row; persist audit cleanly.
            db.ChangeTracker.Clear();
            await audit.WriteAuditAsync(actorId, projectId, ActivityActions.BranchCreated, "branch", repo.Id, "succeeded",
                new { created.Name, created.CommitSha, request.BaseRevision }, ct);
            await activity.WriteAsync(projectId, actorId, ActivityActions.BranchCreated, "branch", created.Name, ActivityStatus.Succeeded, correlationId, null, ct);
            await db.SaveChangesAsync(ct);
        }

        // Auto-link branch to matching project work items (explicit or via branch key prefix).
        await AutoLinkGitArtifactAsync(projectId, repo.Id, "branch", created.Name, created.CommitSha, null, "branch_name", created.Name, ct);
        if (!string.IsNullOrWhiteSpace(request.LinkedWorkItemKey))
        {
            await AddWorkItemGitLinkAsync(projectId, actorId, request.LinkedWorkItemKey.Trim(),
                new AddWorkItemGitLinkRequestDto("branch", created.Name, created.CommitSha, null, IsDeliveryEvidence: false), correlationId, ct);
        }

        await PublishRealtimeAsync("repository.updated", projectId: projectId, ct: ct);
        return created with { LastSyncedAt = now };
    }

    public async Task<Result<ParsedUnifiedDiffDto>> GetRevisionDiffAsync(
        Guid projectId, Guid actorId, string baseSha, string headSha, CancellationToken ct = default)
    {
        var err = await RequireProjectReadAsync(actorId, projectId, "PROJECT_NOT_FOUND", ct);
        if (err is not null) return err;

        if (!RepositoryInput.ValidSha(baseSha) && !RepositoryInput.ValidBranch(baseSha))
            return ApplicationError.Validation("REPOSITORY_REF_INVALID", "Base revision is invalid.");
        if (!RepositoryInput.ValidSha(headSha) && !RepositoryInput.ValidBranch(headSha))
            return ApplicationError.Validation("REPOSITORY_REF_INVALID", "Head revision is invalid.");

        var repo = await db.GitRepositories.AsNoTracking()
            .FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
        if (repo is null) return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is not connected.");

        string? rawDiff = null;
        if (repo.Mode == RepositoryMode.InternalHosted && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId) && hostedGit.IsConfigured)
        {
            try
            {
                rawDiff = await hostedGit.GetRawCompareDiffAsync(repo.HostedRepositoryId, baseSha.Trim(), headSha.Trim(), ct);
            }
            catch (HostedGitException ex)
            {
                return ApplicationError.Conflict(ex.Code, "Could not fetch diff from Forgejo.");
            }
        }
        else if (repo.Mode == RepositoryMode.ExternalLinked && RepositoryInput.ValidSha(baseSha) && RepositoryInput.ValidSha(headSha))
        {
            try
            {
                rawDiff = await linkedBrowser.RawDiffAsync(repo.Id, baseSha.Trim(), headSha.Trim(), ct);
            }
            catch (HostedGitException ex)
            {
                return ApplicationError.Conflict(ex.Code, "Could not compute local repository diff.");
            }
        }

        return ReviewAnchorEvolutionEngine.ParseUnifiedDiff(baseSha.Trim(), headSha.Trim(), rawDiff ?? string.Empty);
    }
}
