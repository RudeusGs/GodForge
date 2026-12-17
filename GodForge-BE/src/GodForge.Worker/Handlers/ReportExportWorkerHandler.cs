using System.Text.Json;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Common.Text;
using GodForge.Application.Features.Analysis.DTOs;
using GodForge.Application.Features.Collaboration;
using GodForge.Domain.Common;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Observability;
using Microsoft.Extensions.Logging;

namespace GodForge.Worker.Handlers;

/// <summary>
/// Durable Worker consumer for asynchronous PDF/JSON/CSV technical report generation (FR-25).
/// Revalidates actor permissions and cancellation before processing and before publishing artifacts,
/// enforces lease ownership and duplicate delivery idempotency, loads real deterministic health,
/// optional revision comparison, and optional completed AI advisory for the exact requested commit SHA,
/// stores the rendered artifact in MinIO object storage, and commits state atomically.
/// </summary>
public sealed class ReportExportWorkerHandler(
    IJobRepository jobs,
    ICollaborationStore collabStore,
    IProjectIntelligenceStore intelligence,
    IProjectRepository projects,
    IOrganizationRepository organizations,
    IGitRepositoryRepository repositories,
    IAiAnalysisRepository aiRepository,
    IAuthorizationService authorization,
    IObjectStorageService storage,
    IReportDocumentBuilder builder,
    IActivityWriter activity,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<ReportExportWorkerHandler> logger,
    IOutboxWriter? outbox = null,
    IJobOperationsStore? operations = null,
    IAuditWriter? audit = null,
    IWorkspaceRealtimePublisher? realtime = null)
{
    private static readonly TimeSpan ClaimStaleAfter = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ShutdownRetryDelay = TimeSpan.FromSeconds(5);

    public async Task<JobExecutionResult> HandleAsync(ReportExportJobMessage message, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var job = await jobs.TryClaimAsync(message.JobId, now, ClaimStaleAfter, ct);
        if (job is null)
        {
            var existing = await jobs.GetByIdAsync(message.JobId, ct);
            if (existing is null)
                return JobExecutionResult.DeadLetter();

            if (IsTerminal(existing.Status))
                return JobExecutionResult.Completed();

            if (existing.CancellationRequestedAt is not null)
            {
                existing.Cancel(now);
                var existingExport = await collabStore.GetReportExportByIdAsync(message.ProjectId, message.ReportExportId, ct);
                existingExport?.MarkAsFailed();
                await unitOfWork.SaveChangesAsync(ct);
                return JobExecutionResult.Completed();
            }

            if (existing.Status == JobStatus.Running && outbox is not null)
            {
                // Another worker currently holds a fresh lease; schedule a stale-lease recovery check.
                var recovery = message with
                {
                    MessageId = Guid.NewGuid(),
                    AttemptCount = existing.AttemptCount,
                    CreatedAt = now
                };
                await outbox.EnqueueScheduledAsync(WorkerQueueNames.ReportExport, recovery, now.Add(ClaimStaleAfter), ct);
                await unitOfWork.SaveChangesAsync(ct);
            }

            return JobExecutionResult.Completed();
        }

        var claimToken = job.ClaimToken
            ?? throw new InvalidOperationException($"Claimed job '{job.Id}' does not have a claim token.");
        var claimedAttempt = job.AttemptCount;

        if (operations is not null)
        {
            await operations.FinalizeStaleAttemptsAsync(
                job.Id,
                claimedAttempt,
                "STALE_CLAIM_RECLAIMED",
                "Previous attempt claim expired and was reclaimed.",
                now,
                ct);
        }

        var export = await collabStore.GetReportExportByIdAsync(message.ProjectId, message.ReportExportId, ct);
        if (export is null)
        {
            job.MarkDeadLettered("REPORT_NOT_FOUND", "Report export row was not found.", clock.UtcNow);
            await unitOfWork.SaveChangesAsync(ct);
            return JobExecutionResult.DeadLetter();
        }

        if (export.Status == ProcessingStatus.Ready)
        {
            job.MarkCompleted(JsonSerializer.Serialize(new { reportExportId = export.Id, status = "ready" }), clock.UtcNow);
            await unitOfWork.SaveChangesAsync(ct);
            return JobExecutionResult.Completed();
        }

        if (await jobs.IsCancellationRequestedAsync(job.Id, ct))
        {
            return await HandleCancellationAsync(job, export, claimedAttempt);
        }

        if (!await HasExportPermissionAsync(job, message, ct))
        {
            return await HandlePermissionRevokedAsync(job, export, claimedAttempt);
        }

        try
        {
            if (operations is not null)
            {
                await operations.AddAttemptAsync(JobAttempt.Create(job.Id, claimedAttempt, "GodForge.Worker", Environment.MachineName, now), ct);
                await operations.AddEventAsync(JobEvent.Create(job.Id, "stage_load_evidence", 20, "Loading deterministic revision health and provenance.", null, now), ct);
            }
            job.UpdateProgress(20, now);
            await unitOfWork.SaveChangesAsync(ct);
            if (realtime is not null)
                await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "Running", 20, "stage_load_evidence"), ct);

            var project = await projects.GetByIdAsync(message.ProjectId, ct);
            if (project is null || project.DeletedAt is not null || project.Status != ProjectStatus.Active)
                throw new InvalidOperationException("Project is unavailable for report export.");

            var org = await organizations.GetByIdAsync(project.OrganizationId, ct);
            if (org is null || org.DeletedAt is not null || org.Status != OrganizationStatus.Active)
                throw new InvalidOperationException("Organization is unavailable for report export.");

            var repo = await repositories.GetByProjectIdAsync(message.ProjectId, ct);
            var health = await intelligence.GetRevisionHealthAsync(message.ProjectId, message.HeadCommitSha ?? "latest", ct)
                ?? throw new InvalidOperationException("Required deterministic health analysis is missing.");

            var comparison = !string.IsNullOrWhiteSpace(message.BaseCommitSha)
                ? await intelligence.CompareRevisionsAsync(message.ProjectId, message.BaseCommitSha, health.CommitSha, clock.UtcNow, ct)
                : null;

            var reportLocale = OutputLocales.NormalizeOrDefault(message.OutputLocale);

            // Attach AI provenance ONLY if explicitly requested and an actual completed AI run exists
            // for BOTH this exact revision SHA and the exact requested report locale.
            // Never silently mix languages (e.g. embedding an English AI advisory into a Vietnamese report).
            AiAdvisoryResponseDto? aiDto = null;
            var aiAdvisoryMissingForLocale = false;
            if (message.IncludeAiAdvisory)
            {
                var matchingAi = await aiRepository.GetLatestCompletedByCommitAndLocaleAsync(
                    message.ProjectId, health.CommitSha, reportLocale, ct);
                if (matchingAi is not null)
                {
                    var aiFindings = await aiRepository.GetFindingsByRunAsync(matchingAi.Id, ct);
                    aiDto = new AiAdvisoryResponseDto(
                        new AiAdvisoryDto(
                            matchingAi.Id, matchingAi.ProjectId, matchingAi.RepositoryId, matchingAi.CommitSha,
                            matchingAi.Provider, matchingAi.Model, EnumText.ToCamelCase(matchingAi.Status),
                            matchingAi.Summary, matchingAi.StartedAt, matchingAi.CompletedAt,
                            matchingAi.PromptVersion, matchingAi.InputTokenCount, matchingAi.OutputTokenCount,
                            matchingAi.ErrorCode, matchingAi.OutputLocale, string.IsNullOrWhiteSpace(matchingAi.OutputLocale)),
                        aiFindings.Select(f => new AiFindingDto(
                            f.Id, f.Category, f.Severity, f.Title, f.Description, f.Recommendation,
                            f.Confidence, f.EvidenceRefsJson, EnumText.ToCamelCase(f.Status), f.CreatedAt)).ToList(),
                        RequestedLocale: reportLocale,
                        MatchedRequestedLocale: true);
                }
                else
                {
                    aiAdvisoryMissingForLocale = true;
                }
            }

            if (await jobs.IsCancellationRequestedAsync(job.Id, ct))
            {
                return await HandleCancellationAsync(job, export, claimedAttempt);
            }

            job.UpdateProgress(60, clock.UtcNow);
            if (operations is not null)
                await operations.AddEventAsync(JobEvent.Create(job.Id, "stage_render_artifact", 60, $"Rendering {message.Format.ToUpperInvariant()} technical report artifact ({reportLocale}).", null, clock.UtcNow), ct);
            await unitOfWork.SaveChangesAsync(ct);

            var generatedAt = clock.UtcNow;
            var (bytes, contentType, ext, provenanceJson) = builder.BuildReport(
                message.Format, org.Name, project.Name, repo?.CloneUrlSanitized, health, comparison, generatedAt, aiDto, reportLocale, aiAdvisoryMissingForLocale);

            // Revalidate cancellation and actor authorization immediately before publishing output.
            if (await jobs.IsCancellationRequestedAsync(job.Id, ct))
            {
                return await HandleCancellationAsync(job, export, claimedAttempt);
            }

            if (!await HasExportPermissionAsync(job, message, ct))
            {
                return await HandlePermissionRevokedAsync(job, export, claimedAttempt);
            }

            var objectKey = $"projects/{message.ProjectId:N}/reports/{export.Id:N}.{ext}";
            using var stream = new MemoryStream(bytes, writable: false);
            var stored = await storage.PutObjectAsync(objectKey, stream, contentType, ct);

            // Final cancellation check before committing database publication.
            if (await jobs.IsCancellationRequestedAsync(job.Id, ct))
            {
                return await HandleCancellationAsync(job, export, claimedAttempt);
            }

            var originalRequesterId = job.TriggeredBy ?? message.RequestedByUserId;
            var artifact = Artifact.Create(
                message.ProjectId,
                $"{project.Slug}-report-{generatedAt:yyyyMMddHHmmss}.{ext}",
                $"report_{message.Format}",
                stored.SizeBytes,
                stored.ObjectKey,
                contentType,
                originalRequesterId,
                generatedAt);

            await collabStore.AddArtifactAsync(artifact, ct);
            export.MarkAsReady(stored.ObjectKey, generatedAt.AddDays(30), artifact.Id, provenanceJson);

            var resultPayload = JsonSerializer.Serialize(new
            {
                reportExportId = export.Id,
                artifactId = artifact.Id,
                format = message.Format,
                sizeBytes = stored.SizeBytes,
                sha256Checksum = stored.Sha256Hash
            });

            var completedAt = clock.UtcNow;
            job.MarkCompleted(resultPayload, completedAt);
            if (operations is not null)
            {
                await operations.FinalizeAttemptAsync(job.Id, claimedAttempt, succeeded: true, null, null, completedAt, ct);
                await operations.AddEventAsync(JobEvent.Create(job.Id, "job_completed", 100, "Technical report export ready for download.", null, completedAt), ct);
            }

            if (audit is not null)
                await audit.WriteAuditAsync(originalRequesterId, message.ProjectId, "report.exported", "report_export", export.Id, "succeeded",
                    new { format = message.Format, sha = health.CommitSha, sizeBytes = stored.SizeBytes, checksum = stored.Sha256Hash, retriedBy = job.RetriedBy }, ct);
            await activity.WriteAsync(message.ProjectId, originalRequesterId, "report.exported", "report_export", export.Id.ToString(), ActivityStatus.Succeeded, message.CorrelationId, null, ct);

            try
            {
                await unitOfWork.SaveChangesAsync(ct);
            }
            catch (ConcurrencyConflictException)
            {
                await FinalizeLostAttemptOnlyAsync(job.Id, claimedAttempt);
                return JobExecutionResult.Completed();
            }

            if (realtime is not null)
            {
                await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "Completed", 100, "job_completed"), CancellationToken.None);
                await realtime.PublishAsync(new WorkspaceRealtimeEvent("report.updated", message.ProjectId, null, job.Id, "Ready", 100), CancellationToken.None);
            }
            GodForgeMetrics.ReportsExported.Add(1, new KeyValuePair<string, object?>("format", message.Format));
            GodForgeMetrics.JobsCompleted.Add(1, new KeyValuePair<string, object?>("type", nameof(JobType.GenerateReport)));
            return JobExecutionResult.Completed();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await ScheduleRetryAfterShutdownAsync(message, claimToken, claimedAttempt);
            return JobExecutionResult.Completed();
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException)
        {
            var retryNow = clock.UtcNow;
            unitOfWork.ClearTrackedChanges();
            var trackedJob = await jobs.GetByIdAsync(message.JobId, CancellationToken.None);
            if (trackedJob is null)
                return JobExecutionResult.DeadLetter();

            if (IsTerminal(trackedJob.Status) ||
                trackedJob.Status != JobStatus.Running ||
                trackedJob.ClaimToken != claimToken ||
                trackedJob.AttemptCount != claimedAttempt)
            {
                await FinalizeLostAttemptOnlyAsync(message.JobId, claimedAttempt);
                return JobExecutionResult.Completed();
            }

            if (trackedJob.HasRemainingRetryBudget)
            {
                var delay = TimeSpan.FromSeconds(Math.Min(60, 5 * Math.Pow(2, Math.Max(0, trackedJob.CycleAttemptCount - 1))));
                logger.LogWarning(ex, "Transient failure exporting report {ReportExportId} (attempt {Attempt}/{MaxAttempts}); scheduling retry in {DelaySeconds}s.",
                    message.ReportExportId, trackedJob.CycleAttemptCount, trackedJob.MaxAttempts, delay.TotalSeconds);
                trackedJob.MarkRetrying("REPORT_STORAGE_TRANSIENT", "Transient object storage error; retry scheduled.", retryNow.Add(delay), retryNow);
                if (operations is not null)
                {
                    await operations.FinalizeAttemptAsync(trackedJob.Id, claimedAttempt, succeeded: false, "REPORT_STORAGE_TRANSIENT", "Transient object storage error; retry scheduled.", retryNow, CancellationToken.None);
                    await operations.AddEventAsync(JobEvent.Create(trackedJob.Id, "attempt_failed_retrying", trackedJob.Progress, "Transient storage failure; retry scheduled.", null, retryNow), CancellationToken.None);
                }
                if (outbox is not null)
                {
                    var retryMessage = message with
                    {
                        MessageId = Guid.NewGuid(),
                        AttemptCount = trackedJob.AttemptCount,
                        CreatedAt = retryNow
                    };
                    await outbox.EnqueueScheduledAsync(WorkerQueueNames.ReportExport, retryMessage, retryNow.Add(delay), CancellationToken.None);
                }
                await unitOfWork.SaveChangesAsync(CancellationToken.None);
                return outbox is not null ? JobExecutionResult.Completed() : JobExecutionResult.Retry(delay);
            }

            logger.LogError(ex, "Report export job {JobId} exhausted retries for report {ReportExportId}.", message.JobId, message.ReportExportId);
            return await MarkPermanentFailureAsync(message, claimToken, claimedAttempt, "REPORT_STORAGE_FAILED", "Report export failed after maximum retry attempts.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Report export job {JobId} failed permanently for report {ReportExportId}.", message.JobId, message.ReportExportId);
            return await MarkPermanentFailureAsync(message, claimToken, claimedAttempt, "REPORT_EXPORT_FAILED", "Report export failed due to missing or invalid analysis state.");
        }
    }

    private async Task<bool> HasExportPermissionAsync(Job job, ReportExportJobMessage message, CancellationToken ct)
    {
        var effectiveActorId = job.RetriedBy
            ?? (message.RequestedByUserId != Guid.Empty ? message.RequestedByUserId : job.TriggeredBy ?? Guid.Empty);
        if (effectiveActorId == Guid.Empty)
            return false;

        if (!await authorization.HasPermissionAsync(effectiveActorId, message.ProjectId, Permissions.ReportsExport, ct))
            return false;

        var project = await projects.GetByIdAsync(message.ProjectId, ct);
        if (project is null || project.DeletedAt is not null || project.Status != ProjectStatus.Active)
            return false;

        var org = await organizations.GetByIdAsync(project.OrganizationId, ct);
        if (org is null || org.DeletedAt is not null || org.Status != OrganizationStatus.Active)
            return false;

        return true;
    }

    private async Task<JobExecutionResult> HandleCancellationAsync(Job job, ReportExport export, int claimedAttempt)
    {
        var now = clock.UtcNow;
        job.Cancel(now);
        export.MarkAsFailed();
        if (operations is not null)
        {
            await operations.FinalizeAttemptAsync(job.Id, claimedAttempt, succeeded: false, "JOB_CANCELLED", "Report export cancelled before publication.", now, CancellationToken.None);
            await operations.AddEventAsync(JobEvent.Create(job.Id, "job_cancelled", job.Progress, "Report export cancelled before publication.", null, now), CancellationToken.None);
        }
        try
        {
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        catch (ConcurrencyConflictException)
        {
            await FinalizeLostAttemptOnlyAsync(job.Id, claimedAttempt);
        }
        return JobExecutionResult.Completed();
    }

    private async Task<JobExecutionResult> HandlePermissionRevokedAsync(Job job, ReportExport export, int claimedAttempt)
    {
        var now = clock.UtcNow;
        export.MarkAsFailed();
        job.MarkDeadLettered("SECURITY_FORBIDDEN", "Actor permission to export reports was revoked before publication.", now);
        if (operations is not null)
        {
            await operations.FinalizeAttemptAsync(job.Id, claimedAttempt, succeeded: false, "SECURITY_FORBIDDEN", "Actor permission to export reports was revoked before publication.", now, CancellationToken.None);
            await operations.AddEventAsync(JobEvent.Create(job.Id, "permission_revoked", job.Progress, "Actor permission revoked; report artifact not published.", null, now), CancellationToken.None);
        }
        try
        {
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        catch (ConcurrencyConflictException)
        {
            await FinalizeLostAttemptOnlyAsync(job.Id, claimedAttempt);
            return JobExecutionResult.Completed();
        }
        GodForgeMetrics.JobsFailed.Add(1, new KeyValuePair<string, object?>("type", nameof(JobType.GenerateReport)));
        return JobExecutionResult.DeadLetter();
    }

    private async Task ScheduleRetryAfterShutdownAsync(ReportExportJobMessage message, Guid claimToken, int claimedAttempt)
    {
        unitOfWork.ClearTrackedChanges();
        var currentJob = await jobs.GetByIdAsync(message.JobId, CancellationToken.None);
        if (currentJob is null ||
            currentJob.Status != JobStatus.Running ||
            currentJob.ClaimToken != claimToken ||
            currentJob.AttemptCount != claimedAttempt)
        {
            await FinalizeLostAttemptOnlyAsync(message.JobId, claimedAttempt);
            return;
        }

        var now = clock.UtcNow;
        var availableAt = now.Add(ShutdownRetryDelay);
        currentJob.MarkRetrying("WORKER_SHUTDOWN", "The worker stopped before the report export completed.", availableAt, now);
        if (operations is not null)
        {
            await operations.FinalizeAttemptAsync(currentJob.Id, claimedAttempt, succeeded: false, "WORKER_SHUTDOWN", "The worker stopped before the report export completed.", now, CancellationToken.None);
            await operations.AddEventAsync(JobEvent.Create(currentJob.Id, "worker_shutdown_retry", currentJob.Progress, "Worker stopped before completion; retry scheduled.", null, now), CancellationToken.None);
        }
        if (outbox is not null)
        {
            var retryMessage = message with
            {
                MessageId = Guid.NewGuid(),
                AttemptCount = currentJob.AttemptCount,
                CreatedAt = now
            };
            await outbox.EnqueueScheduledAsync(WorkerQueueNames.ReportExport, retryMessage, availableAt, CancellationToken.None);
        }
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
    }

    private async Task<JobExecutionResult> MarkPermanentFailureAsync(ReportExportJobMessage message, Guid claimToken, int claimedAttempt, string errorCode, string errorMessage)
    {
        unitOfWork.ClearTrackedChanges();
        var failedJob = await jobs.GetByIdAsync(message.JobId, CancellationToken.None);
        if (failedJob is null)
            return JobExecutionResult.DeadLetter();

        if (IsTerminal(failedJob.Status) ||
            failedJob.Status != JobStatus.Running ||
            failedJob.ClaimToken != claimToken ||
            failedJob.AttemptCount != claimedAttempt)
        {
            await FinalizeLostAttemptOnlyAsync(message.JobId, claimedAttempt);
            return JobExecutionResult.Completed();
        }

        var now = clock.UtcNow;
        var failedExport = await collabStore.GetReportExportByIdAsync(message.ProjectId, message.ReportExportId, CancellationToken.None);
        failedExport?.MarkAsFailed();
        failedJob.MarkDeadLettered(errorCode, errorMessage, now);
        if (operations is not null)
        {
            await operations.FinalizeAttemptAsync(failedJob.Id, claimedAttempt, succeeded: false, errorCode, errorMessage, now, CancellationToken.None);
            await operations.AddEventAsync(JobEvent.Create(failedJob.Id, "job_failed", failedJob.Progress, errorMessage, null, now), CancellationToken.None);
        }
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
        if (realtime is not null)
        {
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, message.JobId, "DeadLettered", ErrorCode: errorCode), CancellationToken.None);
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("report.updated", message.ProjectId, null, message.JobId, "Failed", ErrorCode: errorCode), CancellationToken.None);
        }
        GodForgeMetrics.JobsFailed.Add(1, new KeyValuePair<string, object?>("type", nameof(JobType.GenerateReport)));
        return JobExecutionResult.DeadLetter();
    }

    private async Task FinalizeLostAttemptOnlyAsync(Guid jobId, int attemptNumber)
    {
        unitOfWork.ClearTrackedChanges();
        if (operations is null) return;
        try
        {
            await operations.FinalizeAttemptAsync(jobId, attemptNumber, succeeded: false, "CLAIM_LOST", "Worker claim was superseded before finalization.", clock.UtcNow, CancellationToken.None);
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        catch
        {
            unitOfWork.ClearTrackedChanges();
        }
    }

    private static bool IsTerminal(JobStatus status)
        => status is JobStatus.Completed or JobStatus.Cancelled or JobStatus.Failed or JobStatus.Timeout or JobStatus.DeadLettered;
}
