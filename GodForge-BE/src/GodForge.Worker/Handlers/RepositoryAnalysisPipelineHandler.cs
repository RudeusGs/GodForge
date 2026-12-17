using System.Text.Json;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Common.Text;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Worker.Handlers.Stages;
using Microsoft.Extensions.DependencyInjection;

namespace GodForge.Worker.Handlers;

public sealed class RepositoryAnalysisPipelineHandler
{
    private static readonly TimeSpan ClaimStaleAfter = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ClaimHeartbeatInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ShutdownRetryDelay = TimeSpan.FromSeconds(5);

    private readonly IJobRepository _jobs;
    private readonly IGitRepositoryRepository _repositories;
    private readonly IOutboxWriter _outbox;
    private readonly RepositoryDeterministicAnalysisStage _deterministicStage;
    private readonly RepositoryAnalysisPersistenceStage _persistenceStage;
    private readonly RepositoryAiAnalysisStage _aiStage;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IClock _clock;
    private readonly ILogger<RepositoryAnalysisPipelineHandler> _logger;
    private readonly IJobOperationsStore? _operations;
    private readonly IWorkspaceRealtimePublisher? _realtime;
    private readonly IAuthorizationService? _authorization;
    private readonly IProjectRepository? _projects;
    private readonly IOrganizationRepository? _organizations;
    private readonly IAnalysisRunRepository? _analysisRuns;

    public RepositoryAnalysisPipelineHandler(
        IJobRepository jobs,
        IGitRepositoryRepository repositories,
        IOutboxWriter outbox,
        RepositoryDeterministicAnalysisStage deterministicStage,
        RepositoryAnalysisPersistenceStage persistenceStage,
        RepositoryAiAnalysisStage aiStage,
        IUnitOfWork unitOfWork,
        IServiceScopeFactory scopeFactory,
        IClock clock,
        ILogger<RepositoryAnalysisPipelineHandler> logger,
        IJobOperationsStore? operations = null,
        IWorkspaceRealtimePublisher? realtime = null,
        IAuthorizationService? authorization = null,
        IProjectRepository? projects = null,
        IOrganizationRepository? organizations = null,
        IAnalysisRunRepository? analysisRuns = null)
    {
        _jobs = jobs;
        _repositories = repositories;
        _outbox = outbox;
        _deterministicStage = deterministicStage;
        _persistenceStage = persistenceStage;
        _aiStage = aiStage;
        _unitOfWork = unitOfWork;
        _scopeFactory = scopeFactory;
        _clock = clock;
        _logger = logger;
        _operations = operations;
        _realtime = realtime;
        _authorization = authorization;
        _projects = projects;
        _organizations = organizations;
        _analysisRuns = analysisRuns;
    }

    public async Task<JobExecutionResult> HandleAsync(
        RepositoryAnalysisJobMessage message,
        CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var job = await _jobs.TryClaimAsync(message.JobId, now, ClaimStaleAfter, cancellationToken);
        if (job is null)
            return await HandleUnclaimedMessageAsync(message, now, cancellationToken);

        var claimToken = job.ClaimToken
            ?? throw new InvalidOperationException($"Claimed job '{job.Id}' does not have a claim token.");
        var claimedAttempt = job.AttemptCount;
        GitRepository? repository = null;

        using var executionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var heartbeatTask = MaintainClaimHeartbeatAsync(
            job.Id,
            claimToken,
            executionCancellation,
            executionCancellation.Token);

        try
        {
            var executionToken = executionCancellation.Token;
            if (_operations is not null)
            {
                await _operations.FinalizeStaleAttemptsAsync(
                    job.Id,
                    claimedAttempt,
                    "STALE_CLAIM_RECLAIMED",
                    "Previous attempt claim expired and was reclaimed.",
                    now,
                    executionToken);
            }

            if (await _jobs.IsCancellationRequestedAsync(job.Id, executionToken))
                throw new JobCancellationRequestedException();

            if (message.RepositoryId is null)
            {
                job.MarkDeadLettered("WORKER_MESSAGE_INVALID", "RepositoryId is required.", _clock.UtcNow);
                await _unitOfWork.SaveChangesAsync(executionToken);
                if (_realtime is not null)
                    await _realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "DeadLettered", ErrorCode: "WORKER_MESSAGE_INVALID"), CancellationToken.None);
                return JobExecutionResult.DeadLetter();
            }

            repository = await _repositories.GetByIdAsync(message.RepositoryId.Value, executionToken);
            if (repository is null || repository.ProjectId != message.ProjectId)
            {
                job.MarkDeadLettered(
                    "REPOSITORY_NOT_CONNECTED",
                    "Repository was not found for this project.",
                    _clock.UtcNow);
                await _unitOfWork.SaveChangesAsync(executionToken);
                if (_realtime is not null)
                    await _realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "DeadLettered", ErrorCode: "REPOSITORY_NOT_CONNECTED"), CancellationToken.None);
                return JobExecutionResult.DeadLetter();
            }

            if (!await HasAnalysisPermissionAsync(message, job, executionToken))
            {
                return await HandlePermissionRevokedAsync(message, repository.Id, claimToken, claimedAttempt, executionToken);
            }

            if (string.IsNullOrWhiteSpace(message.TargetCommitSha))
                repository.MarkSyncStarted(repository.Id.ToString("N"), _clock.UtcNow);
            if (_operations is not null)
            {
                await _operations.AddAttemptAsync(JobAttempt.Create(job.Id, claimedAttempt, "GodForge.Worker", Environment.MachineName, _clock.UtcNow), executionToken);
                await _operations.AddEventAsync(JobEvent.Create(job.Id, "stage_sync_and_validate", 10, "Synchronizing repository and running Godot validation.", null, _clock.UtcNow), executionToken);
            }
            job.UpdateProgress(10, _clock.UtcNow);
            await _unitOfWork.SaveChangesAsync(executionToken);
            if (_realtime is not null)
                await _realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "Running", 10, "stage_sync_and_validate"), executionToken);

            // Pin the resolved commit SHA across automatic retries / shutdown recoveries within the same cycle
            // so a moved branch HEAD cannot mix outputs from two different commits on the same job.
            var effectiveMessage = string.IsNullOrWhiteSpace(message.TargetCommitSha) && !string.IsNullOrWhiteSpace(job.PinnedCommitSha)
                ? message with { TargetCommitSha = job.PinnedCommitSha }
                : message;

            await using var deterministicResult = await _deterministicStage.ExecuteAsync(
                repository,
                effectiveMessage,
                (progress, token) => ReportProgressAsync(job, progress, token),
                executionToken);

            // Persist the resolved SHA BEFORE staging outputs so any subsequent retry/recovery stays pinned.
            job.PinResolvedCommitSha(deterministicResult.Sync.CommitSha, _clock.UtcNow);
            if (_operations is not null)
                await _operations.AddEventAsync(JobEvent.Create(job.Id, "stage_parse_and_persist", 75, "Persisting parsed metadata, dependency graph, and deterministic health report.", null, _clock.UtcNow), executionToken);
            await _unitOfWork.SaveChangesAsync(executionToken);

            if (await _jobs.IsCancellationRequestedAsync(job.Id, executionToken))
                throw new JobCancellationRequestedException();

            var analysisRun = await _persistenceStage.StageAsync(
                effectiveMessage,
                job,
                repository,
                deterministicResult,
                executionToken);

            await ReportStagedProgressAsync(job, claimToken, 85, "stage_ai_advisory", executionToken);
            var aiResult = await _aiStage.StageAsync(
                effectiveMessage,
                repository,
                deterministicResult,
                executionToken);
            await ReportStagedProgressAsync(job, claimToken, 95, "stage_finalize", executionToken);

            // Recheck cancellation and current job-specific authorization immediately before publishing outputs.
            if (await _jobs.IsCancellationRequestedAsync(job.Id, executionToken))
                throw new JobCancellationRequestedException();

            if (!await HasAnalysisPermissionAsync(effectiveMessage, job, executionToken))
            {
                return await HandlePermissionRevokedAsync(message, repository.Id, claimToken, claimedAttempt, executionToken);
            }

            var completedAt = _clock.UtcNow;
            if (string.IsNullOrWhiteSpace(message.TargetCommitSha) ||
                string.IsNullOrWhiteSpace(repository.CurrentCommitHash) ||
                string.Equals(repository.CurrentCommitHash, deterministicResult.Sync.CommitSha, StringComparison.OrdinalIgnoreCase))
            {
                repository.MarkSynchronized(
                    deterministicResult.Sync.CommitSha,
                    deterministicResult.Sync.RepositorySizeBytes,
                    completedAt);
            }
            else
            {
                repository.RestoreFromCloning(completedAt);
            }

            var result = JsonSerializer.Serialize(new
            {
                repositoryId = repository.Id,
                deterministicResult.Sync.CommitSha,
                deterministicResult.Sync.Branch,
                deterministic = deterministicResult.Deterministic,
                context = new
                {
                    deterministicResult.Context.InputHash,
                    deterministicResult.Context.IncludedFileCount,
                    deterministicResult.Context.SkippedFileCount,
                    deterministicResult.Context.WasTruncated,
                    deterministicResult.Context.Warnings
                },
                ai = new
                {
                    status = EnumText.ToSnakeCase(aiResult.Status),
                    outputLocale = aiResult.OutputLocale,
                    summary = aiResult.Summary,
                    findingCount = aiResult.FindingCount,
                    errorCode = aiResult.ErrorCode
                }
            });

            analysisRun.MarkAsCompleted(completedAt);
            job.MarkCompleted(result, completedAt);
            if (_operations is not null)
            {
                await _operations.FinalizeAttemptAsync(job.Id, claimedAttempt, succeeded: true, null, null, completedAt, executionToken);
                await _operations.AddEventAsync(JobEvent.Create(job.Id, "job_completed", 100, "Repository analysis completed.", null, completedAt), executionToken);
            }

            try
            {
                await _unitOfWork.SaveChangesAsync(executionToken);
            }
            catch (ConcurrencyConflictException)
            {
                // A newer worker reclaimed the stale lease; discard our uncommitted publication and mark only our attempt as lost.
                await FinalizeLostAttemptOnlyAsync(job.Id, claimedAttempt);
                return JobExecutionResult.Completed();
            }

            await EmitAnalysisCompletionNotificationsAsync(message, job, deterministicResult, CancellationToken.None);

            if (_realtime is not null)
            {
                await _realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "Completed", 100, "job_completed"), CancellationToken.None);
                await _realtime.PublishAsync(new WorkspaceRealtimeEvent("analysis.completed", message.ProjectId, null, job.Id, "Completed", 100), CancellationToken.None);
                await _realtime.PublishAsync(new WorkspaceRealtimeEvent("repository.updated", message.ProjectId, null, job.Id, "Ready", 100), CancellationToken.None);
            }
            return JobExecutionResult.Completed();
        }
        catch (JobCancellationRequestedException)
        {
            await HandleCancellationAsync(message, repository?.Id, claimToken, claimedAttempt);
            return JobExecutionResult.Completed();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await ScheduleRetryAfterShutdownAsync(message, repository?.Id, claimToken, claimedAttempt);
            return JobExecutionResult.Completed();
        }
        catch (Exception exception)
        {
            return await HandleExecutionFailureAsync(
                message,
                repository?.Id,
                claimToken,
                claimedAttempt,
                exception,
                cancellationToken);
        }
        finally
        {
            await executionCancellation.CancelAsync();
            await heartbeatTask;
        }
    }

    private async Task<JobExecutionResult> HandleUnclaimedMessageAsync(
        RepositoryAnalysisJobMessage message,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var job = await _jobs.GetByIdAsync(message.JobId, cancellationToken);
        if (job is null)
        {
            _logger.LogWarning("Job {JobId} does not exist; message will be dead-lettered", message.JobId);
            return JobExecutionResult.DeadLetter();
        }

        if (IsTerminal(job.Status))
            return JobExecutionResult.Completed();

        if (job.CancellationRequestedAt is not null)
        {
            job.Cancel(now);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return JobExecutionResult.Completed();
        }

        if (job.Status == JobStatus.Running)
        {
            // RabbitMQ may redeliver after the original worker dies while the database
            // claim is still fresh. Persist a watchdog delivery for the stale boundary
            // before acknowledging this copy, otherwise the job could remain Running
            // forever with no message left to reclaim it.
            var heartbeatAt = job.LastHeartbeatAt ?? job.StartedAt ?? now;
            var recoveryAt = heartbeatAt.Add(ClaimStaleAfter);
            if (recoveryAt <= now)
                recoveryAt = now.AddSeconds(1);

            await EnqueueRetryAsync(job, message, recoveryAt, now, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Scheduled claim recovery for running job {JobId} at {RecoveryAt}",
                job.Id,
                recoveryAt);
        }

        // Retrying jobs already have a durable outbox row committed atomically with
        // their state. Queued jobs retain their original delivery. This message is a
        // duplicate and can be acknowledged safely.
        return JobExecutionResult.Completed();
    }

    private async Task ReportProgressAsync(Job job, int progress, CancellationToken cancellationToken)
    {
        job.UpdateProgress(progress, _clock.UtcNow);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        if (_realtime is not null)
            await _realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", job.ProjectId, null, job.Id, "Running", progress), cancellationToken);

        if (await _jobs.IsCancellationRequestedAsync(job.Id, cancellationToken))
            throw new JobCancellationRequestedException();
    }

    private async Task ReportStagedProgressAsync(Job job, Guid claimToken, int progress, string stage, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        job.UpdateProgress(progress, now);
        // Update progress directly on ops.jobs without flushing uncommitted AnalysisRun/HealthReport entities prematurely.
        var updated = await _jobs.TryUpdateProgressAsync(job.Id, claimToken, progress, now, cancellationToken);
        if (!updated)
            throw new ConcurrencyConflictException("Job claim was lost during staged progress update.");

        if (_realtime is not null)
            await _realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", job.ProjectId, null, job.Id, "Running", progress, stage), cancellationToken);

        if (await _jobs.IsCancellationRequestedAsync(job.Id, cancellationToken))
            throw new JobCancellationRequestedException();
    }

    private async Task<bool> HasAnalysisPermissionAsync(RepositoryAnalysisJobMessage message, Job job, CancellationToken cancellationToken)
    {
        if (_projects is not null)
        {
            var project = await _projects.GetByIdAsync(message.ProjectId, cancellationToken);
            if (project is null || project.Status != ProjectStatus.Active)
                return false;

            if (_organizations is not null)
            {
                var org = await _organizations.GetByIdAsync(project.OrganizationId, cancellationToken);
                if (org is null || org.Status != OrganizationStatus.Active)
                    return false;
            }
        }

        if (_authorization is not null && job.EffectiveActorId is { } actorId && actorId != Guid.Empty)
        {
            if (!await _authorization.HasPermissionAsync(actorId, message.ProjectId, Permissions.AnalysisTrigger, cancellationToken))
                return false;
        }

        return true;
    }

    private async Task<JobExecutionResult> HandlePermissionRevokedAsync(
        RepositoryAnalysisJobMessage message,
        Guid? repositoryId,
        Guid claimToken,
        int claimedAttempt,
        CancellationToken cancellationToken)
    {
        _unitOfWork.ClearTrackedChanges();
        var now = _clock.UtcNow;
        var currentJob = await _jobs.GetByIdAsync(message.JobId, CancellationToken.None);
        if (currentJob is null ||
            IsTerminal(currentJob.Status) ||
            currentJob.Status != JobStatus.Running ||
            currentJob.ClaimToken != claimToken ||
            currentJob.AttemptCount != claimedAttempt)
        {
            await FinalizeLostAttemptOnlyAsync(message.JobId, claimedAttempt);
            return JobExecutionResult.Completed();
        }

        if (repositoryId is not null)
        {
            var repo = await _repositories.GetByIdAsync(repositoryId.Value, CancellationToken.None);
            repo?.RestoreFromCloning(now);
        }

        await FinalizeRunningAnalysisRunsAsync(message.JobId, now);
        currentJob.MarkDeadLettered("SECURITY_FORBIDDEN", "Actor permission or project policy is no longer valid for analysis.", now);
        if (_operations is not null)
        {
            await _operations.FinalizeAttemptAsync(currentJob.Id, claimedAttempt, succeeded: false, "SECURITY_FORBIDDEN", "Actor permission or project policy revoked before publication.", now, CancellationToken.None);
            await _operations.AddEventAsync(JobEvent.Create(currentJob.Id, "permission_revoked", currentJob.Progress, "Policy or permission revoked; analysis output discarded.", null, now), CancellationToken.None);
        }

        try
        {
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        catch (ConcurrencyConflictException)
        {
            await FinalizeLostAttemptOnlyAsync(message.JobId, claimedAttempt);
            return JobExecutionResult.Completed();
        }

        if (_realtime is not null)
            await _realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, currentJob.Id, "DeadLettered", currentJob.Progress, ErrorCode: "SECURITY_FORBIDDEN"), CancellationToken.None);

        return JobExecutionResult.DeadLetter();
    }

    private async Task HandleCancellationAsync(
        RepositoryAnalysisJobMessage message,
        Guid? repositoryId,
        Guid claimToken,
        int claimedAttempt)
    {
        _unitOfWork.ClearTrackedChanges();
        var now = _clock.UtcNow;
        var cancelledJob = await _jobs.GetByIdAsync(message.JobId, CancellationToken.None);
        if (cancelledJob is null ||
            IsTerminal(cancelledJob.Status) ||
            cancelledJob.Status != JobStatus.Running ||
            cancelledJob.ClaimToken != claimToken ||
            cancelledJob.AttemptCount != claimedAttempt)
        {
            await FinalizeLostAttemptOnlyAsync(message.JobId, claimedAttempt);
            return;
        }

        if (repositoryId is not null)
        {
            var repo = await _repositories.GetByIdAsync(repositoryId.Value, CancellationToken.None);
            repo?.RestoreFromCloning(now);
        }

        await FinalizeRunningAnalysisRunsAsync(message.JobId, now);
        cancelledJob.Cancel(now);
        if (_operations is not null)
        {
            await _operations.FinalizeAttemptAsync(cancelledJob.Id, claimedAttempt, succeeded: false, "JOB_CANCELLED", "Job was cancelled before completion.", now, CancellationToken.None);
            await _operations.AddEventAsync(JobEvent.Create(cancelledJob.Id, "job_cancelled", cancelledJob.Progress, "Repository analysis cancelled before publication.", null, now), CancellationToken.None);
        }

        try
        {
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
            if (_realtime is not null)
                await _realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, cancelledJob.Id, "Cancelled", cancelledJob.Progress, "job_cancelled"), CancellationToken.None);
        }
        catch (ConcurrencyConflictException)
        {
            await FinalizeLostAttemptOnlyAsync(message.JobId, claimedAttempt);
        }
    }

    private async Task FinalizeRunningAnalysisRunsAsync(Guid jobId, DateTimeOffset now)
    {
        if (_analysisRuns is null)
            return;

        var runningRuns = await _analysisRuns.GetRunningByJobIdAsync(jobId, CancellationToken.None);
        foreach (var run in runningRuns)
            run.MarkAsFailed(now);
    }

    private async Task FinalizeLostAttemptOnlyAsync(Guid jobId, int attemptNumber)
    {
        _unitOfWork.ClearTrackedChanges();
        if (_operations is null)
            return;

        try
        {
            await _operations.FinalizeAttemptAsync(jobId, attemptNumber, succeeded: false, "CLAIM_LOST", "Worker claim was superseded before finalization.", _clock.UtcNow, CancellationToken.None);
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        catch
        {
            _unitOfWork.ClearTrackedChanges();
        }
    }

    private async Task<JobExecutionResult> HandleExecutionFailureAsync(
        RepositoryAnalysisJobMessage message,
        Guid? repositoryId,
        Guid claimToken,
        int claimedAttempt,
        Exception exception,
        CancellationToken cancellationToken)
    {
        _logger.LogError(
            exception,
            "Repository analysis job {JobId} failed at attempt {AttemptCount}",
            message.JobId,
            claimedAttempt);

        // SaveChanges failures leave pending inserts and stale concurrency snapshots in
        // the context. Clear them before writing retry/dead-letter state.
        _unitOfWork.ClearTrackedChanges();

        var failedJob = await _jobs.GetByIdAsync(message.JobId, cancellationToken);
        if (failedJob is null)
            return JobExecutionResult.DeadLetter();

        // A different worker reclaimed the stale lease, or already completed the job.
        // This delivery must not overwrite the newer execution state.
        if (IsTerminal(failedJob.Status) ||
            failedJob.Status != JobStatus.Running ||
            failedJob.ClaimToken != claimToken ||
            failedJob.AttemptCount != claimedAttempt)
        {
            await FinalizeLostAttemptOnlyAsync(message.JobId, claimedAttempt);
            return JobExecutionResult.Completed();
        }

        var now = _clock.UtcNow;
        GitRepository? failedRepository = null;
        if (repositoryId is not null)
            failedRepository = await _repositories.GetByIdAsync(repositoryId.Value, cancellationToken);

        await FinalizeRunningAnalysisRunsAsync(message.JobId, now);

        if (failedJob.HasRemainingRetryBudget && IsRetryable(exception))
        {
            failedRepository?.RestoreFromCloning(now);
            var delay = CalculateRetryDelay(Math.Max(1, failedJob.CycleAttemptCount));
            var availableAt = now.Add(delay);
            failedJob.MarkRetrying(
                "JOB_TRANSIENT_FAILURE",
                "A transient dependency failed. The job will be retried.",
                availableAt,
                now);
            if (_operations is not null)
            {
                await _operations.FinalizeAttemptAsync(failedJob.Id, claimedAttempt, succeeded: false, "JOB_TRANSIENT_FAILURE", "A transient dependency failed. The job will be retried.", now, cancellationToken);
                await _operations.AddEventAsync(JobEvent.Create(failedJob.Id, "attempt_failed_retrying", failedJob.Progress, "Transient failure occurred; retry scheduled.", null, now), cancellationToken);
            }

            await EnqueueRetryAsync(failedJob, message, availableAt, now, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            if (_realtime is not null)
                await _realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, failedJob.Id, "Retrying", failedJob.Progress, ErrorCode: "JOB_TRANSIENT_FAILURE"), CancellationToken.None);
            return JobExecutionResult.Completed();
        }

        if (string.IsNullOrWhiteSpace(message.TargetCommitSha))
            failedRepository?.MarkError("REPOSITORY_ANALYSIS_FAILED", now);
        else
            failedRepository?.RestoreFromCloning(now);

        failedJob.MarkDeadLettered(
            "REPOSITORY_ANALYSIS_FAILED",
            "Repository analysis failed after the allowed attempts.",
            now);
        if (_operations is not null)
        {
            await _operations.FinalizeAttemptAsync(failedJob.Id, claimedAttempt, succeeded: false, "REPOSITORY_ANALYSIS_FAILED", "Repository analysis failed after the allowed attempts.", now, cancellationToken);
            await _operations.AddEventAsync(JobEvent.Create(failedJob.Id, "job_failed", failedJob.Progress, "Repository analysis failed after the allowed attempts.", null, now), cancellationToken);
        }
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await EmitAnalysisFailureNotificationsAsync(message, failedJob, CancellationToken.None);
        if (_realtime is not null)
            await _realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, failedJob.Id, "DeadLettered", failedJob.Progress, ErrorCode: "REPOSITORY_ANALYSIS_FAILED"), CancellationToken.None);
        return JobExecutionResult.DeadLetter();
    }

    private async Task EmitAnalysisCompletionNotificationsAsync(
        RepositoryAnalysisJobMessage message,
        Job job,
        RepositoryDeterministicStageResult deterministicResult,
        CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetService<GodForge.Infrastructure.Persistence.GodForgeDbContext>();
            if (db is null) return;

            var project = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.Projects),
                p => p.Id == message.ProjectId && p.DeletedAt == null && p.Status == ProjectStatus.Active, ct);
            if (project is null) return;

            var activeMembers = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
                from pm in Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.ProjectMembers)
                join om in Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.OrganizationMembers)
                    on new { project.OrganizationId, pm.UserId } equals new { om.OrganizationId, om.UserId }
                where pm.ProjectId == project.Id && pm.Status == MembershipStatus.Active && om.Status == MembershipStatus.Active
                select new { pm.UserId, pm.Role }, ct);

            if (activeMembers.Count == 0) return;
            var activeIds = activeMembers.Select(m => m.UserId).ToHashSet();

            var latestReport = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.HealthReports)
                    .Where(r => r.ProjectId == project.Id && r.JobId == job.Id)
                    .OrderByDescending(r => r.CreatedAt), ct);
            var criticalCount = latestReport?.CriticalCount ?? deterministicResult.Deterministic.Findings.Count(f => f.Severity == "critical");
            var score = latestReport?.Score ?? 100;
            var shortSha = deterministicResult.Sync.CommitSha.Length >= 8 ? deterministicResult.Sync.CommitSha[..8] : deterministicResult.Sync.CommitSha;
            var branch = deterministicResult.Sync.Branch ?? "main";
            var now = _clock.UtcNow;

            var globalInAppDisabled = (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.UserSettings)
                    .Where(s => activeIds.Contains(s.UserId) && !s.NotificationInApp)
                    .Select(s => s.UserId), ct))
                .ToHashSet();

            var optedOut = (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.NotificationPreferences)
                    .Where(p => activeIds.Contains(p.UserId) && !p.InApp)
                    .Select(p => new { p.UserId, p.EventType }), ct))
                .Select(x => (x.UserId, x.EventType))
                .ToHashSet();

            bool IsOptedOut(Guid uid, string evt) => globalInAppDisabled.Contains(uid) || optedOut.Contains((uid, evt));

            var notifiedUsers = new HashSet<Guid>();

            // 1. analysis_completed -> requester (if active) or active owners/maintainers.
            var completedRecipients = new HashSet<Guid>();
            if (job.TriggeredBy.HasValue && activeIds.Contains(job.TriggeredBy.Value))
                completedRecipients.Add(job.TriggeredBy.Value);
            foreach (var m in activeMembers.Where(x => x.Role is ProjectRole.ProjectOwner or ProjectRole.Maintainer))
                completedRecipients.Add(m.UserId);

            var jobTarget = new GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.NotificationTargetDto(
                "job", project.OrganizationId, project.Id, job.Id.ToString(), shortSha, BranchName: branch, CommitSha: deterministicResult.Sync.CommitSha);
            var jobLink = GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.BuildCanonicalLink(jobTarget);

            foreach (var uid in completedRecipients)
            {
                if (IsOptedOut(uid, "analysis_completed")) continue;
                var dedupe = $"analysis_completed:{job.Id:N}:{uid:N}";
                if (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(
                    Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.Notifications),
                    n => n.UserId == uid && n.DedupeKey == dedupe, ct))
                    continue;

                var payload = GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.SerializePayload(
                    "analysis_completed",
                    new Dictionary<string, string> { ["branch"] = branch, ["commit"] = shortSha, ["score"] = score.ToString() },
                    jobTarget,
                    "open_job");
                db.Notifications.Add(GodForge.Domain.Entities.Collab.Notification.Create(
                    uid, project.Id, "analysis_completed",
                    $"Analysis completed ({branch} @ {shortSha})",
                    $"Health score: {score}/100 ({criticalCount} critical findings).",
                    jobLink, now, dedupe, "analysis", "success", payload));
                notifiedUsers.Add(uid);
            }

            // 2. critical_finding_detected -> active owners & maintainers when critical findings exist.
            if (criticalCount > 0)
            {
                var findingTarget = new GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.NotificationTargetDto(
                    "finding", project.OrganizationId, project.Id, BranchName: branch, CommitSha: deterministicResult.Sync.CommitSha);
                var findingLink = GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.BuildCanonicalLink(findingTarget);
                foreach (var m in activeMembers.Where(x => x.Role is ProjectRole.ProjectOwner or ProjectRole.Maintainer))
                {
                    if (IsOptedOut(m.UserId, "critical_finding_detected")) continue;
                    var dedupe = $"critical_finding:{job.Id:N}:{m.UserId:N}";
                    if (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(
                        Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.Notifications),
                        n => n.UserId == m.UserId && n.DedupeKey == dedupe, ct))
                        continue;

                    var payload = GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.SerializePayload(
                        "critical_finding_detected",
                        new Dictionary<string, string> { ["count"] = criticalCount.ToString(), ["branch"] = branch, ["commit"] = shortSha },
                        findingTarget,
                        "open_finding");
                    db.Notifications.Add(GodForge.Domain.Entities.Collab.Notification.Create(
                        m.UserId, project.Id, "critical_finding_detected",
                        $"{criticalCount} critical finding(s) detected on {branch}",
                        $"Static analysis on {shortSha} detected {criticalCount} critical finding(s).",
                        findingLink, now, dedupe, "analysis", "critical", payload));
                    notifiedUsers.Add(m.UserId);
                }
            }

            if (notifiedUsers.Count > 0)
            {
                await db.SaveChangesAsync(ct);
                if (_realtime is not null)
                {
                    foreach (var uid in notifiedUsers)
                        await _realtime.PublishAsync(new WorkspaceRealtimeEvent("notification.created", ProjectId: project.Id, UserId: uid, Timestamp: now), ct);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Non-fatal error emitting analysis completion notifications for job {JobId}.", job.Id);
        }
    }

    private async Task EmitAnalysisFailureNotificationsAsync(RepositoryAnalysisJobMessage message, Job failedJob, CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetService<GodForge.Infrastructure.Persistence.GodForgeDbContext>();
            if (db is null) return;

            var project = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.Projects),
                p => p.Id == message.ProjectId && p.DeletedAt == null && p.Status == ProjectStatus.Active, ct);
            if (project is null) return;

            var activeMembers = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
                from pm in Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.ProjectMembers)
                join om in Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.OrganizationMembers)
                    on new { project.OrganizationId, pm.UserId } equals new { om.OrganizationId, om.UserId }
                where pm.ProjectId == project.Id && pm.Status == MembershipStatus.Active && om.Status == MembershipStatus.Active
                select new { pm.UserId, pm.Role }, ct);

            var activeIds = activeMembers.Select(m => m.UserId).ToHashSet();
            var recipients = new HashSet<Guid>();
            if (failedJob.TriggeredBy.HasValue && activeIds.Contains(failedJob.TriggeredBy.Value))
                recipients.Add(failedJob.TriggeredBy.Value);
            foreach (var m in activeMembers.Where(x => x.Role is ProjectRole.ProjectOwner or ProjectRole.Maintainer))
                recipients.Add(m.UserId);

            if (recipients.Count == 0) return;

            var now = _clock.UtcNow;
            var jobTarget = new GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.NotificationTargetDto(
                "job", project.OrganizationId, project.Id, failedJob.Id.ToString());
            var jobLink = GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.BuildCanonicalLink(jobTarget);
            var notified = new HashSet<Guid>();

            foreach (var uid in recipients)
            {
                var dedupe = $"analysis_failed:{failedJob.Id:N}:{uid:N}";
                if (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(
                    Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.Notifications),
                    n => n.UserId == uid && n.DedupeKey == dedupe, ct))
                    continue;

                var payload = GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.SerializePayload(
                    "analysis_failed",
                    new Dictionary<string, string> { ["jobId"] = failedJob.Id.ToString("N")[..8] },
                    jobTarget,
                    "open_job");
                db.Notifications.Add(GodForge.Domain.Entities.Collab.Notification.Create(
                    uid, project.Id, "analysis_failed",
                    "Repository analysis failed",
                    "Repository analysis failed after maximum retry attempts.",
                    jobLink, now, dedupe, "analysis", "critical", payload));
                notified.Add(uid);
            }

            if (notified.Count > 0)
            {
                await db.SaveChangesAsync(ct);
                if (_realtime is not null)
                {
                    foreach (var uid in notified)
                        await _realtime.PublishAsync(new WorkspaceRealtimeEvent("notification.created", ProjectId: project.Id, UserId: uid, Timestamp: now), ct);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Non-fatal error emitting analysis failure notifications for job {JobId}.", failedJob.Id);
        }
    }

    private async Task ScheduleRetryAfterShutdownAsync(
        RepositoryAnalysisJobMessage message,
        Guid? repositoryId,
        Guid claimToken,
        int claimedAttempt)
    {
        _unitOfWork.ClearTrackedChanges();
        var job = await _jobs.GetByIdAsync(message.JobId, CancellationToken.None);
        if (job is null ||
            job.Status != JobStatus.Running ||
            job.ClaimToken != claimToken ||
            job.AttemptCount != claimedAttempt)
        {
            await FinalizeLostAttemptOnlyAsync(message.JobId, claimedAttempt);
            return;
        }

        var now = _clock.UtcNow;
        if (repositoryId is not null)
        {
            var repo = await _repositories.GetByIdAsync(repositoryId.Value, CancellationToken.None);
            repo?.RestoreFromCloning(now);
        }

        await FinalizeRunningAnalysisRunsAsync(message.JobId, now);
        var availableAt = now.Add(ShutdownRetryDelay);
        job.MarkRetrying(
            "WORKER_SHUTDOWN",
            "The worker stopped before the job completed.",
            availableAt,
            now);
        if (_operations is not null)
        {
            await _operations.FinalizeAttemptAsync(job.Id, claimedAttempt, succeeded: false, "WORKER_SHUTDOWN", "The worker stopped before the job completed.", now, CancellationToken.None);
            await _operations.AddEventAsync(JobEvent.Create(job.Id, "worker_shutdown_retry", job.Progress, "Worker stopped before completion; retry scheduled.", null, now), CancellationToken.None);
        }
        await EnqueueRetryAsync(job, message, availableAt, now, CancellationToken.None);
        await _unitOfWork.SaveChangesAsync(CancellationToken.None);
    }

    private Task EnqueueRetryAsync(
        Job job,
        RepositoryAnalysisJobMessage message,
        DateTimeOffset availableAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var retryMessage = message with
        {
            MessageId = Guid.NewGuid(),
            AttemptCount = job.AttemptCount,
            CreatedAt = now
        };

        return _outbox.EnqueueScheduledAsync(
            string.IsNullOrWhiteSpace(job.QueueName)
                ? WorkerQueueNames.RepositoryPipeline
                : job.QueueName,
            retryMessage,
            availableAt,
            cancellationToken);
    }

    private async Task MaintainClaimHeartbeatAsync(
        Guid jobId,
        Guid claimToken,
        CancellationTokenSource executionCancellation,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(ClaimHeartbeatInterval, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var jobs = scope.ServiceProvider.GetRequiredService<IJobRepository>();
                var renewed = await jobs.TryHeartbeatAsync(
                    jobId,
                    claimToken,
                    _clock.UtcNow,
                    cancellationToken);

                if (renewed)
                    continue;

                _logger.LogWarning(
                    "Repository analysis job {JobId} lost claim {ClaimToken}; cancelling the stale execution",
                    jobId,
                    claimToken);
                executionCancellation.Cancel();
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    exception,
                    "Repository analysis job {JobId} could not renew claim {ClaimToken}; cancelling the execution",
                    jobId,
                    claimToken);
                executionCancellation.Cancel();
                return;
            }
        }
    }

    private static TimeSpan CalculateRetryDelay(int attemptCount)
        => TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, attemptCount) * 5));

    private static bool IsTerminal(JobStatus status)
        => status is JobStatus.Completed or JobStatus.Cancelled or JobStatus.Failed or JobStatus.Timeout or JobStatus.DeadLettered;

    private static bool IsRetryable(Exception exception)
        => exception is IOException or HttpRequestException or TimeoutException or TaskCanceledException or OperationCanceledException or ConcurrencyConflictException ||
           exception.InnerException is IOException or HttpRequestException;

    private sealed class JobCancellationRequestedException : Exception { }
}
