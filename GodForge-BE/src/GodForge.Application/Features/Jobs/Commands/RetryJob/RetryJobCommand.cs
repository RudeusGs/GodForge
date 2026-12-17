using System.Text.Json;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Jobs.DTOs;
using GodForge.Domain.Common;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Enums;
using MediatR;

namespace GodForge.Application.Features.Jobs.Commands.RetryJob;

public sealed record RetryJobCommand(Guid ProjectId, Guid JobId, Guid ActorId, string CorrelationId) : IRequest<Result<JobDto>>;

public sealed class RetryJobCommandHandler(
    IJobRepository jobs,
    IJobOperationsStore operations,
    IProjectRepository projects,
    ICollaborationStore collaborationStore,
    IAuthorizationService authorization,
    IOutboxWriter outbox,
    IAuditWriter auditWriter,
    IActivityWriter activityWriter,
    IUnitOfWork unitOfWork,
    IClock clock,
    IOrganizationRepository? organizations = null) : IRequestHandler<RetryJobCommand, Result<JobDto>>
{
    public async Task<Result<JobDto>> Handle(RetryJobCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.JobsRead, cancellationToken))
            return ApplicationError.NotFound("JOB_NOT_FOUND", "Job was not found.");

        var job = await jobs.GetByIdAsync(request.JobId, cancellationToken);
        if (job is null || job.ProjectId != request.ProjectId)
            return ApplicationError.NotFound("JOB_NOT_FOUND", "Job was not found.");

        if (!await HasRequiredRetryPermissionsAsync(job, request.ActorId, cancellationToken))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to retry this job in this project.");

        if (job.Status is not (JobStatus.Failed or JobStatus.Timeout or JobStatus.DeadLettered or JobStatus.Cancelled))
            return ApplicationError.Conflict("JOB_NOT_RETRYABLE", "Only failed, timed-out, dead-lettered, or cancelled jobs can be retried.");

        var project = await projects.GetByIdAsync(request.ProjectId, cancellationToken);
        if (project is null || project.Status != ProjectStatus.Active)
            return ApplicationError.Conflict("PROJECT_NOT_ACTIVE", "Project must be active to retry jobs.");

        if (organizations is not null)
        {
            var organization = await organizations.GetByIdAsync(project.OrganizationId, cancellationToken);
            if (organization is null || organization.Status != OrganizationStatus.Active)
                return ApplicationError.Conflict("ORGANIZATION_NOT_ACTIVE", "Organization must be active to retry jobs.");
        }

        var now = clock.UtcNow;
        var reportExport = job.Type is JobType.GenerateReport or JobType.BuildAiContext
            ? await collaborationStore.GetReportExportByJobIdAsync(job.Id, cancellationToken)
            : null;
        var originalRequesterId = job.TriggeredBy;
        WorkerMessage? message = BuildMessage(job, project.OrganizationId, request.CorrelationId, request.ActorId, now, reportExport?.Id);
        if (message is null)
            return ApplicationError.Conflict("JOB_NOT_RETRYABLE", "This job type cannot be retried manually.");

        reportExport?.ResetForRetry();
        job.Retry(now, request.ActorId);
        await operations.AddEventAsync(JobEvent.Create(job.Id, "retry_requested", 0, "Job re-queued by user.", null, now), cancellationToken);
        await outbox.EnqueueAsync(job.QueueName, message, cancellationToken);
        await auditWriter.WriteAuditAsync(
            request.ActorId, request.ProjectId, "job.retried", "job", job.Id, "succeeded",
            new { job.Type, job.QueueName, originalTriggeredBy = originalRequesterId, retriedBy = request.ActorId }, cancellationToken);
        await activityWriter.WriteAsync(
            request.ProjectId, request.ActorId, "job.retried", "job", job.Id.ToString(),
            ActivityStatus.Succeeded, request.CorrelationId, null, cancellationToken);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return JobDto.From(job);
    }

    private async Task<bool> HasRequiredRetryPermissionsAsync(Job job, Guid actorId, CancellationToken cancellationToken)
    {
        switch (job.Type)
        {
            case JobType.AnalyzeProject:
                return await authorization.HasPermissionAsync(actorId, job.ProjectId, Permissions.AnalysisTrigger, cancellationToken);
            case JobType.FetchRepository:
                return await authorization.HasPermissionAsync(actorId, job.ProjectId, Permissions.RepositorySync, cancellationToken);
            case JobType.ReconcileHostedRepository:
                return await authorization.HasPermissionAsync(actorId, job.ProjectId, Permissions.RepositoryManage, cancellationToken);
            case JobType.GenerateReport:
                return await authorization.HasPermissionAsync(actorId, job.ProjectId, Permissions.ReportsExport, cancellationToken);
            case JobType.BuildAiContext:
                {
                    if (!await authorization.HasPermissionAsync(actorId, job.ProjectId, Permissions.ReportsExport, cancellationToken))
                        return false;
                    if (RequiresSourceReadPermission(job.Payload))
                        return await authorization.HasPermissionAsync(actorId, job.ProjectId, Permissions.RepositoryRead, cancellationToken);
                    return true;
                }
            default:
                return await authorization.HasPermissionAsync(actorId, job.ProjectId, Permissions.AnalysisTrigger, cancellationToken);
        }
    }

    private static bool RequiresSourceReadPermission(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (root.TryGetProperty("includeFullSource", out var full) && full.ValueKind == JsonValueKind.True)
                return true;
            if (root.TryGetProperty("includeSourceExcerpts", out var excerpts) && excerpts.ValueKind == JsonValueKind.True)
                return true;
        }
        catch (JsonException) { }

        return false;
    }

    private static WorkerMessage? BuildMessage(Job job, Guid organizationId, string correlationId, Guid retryActorId, DateTimeOffset now, Guid? resolvedReportExportId = null)
    {
        if (job.Type == JobType.AnalyzeProject)
        {
            var branch = "main";
            var profile = "health_overview";
            var includeAi = false;
            var outputLocale = OutputLocales.Default;
            string? targetCommitSha = null;
            if (!string.IsNullOrWhiteSpace(job.Payload))
            {
                try
                {
                    using var doc = JsonDocument.Parse(job.Payload);
                    if (doc.RootElement.TryGetProperty("branch", out var b) && b.ValueKind == JsonValueKind.String) branch = b.GetString() ?? "main";
                    if (doc.RootElement.TryGetProperty("commitSha", out var sha) && sha.ValueKind == JsonValueKind.String) targetCommitSha = sha.GetString();
                    if (doc.RootElement.TryGetProperty("analysisProfile", out var p) && p.ValueKind == JsonValueKind.String) profile = p.GetString() ?? "health_overview";
                    if (doc.RootElement.TryGetProperty("includeAi", out var ai) && ai.ValueKind is JsonValueKind.True or JsonValueKind.False) includeAi = ai.GetBoolean();
                    if (doc.RootElement.TryGetProperty("outputLocale", out var loc) && loc.ValueKind == JsonValueKind.String) outputLocale = OutputLocales.NormalizeOrDefault(loc.GetString());
                }
                catch (JsonException) { }
            }

            return new RepositoryAnalysisJobMessage
            {
                JobId = job.Id,
                OrganizationId = organizationId,
                ProjectId = job.ProjectId,
                RepositoryId = job.RepositoryId,
                CorrelationId = correlationId,
                InputHash = job.IdempotencyKey ?? $"retry:{job.Id:N}",
                Branch = branch,
                TargetCommitSha = targetCommitSha,
                AnalysisProfile = profile,
                IncludeAi = includeAi,
                OutputLocale = outputLocale,
                CreatedAt = now
            };
        }

        if (job.Type == JobType.FetchRepository)
        {
            var branch = "main";
            var isDeletion = false;
            if (!string.IsNullOrWhiteSpace(job.Payload))
            {
                try
                {
                    using var doc = JsonDocument.Parse(job.Payload);
                    if (doc.RootElement.TryGetProperty("branch", out var b) && b.ValueKind == JsonValueKind.String) branch = b.GetString() ?? "main";
                    if (doc.RootElement.TryGetProperty("isDeletion", out var d) && d.ValueKind is JsonValueKind.True or JsonValueKind.False) isDeletion = d.GetBoolean();
                }
                catch (JsonException) { }
            }

            return new RepositorySyncJobMessage
            {
                JobId = job.Id,
                OrganizationId = organizationId,
                ProjectId = job.ProjectId,
                RepositoryId = job.RepositoryId,
                CorrelationId = correlationId,
                InputHash = job.IdempotencyKey,
                Branch = branch,
                IsDeletion = isDeletion,
                CreatedAt = now
            };
        }

        if (job.Type == JobType.ReconcileHostedRepository)
        {
            return new HostedRepositoryReconcileJobMessage
            {
                JobId = job.Id,
                OrganizationId = organizationId,
                ProjectId = job.ProjectId,
                RepositoryId = job.RepositoryId,
                CorrelationId = correlationId,
                InputHash = job.IdempotencyKey ?? $"access:{job.RepositoryId:N}",
                CreatedAt = now
            };
        }

        if (job.Type == JobType.GenerateReport)
        {
            var reportExportId = resolvedReportExportId;
            var format = "pdf";
            string? baseSha = null;
            string? headSha = null;
            var outputLocale = OutputLocales.Default;
            var includeAiAdvisory = true;
            if (!string.IsNullOrWhiteSpace(job.Payload))
            {
                try
                {
                    using var doc = JsonDocument.Parse(job.Payload);
                    var root = doc.RootElement;
                    if (!reportExportId.HasValue && root.TryGetProperty("reportExportId", out var repEl) && repEl.TryGetGuid(out var parsedId))
                        reportExportId = parsedId;
                    if (root.TryGetProperty("format", out var fmtEl) && fmtEl.ValueKind == JsonValueKind.String) format = fmtEl.GetString() ?? "pdf";
                    if (root.TryGetProperty("baseCommitSha", out var bEl) && bEl.ValueKind == JsonValueKind.String) baseSha = bEl.GetString();
                    if (root.TryGetProperty("headCommitSha", out var hEl) && hEl.ValueKind == JsonValueKind.String) headSha = hEl.GetString();
                    if (root.TryGetProperty("outputLocale", out var locEl) && locEl.ValueKind == JsonValueKind.String) outputLocale = OutputLocales.NormalizeOrDefault(locEl.GetString());
                    if (root.TryGetProperty("includeAiAdvisory", out var incEl) && incEl.ValueKind is JsonValueKind.True or JsonValueKind.False) includeAiAdvisory = incEl.GetBoolean();
                }
                catch (JsonException) { }
            }

            if (reportExportId.HasValue && reportExportId.Value != Guid.Empty)
            {
                return new ReportExportJobMessage
                {
                    JobId = job.Id,
                    OrganizationId = organizationId,
                    ProjectId = job.ProjectId,
                    ReportExportId = reportExportId.Value,
                    RequestedByUserId = job.TriggeredBy ?? retryActorId,
                    Format = format,
                    BaseCommitSha = baseSha,
                    HeadCommitSha = headSha,
                    OutputLocale = outputLocale,
                    IncludeAiAdvisory = includeAiAdvisory,
                    CorrelationId = correlationId,
                    InputHash = job.IdempotencyKey ?? $"report:{reportExportId.Value:N}",
                    CreatedAt = now
                };
            }
        }

        if (job.Type == JobType.BuildAiContext && resolvedReportExportId.HasValue && resolvedReportExportId.Value != Guid.Empty)
        {
            return new AiContextExportJobMessage
            {
                JobId = job.Id,
                OrganizationId = organizationId,
                ProjectId = job.ProjectId,
                RepositoryId = job.RepositoryId,
                ExportId = resolvedReportExportId.Value,
                RequestedByUserId = job.TriggeredBy ?? retryActorId,
                RequestJson = job.Payload ?? "{}",
                CorrelationId = correlationId,
                InputHash = job.IdempotencyKey ?? $"ctx:{resolvedReportExportId.Value:N}",
                CreatedAt = now
            };
        }

        return null;
    }
}
