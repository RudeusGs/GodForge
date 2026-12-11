using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Application.Features.Profiles;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.HostedGit;

public sealed class HostedWebhookStore(GodForgeDbContext context) : IHostedWebhookStore
{
    public async Task<(GitRepository Repository, Guid OrganizationId)?> ResolveAsync(string providerId, CancellationToken cancellationToken)
    {
        var row = await (from r in context.GitRepositories
                         join p in context.Projects on r.ProjectId equals p.Id
                         join o in context.Organizations on p.OrganizationId equals o.Id
                         where r.Provider == GitProvider.Forgejo && r.Mode == RepositoryMode.InternalHosted && r.HostedRepositoryId == providerId &&
                             r.GitRepositoryStatus == GitRepositoryStatus.Ready && p.Status == ProjectStatus.Active && o.Status == OrganizationStatus.Active
                         select new { Repository = r, p.OrganizationId }).SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : (row.Repository, row.OrganizationId);
    }

    public Task<bool> DeliveryExistsAsync(string deliveryId, CancellationToken cancellationToken)
        => context.WebhookEvents.AnyAsync(e => e.Provider == "Forgejo" && e.DeliveryId == deliveryId, cancellationToken);

    public async Task RecordAsync(WebhookEvent webhook, CancellationToken cancellationToken)
        => await context.WebhookEvents.AddAsync(webhook, cancellationToken);

    public async Task RecordSyncRunAsync(Guid repositoryId, DateTimeOffset started, DateTimeOffset completed, string? errorCode, CancellationToken token)
    {
        var run = RepositorySyncRun.Create(repositoryId, "metadata", started);
        if (errorCode is null) run.MarkAsCompleted(completed); else run.MarkAsFailed(errorCode, completed);
        await context.RepositorySyncRuns.AddAsync(run, token);
    }

    public async Task DeleteReferenceAsync(Guid repositoryId, string branch, CancellationToken cancellationToken)
    {
        var reference = await context.GitRefs.SingleOrDefaultAsync(r => r.RepositoryId == repositoryId && r.Type == "branch" && r.Name == branch, cancellationToken);
        if (reference is not null) context.GitRefs.Remove(reference);
    }

    public async Task SaveRevisionAsync(Guid repositoryId, string branch, RepositoryCommitDto commit, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var normalizedBranch = NormalizeBranchName(branch);
        var repository = await context.GitRepositories.SingleAsync(r => r.Id == repositoryId, cancellationToken);
        var isDefault = string.Equals(normalizedBranch, repository.DefaultBranch, StringComparison.Ordinal);

        await SaveHistoricalCommitsAsync(repositoryId, repository.ProjectId, [commit], isDefault, now, cancellationToken);

        var reference = await context.GitRefs.SingleOrDefaultAsync(r => r.RepositoryId == repositoryId && r.Type == "branch" && r.Name == normalizedBranch, cancellationToken);
        if (reference is null)
            context.GitRefs.Add(GitRef.Create(repositoryId, "branch", normalizedBranch, commit.Sha, isDefault, now));
        else
            reference.UpdateCommit(commit.Sha, now);

        // Auto-link branch name (including externally created branches like feature/GF-012-combat-system) to matching project work items.
        await AutoLinkBranchNameAsync(repository.ProjectId, repositoryId, normalizedBranch, commit.Sha, now, cancellationToken);

        if (isDefault)
            repository.MarkSynchronized(commit.Sha, repository.RepoSizeBytes, now);
    }

    private static string NormalizeBranchName(string branch)
    {
        var trimmed = (branch ?? string.Empty).Trim();
        return trimmed.StartsWith("refs/heads/", StringComparison.Ordinal) ? trimmed[11..] : trimmed;
    }

    private async Task AutoLinkBranchNameAsync(Guid projectId, Guid repositoryId, string branchName, string commitSha, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(branchName)) return;
        var keyPrefix = await ResolveProjectKeyPrefixAsync(projectId, cancellationToken);
        var matches = GitWorkItemKeyParser.ExtractForPrefix(branchName, keyPrefix);
        if (matches.Count == 0) return;

        var keys = matches.Select(m => m.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var items = await context.WorkItems.AsNoTracking()
            .Where(w => w.ProjectId == projectId && keys.Contains(w.Key))
            .ToDictionaryAsync(w => w.Key, w => w.Id, StringComparer.OrdinalIgnoreCase, cancellationToken);
        if (items.Count == 0) return;

        var existingBranchLinks = (await context.WorkItemGitLinks.AsNoTracking()
            .Where(l => l.ProjectId == projectId && l.RepositoryId == repositoryId &&
                        l.TargetType == WorkItemGitLinkTargetType.Branch && l.BranchName == branchName)
            .Select(l => l.WorkItemId)
            .ToListAsync(cancellationToken)).ToHashSet();

        foreach (var tracked in context.ChangeTracker.Entries<WorkItemGitLink>().Where(e => e.State == EntityState.Added))
        {
            if (tracked.Entity.RepositoryId == repositoryId && tracked.Entity.TargetType == WorkItemGitLinkTargetType.Branch &&
                string.Equals(tracked.Entity.BranchName, branchName, StringComparison.Ordinal))
                existingBranchLinks.Add(tracked.Entity.WorkItemId);
        }

        var normalizedSha = commitSha.Trim().ToLowerInvariant();
        foreach (var m in matches)
        {
            if (!items.TryGetValue(m.Key, out var workItemId)) continue;
            if (!existingBranchLinks.Add(workItemId)) continue;
            context.WorkItemGitLinks.Add(WorkItemGitLink.Create(
                projectId, workItemId, repositoryId, WorkItemGitLinkTargetType.Branch,
                branchName.Trim(), normalizedSha, null, WorkItemGitLinkMethod.BranchName,
                m.MatchedExcerpt, null, now));
        }
    }

    private async Task<string> ResolveProjectKeyPrefixAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var policyPrefix = await context.ProjectDeliveryPolicies.AsNoTracking()
            .Where(p => p.ProjectId == projectId)
            .Select(p => p.WorkItemKeyPrefix)
            .FirstOrDefaultAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(policyPrefix)) return policyPrefix;

        var seqPrefix = await context.ProjectWorkItemSequences.AsNoTracking()
            .Where(s => s.ProjectId == projectId)
            .Select(s => s.Prefix)
            .FirstOrDefaultAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(seqPrefix) ? "GF" : seqPrefix;
    }

    public async Task<HistoricalCommitSaveResult> SaveHistoricalCommitsAsync(
        Guid repositoryId,
        Guid projectId,
        IReadOnlyList<RepositoryCommitDto> commits,
        bool isDefaultBranch,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (commits.Count == 0)
            return new HistoricalCommitSaveResult(0, 0, true);

        // Deduplicate commits within this batch by hash (case-insensitive)
        var deduped = commits
            .Where(c => !string.IsNullOrWhiteSpace(c.Sha))
            .GroupBy(c => c.Sha.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        if (deduped.Count == 0)
            return new HistoricalCommitSaveResult(0, 0, true);

        var hashes = deduped.Select(c => c.Sha.Trim()).ToList();
        var existingByHash = await context.GitCommits
            .Where(c => c.RepositoryId == repositoryId && hashes.Contains(c.Hash))
            .ToDictionaryAsync(c => c.Hash, StringComparer.OrdinalIgnoreCase, cancellationToken);

        var newCommitsCount = 0;
        var commitsToAttribute = new List<(string Hash, string AuthorEmail, long? ProviderAuthorId, int ParentCount, DateTimeOffset AuthoredAtUtc)>(deduped.Count);

        foreach (var dto in deduped)
        {
            var sha = dto.Sha.Trim();
            var authoredUtc = dto.Timestamp.ToUniversalTime();
            var parentCount = dto.Parents?.Count ?? 0;

            if (existingByHash.TryGetValue(sha, out var existing))
            {
                existing.EnrichAttributionMetadata(dto.ProviderAuthorId, dto.ProviderAuthorLogin, parentCount, isDefaultBranch);
                commitsToAttribute.Add((sha, existing.AuthorEmail, existing.ProviderAuthorId ?? dto.ProviderAuthorId, Math.Max(existing.ParentCount, parentCount), existing.AuthoredAt));
            }
            else
            {
                var entity = GitCommit.Create(
                    repositoryId,
                    sha,
                    dto.TreeSha ?? string.Empty,
                    dto.Author ?? string.Empty,
                    dto.AuthorEmail ?? string.Empty,
                    dto.Message ?? string.Empty,
                    authoredUtc,
                    authoredUtc,
                    now,
                    dto.ProviderAuthorId,
                    dto.ProviderAuthorLogin,
                    parentCount,
                    isDefaultBranch);
                context.GitCommits.Add(entity);
                existingByHash[sha] = entity;
                newCommitsCount++;
                commitsToAttribute.Add((sha, entity.AuthorEmail, entity.ProviderAuthorId, parentCount, authoredUtc));
            }
        }

        // Resolve authoritative attribution (Forgejo provider ID first, then active verified NormalizedEmail)
        var providerIds = commitsToAttribute
            .Where(c => c.ProviderAuthorId is > 0)
            .Select(c => c.ProviderAuthorId!.Value)
            .Distinct()
            .ToList();

        var normalizedEmails = commitsToAttribute
            .Where(c => !string.IsNullOrWhiteSpace(c.AuthorEmail))
            .Select(c => User.NormalizeEmail(c.AuthorEmail))
            .Distinct()
            .ToList();

        Dictionary<long, Guid> forgejoMap = providerIds.Count == 0
            ? []
            : await (
                from fi in context.ForgejoIdentities.AsNoTracking()
                join u in context.Users.AsNoTracking() on fi.UserId equals u.Id
                where fi.Status == ForgejoIdentityStatus.Ready &&
                      fi.ProviderUserId != null &&
                      providerIds.Contains(fi.ProviderUserId.Value) &&
                      u.Status == UserStatus.Active &&
                      u.DeletedAt == null
                select new { ProviderId = fi.ProviderUserId!.Value, fi.UserId }
            ).ToDictionaryAsync(x => x.ProviderId, x => x.UserId, cancellationToken);

        Dictionary<string, Guid> emailMap = normalizedEmails.Count == 0
            ? []
            : await context.Users.AsNoTracking()
                .Where(u => u.Status == UserStatus.Active &&
                            u.DeletedAt == null &&
                            u.EmailVerifiedAt != null &&
                            normalizedEmails.Contains(u.NormalizedEmail))
                .Select(u => new { u.NormalizedEmail, u.Id })
                .ToDictionaryAsync(x => x.NormalizedEmail, x => x.Id, StringComparer.Ordinal, cancellationToken);

        // Build candidate contributions and deduplicate against existing persisted rows
        var candidates = new List<(Guid UserId, string SourceKey, DateTimeOffset OccurredAtUtc, string AttributionSource)>();
        foreach (var item in commitsToAttribute)
        {
            if (!CommitAttributionResolver.IsEligibleGitCommit(item.ParentCount, item.AuthoredAtUtc, now))
                continue;

            var attributed = CommitAttributionResolver.Resolve(item.AuthorEmail, item.ProviderAuthorId, forgejoMap, emailMap);
            if (attributed is null)
                continue;

            var sourceKey = CommitAttributionResolver.BuildGitCommitSourceKey(repositoryId, item.Hash);
            candidates.Add((attributed.UserId, sourceKey, item.AuthoredAtUtc, attributed.AttributionSource));
        }

        var newContributionsCount = 0;
        if (candidates.Count > 0)
        {
            var sourceKeys = candidates.Select(c => c.SourceKey).Distinct().ToList();
            var existingKeys = (await context.Contributions.AsNoTracking()
                .Where(c => c.SourceType == "git" &&
                            c.ContributionType == "commit_created" &&
                            sourceKeys.Contains(c.SourceKey))
                .Select(c => new { c.UserId, c.SourceKey })
                .ToListAsync(cancellationToken))
                .Select(x => (x.UserId, x.SourceKey))
                .ToHashSet();

            // Also include any already-tracked pending additions in this DbContext
            foreach (var tracked in context.ChangeTracker.Entries<Contribution>().Where(e => e.State == EntityState.Added))
            {
                if (tracked.Entity.SourceType == "git" && tracked.Entity.ContributionType == "commit_created")
                    existingKeys.Add((tracked.Entity.UserId, tracked.Entity.SourceKey));
            }

            foreach (var c in candidates)
            {
                if (!existingKeys.Add((c.UserId, c.SourceKey)))
                    continue;

                context.Contributions.Add(Contribution.Create(
                    c.UserId,
                    projectId,
                    repositoryId,
                    "commit_created",
                    "git",
                    c.SourceKey,
                    c.OccurredAtUtc,
                    c.AttributionSource,
                    now,
                    ContributionCategories.Git));
                newContributionsCount++;
            }
        }

        // Auto-link commits whose messages mention validated project-local work item keys (Section 6).
        // Closing keywords are recorded as informational provenance only; never auto-close work items.
        var keyPrefix = await ResolveProjectKeyPrefixAsync(projectId, cancellationToken);
        var extractedPerCommit = deduped
            .Select(c => new { Sha = c.Sha.Trim().ToLowerInvariant(), Matches = GitWorkItemKeyParser.ExtractForPrefix(c.Message, keyPrefix) })
            .Where(x => x.Matches.Count > 0)
            .ToList();

        if (extractedPerCommit.Count > 0)
        {
            var referencedKeys = extractedPerCommit.SelectMany(x => x.Matches.Select(m => m.Key)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var projectItems = await context.WorkItems.AsNoTracking()
                .Where(w => w.ProjectId == projectId && referencedKeys.Contains(w.Key))
                .ToDictionaryAsync(w => w.Key, w => w.Id, StringComparer.OrdinalIgnoreCase, cancellationToken);

            if (projectItems.Count > 0)
            {
                var commitShas = extractedPerCommit.Select(x => x.Sha).Distinct().ToList();
                var existingLinks = (await context.WorkItemGitLinks.AsNoTracking()
                    .Where(l => l.ProjectId == projectId && l.RepositoryId == repositoryId &&
                                l.TargetType == WorkItemGitLinkTargetType.Commit &&
                                l.CommitSha != null && commitShas.Contains(l.CommitSha))
                    .Select(l => new { l.WorkItemId, CommitSha = l.CommitSha! })
                    .ToListAsync(cancellationToken))
                    .Select(x => (x.WorkItemId, x.CommitSha))
                    .ToHashSet();

                foreach (var tracked in context.ChangeTracker.Entries<WorkItemGitLink>().Where(e => e.State == EntityState.Added))
                {
                    if (tracked.Entity.RepositoryId == repositoryId && tracked.Entity.TargetType == WorkItemGitLinkTargetType.Commit && tracked.Entity.CommitSha is not null)
                        existingLinks.Add((tracked.Entity.WorkItemId, tracked.Entity.CommitSha));
                }

                foreach (var entry in extractedPerCommit)
                {
                    foreach (var m in entry.Matches)
                    {
                        if (!projectItems.TryGetValue(m.Key, out var workItemId)) continue;
                        if (!existingLinks.Add((workItemId, entry.Sha))) continue;
                        var prov = m.HasClosingKeyword
                            ? $"{m.MatchedExcerpt} (closing keyword noted; requires normal review/acceptance)"
                            : m.MatchedExcerpt;
                        context.WorkItemGitLinks.Add(WorkItemGitLink.Create(
                            projectId, workItemId, repositoryId, WorkItemGitLinkTargetType.Commit,
                            null, entry.Sha, null, WorkItemGitLinkMethod.CommitMessage, prov, null, now));
                    }
                }
            }
        }

        return new HistoricalCommitSaveResult(newCommitsCount, newContributionsCount, newCommitsCount == 0);
    }

    public async Task<HistoricalCommitSaveResult> CommitBackfillPageAsync(
        Guid repositoryId,
        Guid projectId,
        string branch,
        bool isDefaultBranch,
        int completedPage,
        IReadOnlyList<RepositoryCommitDto> commits,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var normalizedBranch = NormalizeBranchName(branch);
        var result = await SaveHistoricalCommitsAsync(repositoryId, projectId, commits, isDefaultBranch, now, cancellationToken);
        if (commits.Count > 0)
        {
            await AutoLinkBranchNameAsync(projectId, repositoryId, normalizedBranch, commits[0].Sha, now, cancellationToken);
        }
        var repository = await context.GitRepositories.SingleOrDefaultAsync(r => r.Id == repositoryId, cancellationToken);
        if (repository is not null)
        {
            repository.AdvanceHistoryCheckpoint(normalizedBranch, completedPage + 1, result.NewlyPersistedCommits, now);
        }
        await context.SaveChangesAsync(cancellationToken);
        return result;
    }

    public Task<int> CountPersistedCommitsAsync(Guid repositoryId, CancellationToken cancellationToken)
        => context.GitCommits.AsNoTracking().CountAsync(c => c.RepositoryId == repositoryId, cancellationToken);
}
