using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;

namespace GodForge.Worker.Handlers;

public sealed class RepositorySyncHandler(M2JobExecution execution, IGitRepositoryRepository repositories, IProjectRepository projects,
    IOrganizationRepository organizations, IAuthorizationService authorization, IHostedGitService provider, ILinkedRepositoryBrowser linked,
    IHostedWebhookStore revisions, IRepositorySnapshotRepository snapshots, IServiceScopeFactory scopes, AutoAnalysisScheduler autoAnalysis, IClock clock)
{
    public const int CommitPageSize = 50;
    public const int MaxPagesPerBranch = 20;
    public const int MaxBranchesOnBackfill = 10;

    private sealed record Input(
        string? ProviderId,
        string Remote,
        RepositoryMode Mode,
        long Generation,
        string DefaultBranch,
        bool RunFullBackfill,
        string? CheckpointBranch,
        int CheckpointPage);

    private sealed record Output(
        RepositoryCommitDto? HeadCommit,
        bool Deleted,
        bool BackfillComplete,
        string EffectiveBranch,
        WorkspaceSyncResult? Workspace = null);

    public Task<JobExecutionResult> HandleAsync(RepositorySyncJobMessage message, CancellationToken cancellationToken)
        => execution.RunAsync<Input, Output>(message, JobType.FetchRepository, WorkerQueueNames.RepositorySync,
            async (job, token) =>
            {
                var repository = await ReadAsync(message, job.EffectiveActorId, token);
                repository.BeginMetadataSync();
                var runFullBackfill = message.FullBackfill || !repository.HistoryIsComplete;
                if (runFullBackfill)
                {
                    repository.BeginHistoryBackfill(
                        repository.HistoryCheckpointBranch ?? message.Branch,
                        repository.HistoryCheckpointPage,
                        clock.UtcNow);
                }

                return new Input(
                    repository.HostedRepositoryId,
                    repository.RemoteUrl,
                    repository.Mode,
                    repository.SyncGeneration,
                    repository.DefaultBranch,
                    runFullBackfill,
                    repository.HistoryCheckpointBranch,
                    repository.HistoryCheckpointPage);
            },
            async (input, token) =>
            {
                WorkspaceSyncResult? workspace = null;
                if (input.Mode == RepositoryMode.ExternalLinked)
                {
                    try
                    {
                        workspace = await linked.SynchronizeAsync(message.RepositoryId!.Value, input.Remote, message.Branch, token);
                    }
                    catch (Exception e) when (e is ArgumentException or InvalidOperationException)
                    {
                        throw new HostedGitException("REPOSITORY_SYNC_FAILED");
                    }
                }

                RepositoryCommitDto? headCommit = null;
                var hitPageCap = false;
                var repoId = message.RepositoryId!.Value;
                var effectiveBranch = workspace?.Branch ?? message.Branch;
                var isDefaultPrimary = string.Equals(message.Branch, input.DefaultBranch, StringComparison.Ordinal);

                try
                {
                    // Always read page 1 first so HEAD commit is authoritative even when resuming a deeper checkpoint page
                    var firstPage = await FetchCommitsPageAsync(input, repoId, effectiveBranch, 1, token);
                    headCommit = firstPage.FirstOrDefault();

                    var resumePage = input.RunFullBackfill &&
                                     string.Equals(input.CheckpointBranch, effectiveBranch, StringComparison.Ordinal) &&
                                     input.CheckpointPage > 1
                        ? input.CheckpointPage
                        : 1;

                    if (firstPage.Count > 0)
                    {
                        var page1Res = await PersistPageWithCheckpointAsync(repoId, message.ProjectId, effectiveBranch, isDefaultPrimary, 1, firstPage, token);
                        var shouldContinue = firstPage.Count >= CommitPageSize && (input.RunFullBackfill || !page1Res.AllCommitsAlreadyPersisted);
                        var page = Math.Max(2, resumePage);

                        while (shouldContinue && page <= MaxPagesPerBranch)
                        {
                            token.ThrowIfCancellationRequested();
                            var pageCommits = await FetchCommitsPageAsync(input, repoId, effectiveBranch, page, token);
                            if (pageCommits.Count == 0)
                                break;

                            var saved = await PersistPageWithCheckpointAsync(repoId, message.ProjectId, effectiveBranch, isDefaultPrimary, page, pageCommits, token);
                            if (pageCommits.Count < CommitPageSize)
                                break;

                            if (!input.RunFullBackfill && saved.AllCommitsAlreadyPersisted)
                                break;

                            if (page == MaxPagesPerBranch)
                                hitPageCap = true;

                            page++;
                        }
                    }
                }
                catch (HostedGitException e) when (input.Mode == RepositoryMode.InternalHosted && e.Code == "REPOSITORY_PROVIDER_NOT_FOUND")
                {
                    if (message.IsDeletion) return new Output(null, true, true, effectiveBranch, workspace);
                    // A short-lived branch may be deleted before a delayed push webhook sync runs.
                    // Verify the repository still exists before treating the missing ref as deleted.
                    await provider.BranchesAsync(input.ProviderId!, 1, 1, token);
                    return new Output(null, true, true, effectiveBranch, workspace);
                }

                // During full backfill, also paginate other active branches (bounded) so commits on non-default branches are ingested & deduplicated
                if (input.RunFullBackfill && !message.IsDeletion)
                {
                    var otherBranches = await FetchBranchesSafeAsync(input, repoId, token);
                    foreach (var br in otherBranches
                        .Where(b => !string.Equals(b.Name, effectiveBranch, StringComparison.Ordinal))
                        .Take(MaxBranchesOnBackfill - 1))
                    {
                        token.ThrowIfCancellationRequested();
                        var branchStart = string.Equals(input.CheckpointBranch, br.Name, StringComparison.Ordinal) && input.CheckpointPage > 1
                            ? input.CheckpointPage
                            : 1;
                        for (var page = branchStart; page <= MaxPagesPerBranch; page++)
                        {
                            var pageItems = await FetchCommitsPageSafeAsync(input, repoId, br.Name, page, token);
                            if (pageItems.Count == 0) break;
                            await PersistPageWithCheckpointAsync(repoId, message.ProjectId, br.Name, br.IsDefault, page, pageItems, token);
                            if (pageItems.Count < CommitPageSize) break;
                            if (page == MaxPagesPerBranch) hitPageCap = true;
                        }
                    }
                }

                return new Output(headCommit, false, !hitPageCap, effectiveBranch, workspace);
            },
            async (job, input, result, token) =>
            {
                var repository = await ReadAsync(message, job.EffectiveActorId, token);
                if (repository.SyncGeneration != input.Generation) return; // Newer sync owns the mutable ref projection.

                await revisions.RecordSyncRunAsync(repository.Id, job.StartedAt ?? clock.UtcNow, clock.UtcNow, null, token);

                if (result.Deleted)
                {
                    await revisions.DeleteReferenceAsync(repository.Id, result.EffectiveBranch, token);
                }
                else
                {
                    if (string.Equals(message.Branch, input.DefaultBranch, StringComparison.Ordinal) &&
                        !string.Equals(result.EffectiveBranch, repository.DefaultBranch, StringComparison.Ordinal))
                    {
                        repository.UpdateSettings(result.EffectiveBranch, repository.AutoAnalyzeEnabled, clock.UtcNow);
                    }

                    // Update branch HEAD and snapshot strictly for the newest commit on the synced branch
                    if (result.HeadCommit is not null)
                    {
                        await revisions.SaveRevisionAsync(repository.Id, result.EffectiveBranch, result.HeadCommit, clock.UtcNow, token);
                        if (await snapshots.GetByCommitAsync(repository.Id, result.HeadCommit.Sha, token) is null)
                        {
                            var snapshot = RepositorySnapshot.Create(repository.Id, result.HeadCommit.Sha, result.EffectiveBranch, clock.UtcNow);
                            snapshot.MarkAsReady(null);
                            await snapshots.AddAsync(snapshot, token);
                        }
                        if (result.Workspace is not null)
                            repository.MarkSynchronized(result.HeadCommit.Sha, result.Workspace.RepositorySizeBytes, clock.UtcNow);

                        // Zero-friction workflow: the push is now bound to an
                        // immutable commit SHA, so the analysis of exactly that
                        // revision can be scheduled. The scheduler is idempotent
                        // per commit, so a repeated delivery cannot create a
                        // second analysis of the same revision.
                        await autoAnalysis.ScheduleAsync(
                            repository,
                            result.EffectiveBranch,
                            result.HeadCommit.Sha,
                            job.CorrelationId,
                            token);
                    }

                    var totalPersisted = await revisions.CountPersistedCommitsAsync(repository.Id, token);
                    if (input.RunFullBackfill || !repository.HistoryIsComplete)
                    {
                        repository.CompleteHistoryBackfill(totalPersisted, result.BackfillComplete, clock.UtcNow);
                    }
                }

                repository.RecoverReadyAfterSync(clock.UtcNow);
            },
            async (code, token) =>
            {
                var repository = await repositories.GetByIdAsync(message.RepositoryId!.Value, token);
                if (repository?.ProjectId == message.ProjectId)
                {
                    repository.MarkHistoryBackfillFailed(clock.UtcNow);
                    repository.MarkError(code, clock.UtcNow);
                }
            }, cancellationToken);

    private async Task<HistoricalCommitSaveResult> PersistPageWithCheckpointAsync(
        Guid repositoryId,
        Guid projectId,
        string branch,
        bool isDefaultBranch,
        int page,
        IReadOnlyList<RepositoryCommitDto> commits,
        CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var scopedStore = scope.ServiceProvider.GetRequiredService<IHostedWebhookStore>();
        return await scopedStore.CommitBackfillPageAsync(repositoryId, projectId, branch, isDefaultBranch, page, commits, clock.UtcNow, token);
    }

    private Task<IReadOnlyList<RepositoryCommitDto>> FetchCommitsPageAsync(Input input, Guid repositoryId, string branch, int page, CancellationToken token)
        => input.Mode == RepositoryMode.ExternalLinked
            ? linked.CommitsAsync(repositoryId, branch, page, CommitPageSize, token)
            : provider.CommitsAsync(input.ProviderId!, branch, page, CommitPageSize, token);

    private async Task<IReadOnlyList<RepositoryCommitDto>> FetchCommitsPageSafeAsync(Input input, Guid repositoryId, string branch, int page, CancellationToken token)
    {
        try
        {
            return await FetchCommitsPageAsync(input, repositoryId, branch, page, token);
        }
        catch (HostedGitException)
        {
            return [];
        }
    }

    private async Task<IReadOnlyList<RepositoryBranchDto>> FetchBranchesSafeAsync(Input input, Guid repositoryId, CancellationToken token)
    {
        try
        {
            return input.Mode == RepositoryMode.ExternalLinked
                ? await linked.BranchesAsync(repositoryId, input.DefaultBranch, 1, MaxBranchesOnBackfill, token)
                : await provider.BranchesAsync(input.ProviderId!, 1, MaxBranchesOnBackfill, token);
        }
        catch (HostedGitException)
        {
            return [];
        }
    }

    private async Task<GitRepository> ReadAsync(RepositorySyncJobMessage message, Guid? actor, CancellationToken token)
    {
        var repository = await repositories.GetByIdAsync(message.RepositoryId!.Value, token);
        var project = await projects.GetByIdAsync(message.ProjectId, token);
        var organization = await organizations.GetByIdAsync(message.OrganizationId, token);
        if (repository is null || repository.ProjectId != message.ProjectId || project?.OrganizationId != message.OrganizationId ||
            project.Status != ProjectStatus.Active || organization?.Status != OrganizationStatus.Active ||
            repository.Mode == RepositoryMode.InternalHosted && repository.HostedRepositoryId is null ||
            actor is not null && !await authorization.HasPermissionAsync(actor.Value, message.ProjectId, Permissions.RepositorySync, token))
            throw new HostedGitException("REPOSITORY_NOT_CONNECTED");
        return repository;
    }
}
