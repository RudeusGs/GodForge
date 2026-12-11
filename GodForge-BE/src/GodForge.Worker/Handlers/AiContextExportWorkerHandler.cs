using System.Text.Json;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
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
    IWorkspaceRealtimePublisher? realtime = null)
{
    private static readonly TimeSpan ClaimStaleAfter = TimeSpan.FromMinutes(15);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<JobExecutionResult> HandleAsync(AiContextExportJobMessage message, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var job = await jobs.TryClaimAsync(message.JobId, now, ClaimStaleAfter, ct);
        if (job is null)
        {
            var existing = await jobs.GetByIdAsync(message.JobId, ct);
            if (existing is null) return JobExecutionResult.DeadLetter();

            if (existing.Status == JobStatus.Running && outbox is not null)
            {
                var recovery = message with { MessageId = Guid.NewGuid(), AttemptCount = existing.AttemptCount, CreatedAt = now };
                await outbox.EnqueueScheduledAsync(WorkerQueueNames.RepositoryContext, recovery, now.Add(ClaimStaleAfter), ct);
                await unitOfWork.SaveChangesAsync(ct);
            }
            return JobExecutionResult.Completed();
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
            return await HandleCancellationAsync(job, export, message, ct);

        if (!await HasExportPermissionsAsync(message, request, ct))
            return await HandlePermissionRevokedAsync(job, export, message, ct);

        string? tempFilePath = null;
        try
        {
            if (operations is not null)
                await operations.AddAttemptAsync(JobAttempt.Create(job.Id, job.AttemptCount, "GodForge.Worker", Environment.MachineName, now), ct);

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

            var generated = await generator.GenerateToTempFileAsync(
                message.ProjectId, message.ExportId, message.RequestedByUserId, request, ReportProgress, ct);
            tempFilePath = generated.TempFilePath;

            // Revalidate cancellation and permissions immediately before publishing artifact!
            if (await jobs.IsCancellationRequestedAsync(job.Id, ct))
                return await HandleCancellationAsync(job, export, message, ct);

            if (!await HasExportPermissionsAsync(message, request, ct))
                return await HandlePermissionRevokedAsync(job, export, message, ct);

            var objectKey = $"projects/{message.ProjectId:N}/context-exports/{export.Id:N}.{generated.Extension}";
            StoredObjectResult stored;
            await using (var fs = new FileStream(tempFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            {
                stored = await storage.PutObjectAsync(objectKey, fs, generated.ContentType, ct);
            }

            var completedAt = clock.UtcNow;
            var artifact = Artifact.Create(
                message.ProjectId,
                $"{export.Id:N}-{generated.FileName}",
                $"ai_context_{generated.Extension}",
                stored.SizeBytes,
                stored.ObjectKey,
                generated.ContentType,
                message.RequestedByUserId,
                completedAt);

            var enrichedProvenance = MergeStorageIntoProvenance(generated.ProvenanceJson, stored.SizeBytes, stored.Sha256Hash);
            await collabStore.AddArtifactAsync(artifact, ct);
            export.MarkAsReady(stored.ObjectKey, completedAt.AddDays(14), artifact.Id, enrichedProvenance);

            job.MarkCompleted(enrichedProvenance, completedAt);
            if (operations is not null)
                await operations.AddEventAsync(JobEvent.Create(job.Id, "job_completed", 100, "AI context export ready for download.", null, completedAt), ct);

            if (audit is not null)
                await audit.WriteAuditAsync(message.RequestedByUserId, message.ProjectId, "context.exported", "ai_context_export", export.Id, "succeeded",
                    new { format = request.Format, scope = request.Scope, sizeBytes = stored.SizeBytes, checksum = stored.Sha256Hash, completeness = generated.CompletenessStatus }, ct);

            await activity.WriteAsync(message.ProjectId, message.RequestedByUserId, "context.exported", "ai_context_export", export.Id.ToString(), ActivityStatus.Succeeded, message.CorrelationId, null, ct);
            await unitOfWork.SaveChangesAsync(ct);

            if (realtime is not null)
            {
                await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "Completed", 100, "job_completed"), CancellationToken.None);
                await realtime.PublishAsync(new WorkspaceRealtimeEvent("report.updated", message.ProjectId, null, job.Id, "Ready", 100), CancellationToken.None);
            }

            GodForgeMetrics.JobsCompleted.Add(1, new KeyValuePair<string, object?>("type", nameof(JobType.BuildAiContext)));
            return JobExecutionResult.Completed();
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException)
        {
            var retryNow = clock.UtcNow;
            if (job.AttemptCount < job.MaxAttempts)
            {
                var delay = TimeSpan.FromSeconds(Math.Min(60, 5 * Math.Pow(2, Math.Max(0, job.AttemptCount - 1))));
                logger.LogWarning(ex, "Transient failure exporting AI context {ExportId}; retrying in {DelaySeconds}s.", message.ExportId, delay.TotalSeconds);
                unitOfWork.ClearTrackedChanges();
                var trackedJob = await jobs.GetByIdAsync(message.JobId, ct);
                if (trackedJob is not null)
                {
                    trackedJob.MarkRetrying("CONTEXT_STORAGE_TRANSIENT", "Transient storage error; retry scheduled.", retryNow.Add(delay), retryNow);
                    if (outbox is not null)
                    {
                        var retryMessage = message with { MessageId = Guid.NewGuid(), AttemptCount = trackedJob.AttemptCount, CreatedAt = retryNow };
                        await outbox.EnqueueScheduledAsync(WorkerQueueNames.RepositoryContext, retryMessage, retryNow.Add(delay), ct);
                    }
                    await unitOfWork.SaveChangesAsync(ct);
                }
                return outbox is not null ? JobExecutionResult.Completed() : JobExecutionResult.Retry(delay);
            }
            return await MarkPermanentFailureAsync(message, "CONTEXT_EXPORT_FAILED", "AI context export failed after retries.", ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "AI context export job {JobId} failed permanently for export {ExportId}.", message.JobId, message.ExportId);
            return await MarkPermanentFailureAsync(message, "CONTEXT_EXPORT_FAILED", "AI context export failed due to missing or invalid analysis state.", ct);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(tempFilePath))
            {
                try { if (File.Exists(tempFilePath)) File.Delete(tempFilePath); } catch { /* best-effort cleanup */ }
            }
        }
    }

    private async Task<bool> HasExportPermissionsAsync(AiContextExportJobMessage message, AiContextExportRequest request, CancellationToken ct)
    {
        if (message.RequestedByUserId == Guid.Empty) return false;
        if (!await authorization.HasPermissionAsync(message.RequestedByUserId, message.ProjectId, Permissions.ReportsExport, ct))
            return false;
        if ((request.IncludeFullSource || request.IncludeSourceExcerpts) &&
            !await authorization.HasPermissionAsync(message.RequestedByUserId, message.ProjectId, Permissions.RepositoryRead, ct))
            return false;
        return true;
    }

    private async Task<JobExecutionResult> HandleCancellationAsync(Job job, ReportExport export, AiContextExportJobMessage message, CancellationToken ct)
    {
        var now = clock.UtcNow;
        job.Cancel(now);
        export.MarkAsFailed();
        if (operations is not null)
            await operations.AddEventAsync(JobEvent.Create(job.Id, "job_cancelled", job.Progress, "AI context export cancelled before publication.", null, now), ct);
        await unitOfWork.SaveChangesAsync(ct);
        if (realtime is not null)
        {
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "Cancelled"), CancellationToken.None);
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("report.updated", message.ProjectId, null, job.Id, "Failed"), CancellationToken.None);
        }
        return JobExecutionResult.Completed();
    }

    private async Task<JobExecutionResult> HandlePermissionRevokedAsync(Job job, ReportExport export, AiContextExportJobMessage message, CancellationToken ct)
    {
        var now = clock.UtcNow;
        export.MarkAsFailed();
        job.MarkDeadLettered("SECURITY_FORBIDDEN", "Actor permission to export AI context was revoked before publication.", now);
        if (operations is not null)
            await operations.AddEventAsync(JobEvent.Create(job.Id, "permission_revoked", job.Progress, "Actor permission revoked; export not published.", null, now), ct);
        await unitOfWork.SaveChangesAsync(ct);
        if (realtime is not null)
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "DeadLettered", ErrorCode: "SECURITY_FORBIDDEN"), CancellationToken.None);
        return JobExecutionResult.DeadLetter();
    }

    private async Task<JobExecutionResult> MarkPermanentFailureAsync(AiContextExportJobMessage message, string errorCode, string errorMessage, CancellationToken ct)
    {
        unitOfWork.ClearTrackedChanges();
        var failedExport = await collabStore.GetReportExportByIdAsync(message.ProjectId, message.ExportId, ct);
        failedExport?.MarkAsFailed();
        var failedJob = await jobs.GetByIdAsync(message.JobId, ct);
        failedJob?.MarkDeadLettered(errorCode, errorMessage, clock.UtcNow);
        await unitOfWork.SaveChangesAsync(ct);
        if (realtime is not null)
        {
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, message.JobId, "DeadLettered", ErrorCode: errorCode), CancellationToken.None);
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("report.updated", message.ProjectId, null, message.JobId, "Failed", ErrorCode: errorCode), CancellationToken.None);
        }
        return JobExecutionResult.DeadLetter();
    }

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
