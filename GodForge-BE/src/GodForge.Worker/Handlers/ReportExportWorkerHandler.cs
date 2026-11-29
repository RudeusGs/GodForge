using System.Text.Json;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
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

    public async Task<JobExecutionResult> HandleAsync(ReportExportJobMessage message, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var job = await jobs.TryClaimAsync(message.JobId, now, ClaimStaleAfter, ct);
        if (job is null)
        {
            var existing = await jobs.GetByIdAsync(message.JobId, ct);
            if (existing is null)
                return JobExecutionResult.DeadLetter();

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
            return await HandleCancellationAsync(job, export, ct);
        }

        if (!await HasExportPermissionAsync(message, ct))
        {
            return await HandlePermissionRevokedAsync(job, export, ct);
        }

        try
        {
            if (operations is not null)
            {
                await operations.AddAttemptAsync(JobAttempt.Create(job.Id, job.AttemptCount, "GodForge.Worker", Environment.MachineName, now), ct);
                await operations.AddEventAsync(JobEvent.Create(job.Id, "stage_load_evidence", 20, "Loading deterministic revision health and provenance.", null, now), ct);
            }
            job.UpdateProgress(20, now);
            await unitOfWork.SaveChangesAsync(ct);
            if (realtime is not null)
                await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "Running", 20, "stage_load_evidence"), ct);

            var project = await projects.GetByIdAsync(message.ProjectId, ct);
            if (project is null || project.DeletedAt is not null || project.Status is ProjectStatus.Deleted or ProjectStatus.Deleting)
                throw new InvalidOperationException("Project is unavailable for report export.");

            var org = await organizations.GetByIdAsync(project.OrganizationId, ct);
            if (org is null || org.DeletedAt is not null || org.Status is OrganizationStatus.Deleted or OrganizationStatus.Deleting)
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
                return await HandleCancellationAsync(job, export, ct);
            }

            job.UpdateProgress(60, clock.UtcNow);
            if (operations is not null)
                await operations.AddEventAsync(JobEvent.Create(job.Id, "stage_render_artifact", 60, $"Rendering {message.Format.ToUpperInvariant()} technical report artifact ({reportLocale}).", null, clock.UtcNow), ct);

            var generatedAt = clock.UtcNow;
            var (bytes, contentType, ext, provenanceJson) = builder.BuildReport(
                message.Format, org.Name, project.Name, repo?.CloneUrlSanitized, health, comparison, generatedAt, aiDto, reportLocale, aiAdvisoryMissingForLocale);

            // Revalidate cancellation and actor authorization immediately before publishing output.
            if (await jobs.IsCancellationRequestedAsync(job.Id, ct))
            {
                return await HandleCancellationAsync(job, export, ct);
            }

            if (!await HasExportPermissionAsync(message, ct))
            {
                return await HandlePermissionRevokedAsync(job, export, ct);
            }

            var objectKey = $"projects/{message.ProjectId:N}/reports/{export.Id:N}.{ext}";
            using var stream = new MemoryStream(bytes, writable: false);
            var stored = await storage.PutObjectAsync(objectKey, stream, contentType, ct);

            var artifact = Artifact.Create(
                message.ProjectId,
                $"{project.Slug}-report-{generatedAt:yyyyMMddHHmmss}.{ext}",
                $"report_{message.Format}",
                stored.SizeBytes,
                stored.ObjectKey,
                contentType,
                message.RequestedByUserId,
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

            job.MarkCompleted(resultPayload, clock.UtcNow);
            if (operations is not null)
                await operations.AddEventAsync(JobEvent.Create(job.Id, "job_completed", 100, "Technical report export ready for download.", null, clock.UtcNow), ct);

            if (audit is not null)
                await audit.WriteAuditAsync(message.RequestedByUserId, message.ProjectId, "report.exported", "report_export", export.Id, "succeeded",
                    new { format = message.Format, sha = health.CommitSha, sizeBytes = stored.SizeBytes, checksum = stored.Sha256Hash }, ct);
            await activity.WriteAsync(message.ProjectId, message.RequestedByUserId, "report.exported", "report_export", export.Id.ToString(), ActivityStatus.Succeeded, message.CorrelationId, null, ct);

            await unitOfWork.SaveChangesAsync(ct);
            if (realtime is not null)
            {
                await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, job.Id, "Completed", 100, "job_completed"), CancellationToken.None);
                await realtime.PublishAsync(new WorkspaceRealtimeEvent("report.updated", message.ProjectId, null, job.Id, "Ready", 100), CancellationToken.None);
            }
            GodForgeMetrics.ReportsExported.Add(1, new KeyValuePair<string, object?>("format", message.Format));
            GodForgeMetrics.JobsCompleted.Add(1, new KeyValuePair<string, object?>("type", nameof(JobType.GenerateReport)));
            return JobExecutionResult.Completed();
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException)
        {
            var retryNow = clock.UtcNow;
            if (job.AttemptCount < job.MaxAttempts)
            {
                var delay = TimeSpan.FromSeconds(Math.Min(60, 5 * Math.Pow(2, Math.Max(0, job.AttemptCount - 1))));
                logger.LogWarning(ex, "Transient failure exporting report {ReportExportId} (attempt {Attempt}/{MaxAttempts}); scheduling retry in {DelaySeconds}s.",
                    message.ReportExportId, job.AttemptCount, job.MaxAttempts, delay.TotalSeconds);
                unitOfWork.ClearTrackedChanges();
                var trackedJob = await jobs.GetByIdAsync(message.JobId, ct);
                if (trackedJob is not null)
                {
                    trackedJob.MarkRetrying("REPORT_STORAGE_TRANSIENT", "Transient object storage error; retry scheduled.", retryNow.Add(delay), retryNow);
                    if (outbox is not null)
                    {
                        var retryMessage = message with
                        {
                            MessageId = Guid.NewGuid(),
                            AttemptCount = trackedJob.AttemptCount,
                            CreatedAt = retryNow
                        };
                        await outbox.EnqueueScheduledAsync(WorkerQueueNames.ReportExport, retryMessage, retryNow.Add(delay), ct);
                    }
                    await unitOfWork.SaveChangesAsync(ct);
                }
                return outbox is not null ? JobExecutionResult.Completed() : JobExecutionResult.Retry(delay);
            }

            logger.LogError(ex, "Report export job {JobId} exhausted retries for report {ReportExportId}.", message.JobId, message.ReportExportId);
            return await MarkPermanentFailureAsync(message, "REPORT_STORAGE_FAILED", "Report export failed after maximum retry attempts.", ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Report export job {JobId} failed permanently for report {ReportExportId}.", message.JobId, message.ReportExportId);
            return await MarkPermanentFailureAsync(message, "REPORT_EXPORT_FAILED", "Report export failed due to missing or invalid analysis state.", ct);
        }
    }

    private async Task<bool> HasExportPermissionAsync(ReportExportJobMessage message, CancellationToken ct)
    {
        if (message.RequestedByUserId == Guid.Empty)
            return false;

        return await authorization.HasPermissionAsync(message.RequestedByUserId, message.ProjectId, Permissions.ReportsExport, ct);
    }

    private async Task<JobExecutionResult> HandleCancellationAsync(Job job, ReportExport export, CancellationToken ct)
    {
        var now = clock.UtcNow;
        job.Cancel(now);
        export.MarkAsFailed();
        if (operations is not null)
            await operations.AddEventAsync(JobEvent.Create(job.Id, "job_cancelled", job.Progress, "Report export cancelled before publication.", null, now), ct);
        await unitOfWork.SaveChangesAsync(ct);
        return JobExecutionResult.Completed();
    }

    private async Task<JobExecutionResult> HandlePermissionRevokedAsync(Job job, ReportExport export, CancellationToken ct)
    {
        var now = clock.UtcNow;
        export.MarkAsFailed();
        job.MarkDeadLettered("SECURITY_FORBIDDEN", "Actor permission to export reports was revoked before publication.", now);
        if (operations is not null)
            await operations.AddEventAsync(JobEvent.Create(job.Id, "permission_revoked", job.Progress, "Actor permission revoked; report artifact not published.", null, now), ct);
        await unitOfWork.SaveChangesAsync(ct);
        GodForgeMetrics.JobsFailed.Add(1, new KeyValuePair<string, object?>("type", nameof(JobType.GenerateReport)));
        return JobExecutionResult.DeadLetter();
    }

    private async Task<JobExecutionResult> MarkPermanentFailureAsync(ReportExportJobMessage message, string errorCode, string errorMessage, CancellationToken ct)
    {
        unitOfWork.ClearTrackedChanges();
        var failedExport = await collabStore.GetReportExportByIdAsync(message.ProjectId, message.ReportExportId, ct);
        failedExport?.MarkAsFailed();
        var failedJob = await jobs.GetByIdAsync(message.JobId, ct);
        failedJob?.MarkDeadLettered(errorCode, errorMessage, clock.UtcNow);
        await unitOfWork.SaveChangesAsync(ct);
        if (realtime is not null)
        {
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("job.updated", message.ProjectId, null, message.JobId, "DeadLettered", ErrorCode: errorCode), CancellationToken.None);
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("report.updated", message.ProjectId, null, message.JobId, "Failed", ErrorCode: errorCode), CancellationToken.None);
        }
        GodForgeMetrics.JobsFailed.Add(1, new KeyValuePair<string, object?>("type", nameof(JobType.GenerateReport)));
        return JobExecutionResult.DeadLetter();
    }
}
