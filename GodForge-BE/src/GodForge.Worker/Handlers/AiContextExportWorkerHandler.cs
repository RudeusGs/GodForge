using System.Text.Json;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Observability;
using Microsoft.Extensions.Logging;

namespace GodForge.Worker.Handlers;

/// <summary>
/// Durable Worker consumer for asynchronous AI Context Exports (JSON, XML, Markdown, Structured ZIP Context Pack).
/// Revalidates permissions before processing and before publishing, streams the generated file to MinIO/object storage,
/// cleans up temp files on all terminal paths, and broadcasts realtime completion events.
/// </summary>
public sealed class AiContextExportWorkerHandler(
    IJobRepository jobs,
    ICollaborationStore collabStore,
    IAuthorizationService authorization,
    IAiContextExportGenerator generator,
    IObjectStorageService storage,
    IActivityWriter activity,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<AiContextExportWorkerHandler> logger,
    IOutboxWriter? outbox = null,
    IJobOperationsStore? operations = null,
    IAuditWriter? audit = null,
    IWorkspaceRealtimePublisher? realtime = null,
    IProjectRepository? projects = null,
    IOrganizationRepository? organizations = null)
{
    private static readonly TimeSpan ClaimStaleAfter = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ShutdownRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<JobExecutionResult> HandleAsync(AiContextExportJobMessage message, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var job = await jobs.TryClaimAsync(message.JobId, now, ClaimStaleAfter, ct);
        if (job is null)
        {
            var existing = await jobs.GetByIdAsync(message.JobId, ct);
            if (existing is null) return JobExecutionResult.DeadLetter();

            if (IsTerminal(existing.Status)) return JobExecutionResult.Completed();

            if (existing.CancellationRequestedAt is not null)
            {
                existing.Cancel(now);
                var existingExport = await collabStore.GetReportExportByIdAsync(message.ProjectId, message.ExportId, ct);
                existingExport?.MarkAsFailed();
                await unitOfWork.SaveChangesAsync(ct);
                return JobExecutionResult.Completed();
            }

            if (existing.Status == JobStatus.Running && outbox is not null)
            {
                var recovery = message with { MessageId = Guid.NewGuid(), AttemptCount = existing.AttemptCount, CreatedAt = now };
                await outbox.EnqueueScheduledAsync(WorkerQueueNames.RepositoryContext, recovery, now.Add(ClaimStaleAfter), ct);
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

        var export = await collabStore.GetReportExportByIdAsync(message.ProjectId, message.ExportId, ct);
        if (export is null)
        {
            job.MarkDeadLettered("CONTEXT_EXPORT_NOT_FOUND", "Context export row was not found.", clock.UtcNow);
            await unitOfWork.SaveChangesAsync(ct);
            return JobExecutionResult.DeadLetter();
        }

        if (export.Status == ProcessingStatus.Ready)
        {
            job.MarkCompleted(export.ProvenanceJson, clock.UtcNow);
            await unitOfWork.SaveChangesAsync(ct);
            return JobExecutionResult.Completed();
        }

        var request = JsonSerializer.Deserialize<AiContextExportRequest>(message.RequestJson, JsonOptions)
            ?? new AiContextExportRequest();

        if (await jobs.IsCancellationRequestedAsync(job.Id, ct))
            return await HandleCancellationAsync(job, export, message, claimedAttempt);

        if (!await HasExportPermissionsAsync(job, message, request, ct))
            return await HandlePermissionRevokedAsync(job, export, message, claimedAttempt);

        string? tempFilePath = null;
        try
        {
            if (operations is not null)
            {
                await operations.AddAttemptAsync(JobAttempt.Create(job.Id, claimedAttempt, "GodForge.Worker", Environment.MachineName, now), ct);
                await unitOfWork.SaveChangesAsync(ct);
            }

            async Task ReportProgress(int progress, string stageMessage, CancellationToken token)
            {
                var tNow = clock.UtcNow;
                job.UpdateProgress(progress, tNow);
                if (operations is not null)
                    await operations.AddEventAsync(JobEvent.Create(job.Id, "context_export_stage", progress, stageMessage, null, tNow), token);
                await unitOfWork.SaveChangesAsync(token);
                if (realtime is not null)
                    await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "Running", progress, stageMessage), token);
            }

            var effectiveActorId = job.RetriedBy
                ?? (message.RequestedByUserId != Guid.Empty ? message.RequestedByUserId : job.TriggeredBy ?? Guid.Empty);
            var generated = await generator.GenerateToTempFileAsync(
                message.ProjectId, message.ExportId, effectiveActorId, request, ReportProgress, ct);
            tempFilePath = generated.TempFilePath;

            // Revalidate cancellation and permissions immediately before publishing artifact!
            if (await jobs.IsCancellationRequestedAsync(job.Id, ct))
                return await HandleCancellationAsync(job, export, message, claimedAttempt);

            if (!await HasExportPermissionsAsync(job, message, request, ct))
                return await HandlePermissionRevokedAsync(job, export, message, claimedAttempt);

            var objectKey = $"projects/{message.ProjectId:N}/context-exports/{export.Id:N}.{generated.Extension}";
            StoredObjectResult stored;
            await using (var fs = new FileStream(tempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            {
                stored = await storage.PutObjectAsync(objectKey, fs, generated.ContentType, ct);
            }

            if (await jobs.IsCancellationRequestedAsync(job.Id, ct))
                return await HandleCancellationAsync(job, export, message, claimedAttempt);

            var completedAt = clock.UtcNow;
            var originalRequesterId = job.TriggeredBy ?? message.RequestedByUserId;
            var artifact = Artifact.Create(
                message.ProjectId,
                $"{export.Id:N}-{generated.FileName}",
                $"ai_context_{generated.Extension}",
                stored.SizeBytes,
                stored.ObjectKey,
                generated.ContentType,
                originalRequesterId,
                completedAt);

            var enrichedProvenance = MergeStorageIntoProvenance(generated.ProvenanceJson, stored.SizeBytes, stored.Sha256Hash);
            await collabStore.AddArtifactAsync(artifact, ct);
            export.MarkAsReady(stored.ObjectKey, completedAt.AddDays(14), artifact.Id, enrichedProvenance);

            job.MarkCompleted(enrichedProvenance, completedAt);
            if (operations is not null)
            {
                await operations.FinalizeAttemptAsync(job.Id, claimedAttempt, succeeded: true, null, null, completedAt, ct);
                await operations.AddEventAsync(JobEvent.Create(job.Id, "job_completed", 100, "AI context export ready for download.", null, completedAt), ct);
            }

            if (audit is not null)
                await audit.WriteAuditAsync(originalRequesterId, message.ProjectId, "context.exported", "ai_context_export", export.Id, "succeeded",
                    new { format = request.Format, scope = request.Scope, sizeBytes = stored.SizeBytes, checksum = stored.Sha256Hash, completeness = generated.CompletenessStatus, retriedBy = job.RetriedBy }, ct);

            await activity.WriteAsync(message.ProjectId, originalRequesterId, "context.exported", "ai_context_export", export.Id.ToString(), ActivityStatus.Succeeded, message.CorrelationId, null, ct);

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

            GodForgeMetrics.JobsCompleted.Add(1, new KeyValuePair<string, object?>("type", nameof(JobType.BuildAiContext)));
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
                logger.LogWarning(ex, "Transient failure exporting AI context {ExportId}; retrying in {DelaySeconds}s.", message.ExportId, delay.TotalSeconds);
                trackedJob.MarkRetrying("CONTEXT_STORAGE_TRANSIENT", "Transient storage error; retry scheduled.", retryNow.Add(delay), retryNow);
                if (operations is not null)
                {
                    await operations.FinalizeAttemptAsync(trackedJob.Id, claimedAttempt, succeeded: false, "CONTEXT_STORAGE_TRANSIENT", "Transient storage error; retry scheduled.", retryNow, CancellationToken.None);
                    await operations.AddEventAsync(JobEvent.Create(trackedJob.Id, "attempt_failed_retrying", trackedJob.Progress, "Transient storage error; retry scheduled.", null, retryNow), CancellationToken.None);
                }
                if (outbox is not null)
                {
                    var retryMessage = message with { MessageId = Guid.NewGuid(), AttemptCount = trackedJob.AttemptCount, CreatedAt = retryNow };
                    await outbox.EnqueueScheduledAsync(WorkerQueueNames.RepositoryContext, retryMessage, retryNow.Add(delay), CancellationToken.None);
                }
                await unitOfWork.SaveChangesAsync(CancellationToken.None);
                return outbox is not null ? JobExecutionResult.Completed() : JobExecutionResult.Retry(delay);
            }
            return await MarkPermanentFailureAsync(message, claimToken, claimedAttempt, "CONTEXT_EXPORT_FAILED", "AI context export failed after retries.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "AI context export job {JobId} failed permanently for export {ExportId}.", message.JobId, message.ExportId);
            return await MarkPermanentFailureAsync(message, claimToken, claimedAttempt, "CONTEXT_EXPORT_FAILED", "AI context export failed due to missing or invalid analysis state.");
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(tempFilePath))
            {
                try { if (File.Exists(tempFilePath)) File.Delete(tempFilePath); } catch { /* best-effort cleanup */ }
            }
        }
    }

    private async Task<bool> HasExportPermissionsAsync(Job job, AiContextExportJobMessage message, AiContextExportRequest request, CancellationToken ct)
    {
        var effectiveActorId = job.RetriedBy
            ?? (message.RequestedByUserId != Guid.Empty ? message.RequestedByUserId : job.TriggeredBy ?? Guid.Empty);
        if (effectiveActorId == Guid.Empty) return false;

        if (projects is not null)
        {
            var project = await projects.GetByIdAsync(message.ProjectId, ct);
            if (project is null || project.DeletedAt is not null || project.Status != ProjectStatus.Active)
                return false;

            if (organizations is not null)
            {
                var org = await organizations.GetByIdAsync(project.OrganizationId, ct);
                if (org is null || org.DeletedAt is not null || org.Status != OrganizationStatus.Active)
                    return false;
            }
        }

        if (!await authorization.HasPermissionAsync(effectiveActorId, message.ProjectId, Permissions.ReportsExport, ct))
            return false;
        if ((request.IncludeFullSource || request.IncludeSourceExcerpts) &&
            !await authorization.HasPermissionAsync(effectiveActorId, message.ProjectId, Permissions.RepositoryRead, ct))
            return false;
        return true;
    }

    private async Task<JobExecutionResult> HandleCancellationAsync(Job job, ReportExport export, AiContextExportJobMessage message, int claimedAttempt)
    {
        var now = clock.UtcNow;
        job.Cancel(now);
        export.MarkAsFailed();
        if (operations is not null)
        {
            await operations.FinalizeAttemptAsync(job.Id, claimedAttempt, succeeded: false, "JOB_CANCELLED", "AI context export cancelled before publication.", now, CancellationToken.None);
            await operations.AddEventAsync(JobEvent.Create(job.Id, "job_cancelled", job.Progress, "AI context export cancelled before publication.", null, now), CancellationToken.None);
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
        if (realtime is not null)
        {
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "Cancelled"), CancellationToken.None);
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("report.updated", message.ProjectId, null, job.Id, "Failed"), CancellationToken.None);
        }
        return JobExecutionResult.Completed();
    }

    private async Task<JobExecutionResult> HandlePermissionRevokedAsync(Job job, ReportExport export, AiContextExportJobMessage message, int claimedAttempt)
    {
        var now = clock.UtcNow;
        export.MarkAsFailed();
        job.MarkDeadLettered("SECURITY_FORBIDDEN", "Actor permission to export AI context was revoked before publication.", now);
        if (operations is not null)
        {
            await operations.FinalizeAttemptAsync(job.Id, claimedAttempt, succeeded: false, "SECURITY_FORBIDDEN", "Actor permission to export AI context was revoked before publication.", now, CancellationToken.None);
            await operations.AddEventAsync(JobEvent.Create(job.Id, "permission_revoked", job.Progress, "Actor permission revoked; export not published.", null, now), CancellationToken.None);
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
        if (realtime is not null)
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "DeadLettered", ErrorCode: "SECURITY_FORBIDDEN"), CancellationToken.None);
        return JobExecutionResult.DeadLetter();
    }

    private async Task ScheduleRetryAfterShutdownAsync(AiContextExportJobMessage message, Guid claimToken, int claimedAttempt)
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
        currentJob.MarkRetrying("WORKER_SHUTDOWN", "The worker stopped before the AI context export completed.", availableAt, now);
        if (operations is not null)
        {
            await operations.FinalizeAttemptAsync(currentJob.Id, claimedAttempt, succeeded: false, "WORKER_SHUTDOWN", "The worker stopped before the AI context export completed.", now, CancellationToken.None);
            await operations.AddEventAsync(JobEvent.Create(currentJob.Id, "worker_shutdown_retry", currentJob.Progress, "Worker stopped before completion; retry scheduled.", null, now), CancellationToken.None);
        }
        if (outbox is not null)
        {
            var retryMessage = message with { MessageId = Guid.NewGuid(), AttemptCount = currentJob.AttemptCount, CreatedAt = now };
            await outbox.EnqueueScheduledAsync(WorkerQueueNames.RepositoryContext, retryMessage, availableAt, CancellationToken.None);
        }
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
    }

    private async Task<JobExecutionResult> MarkPermanentFailureAsync(AiContextExportJobMessage message, Guid claimToken, int claimedAttempt, string errorCode, string errorMessage)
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
        var failedExport = await collabStore.GetReportExportByIdAsync(message.ProjectId, message.ExportId, CancellationToken.None);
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

    private static string MergeStorageIntoProvenance(string provenanceJson, long sizeBytes, string sha256Checksum)
    {
        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(provenanceJson, JsonOptions) ?? new();
            dict["sizeBytes"] = sizeBytes;
            dict["sha256Checksum"] = sha256Checksum;
            return JsonSerializer.Serialize(dict, JsonOptions);
        }
        catch
        {
            return provenanceJson;
        }
    }
}
