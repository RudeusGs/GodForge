using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Domain.Common;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using MediatR;

namespace GodForge.Application.Features.Collaboration;

// --- Finding Collaboration ---

public sealed record ListProjectFindingsQuery(Guid ProjectId, Guid ActorId, string? Status, string? Severity, Guid? AssigneeId, string? Search, int Page, int PageSize)
    : IRequest<Result<PagedResult<FindingWorkflowDto>>>;
public sealed class ListProjectFindingsQueryHandler(ICollaborationStore store, IAuthorizationService auth)
    : IRequestHandler<ListProjectFindingsQuery, Result<PagedResult<FindingWorkflowDto>>>
{
    public async Task<Result<PagedResult<FindingWorkflowDto>>> Handle(ListProjectFindingsQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        return await store.GetProjectFindingsAsync(r.ProjectId, r.Status, r.Severity, r.AssigneeId, r.Search, Math.Max(1, r.Page), Math.Clamp(r.PageSize, 1, 100), ct);
    }
}

public sealed record GetFindingDetailQuery(Guid ProjectId, string FindingKey, Guid ActorId) : IRequest<Result<FindingDetailDto>>;
public sealed class GetFindingDetailQueryHandler(ICollaborationStore store, IAuthorizationService auth)
    : IRequestHandler<GetFindingDetailQuery, Result<FindingDetailDto>>
{
    public async Task<Result<FindingDetailDto>> Handle(GetFindingDetailQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("FINDING_NOT_FOUND", "Finding was not found.");
        var dto = await store.GetFindingDetailAsync(r.ProjectId, r.FindingKey, ct);
        return dto is null ? ApplicationError.NotFound("FINDING_NOT_FOUND", "Finding was not found.") : dto;
    }
}

public sealed record AssignFindingCommand(Guid ProjectId, string FindingKey, Guid? AssigneeUserId, string? Priority, DateTimeOffset? DueDate, Guid ActorId, string CorrelationId)
    : IRequest<Result<FindingDetailDto>>;
public sealed class AssignFindingCommandHandler(
    ICollaborationStore store,
    IProjectMemberRepository projectMembers,
    IAuthorizationService auth,
    IAuditWriter audit,
    IActivityWriter activity,
    IUnitOfWork unitOfWork,
    IClock clock, IWorkspaceRealtimePublisher? realtime = null) : IRequestHandler<AssignFindingCommand, Result<FindingDetailDto>>
{
    public async Task<Result<FindingDetailDto>> Handle(AssignFindingCommand r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.ProjectsRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.FindingsAssign, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to assign findings.");

        var state = await store.GetFindingStateAsync(r.ProjectId, r.FindingKey, ct);
        if (state is null) return ApplicationError.NotFound("FINDING_NOT_FOUND", "Finding was not found.");

        Guid? organizationId = null;
        if (r.AssigneeUserId.HasValue)
        {
            var member = await projectMembers.GetMembershipAsync(r.ProjectId, r.AssigneeUserId.Value, ct);
            if (member is null || member.Status != MembershipStatus.Active ||
                !await auth.HasPermissionAsync(r.AssigneeUserId.Value, r.ProjectId, Permissions.ProjectsRead, ct))
                return ApplicationError.Validation("VALIDATION_ERROR", "Assignee must be an active member of this project.");
            organizationId = member.OrganizationId;
        }

        var now = clock.UtcNow;
        var previousAssignee = state.AssigneeUserId;
        state.Assign(r.AssigneeUserId, r.Priority, r.DueDate, now);
        var notifyAssignee = r.AssigneeUserId.HasValue && r.AssigneeUserId.Value != r.ActorId && r.AssigneeUserId != previousAssignee;

        if (notifyAssignee)
        {
            var target = new GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.NotificationTargetDto(
                "finding", organizationId, r.ProjectId, state.StableFindingKey, state.StableFindingKey);
            var payload = GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.SerializePayload(
                "finding_assigned",
                new Dictionary<string, string> { ["findingKey"] = state.StableFindingKey, ["ruleCode"] = state.RuleCode },
                target,
                "open_finding");
            var link = GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.BuildCanonicalLink(target);
            await store.AddNotificationAsync(Notification.Create(
                r.AssigneeUserId!.Value, r.ProjectId, "finding_assigned",
                "Finding assigned",
                "A team member assigned a finding to you.",
                link, now, null, "analysis", "info", payload, r.ActorId), ct);
        }

        await audit.WriteAuditAsync(r.ActorId, r.ProjectId, "finding.assigned", "finding", state.Id, "succeeded",
            new { state.StableFindingKey, state.AssigneeUserId, state.Priority, state.DueDate }, ct);
        await activity.WriteAsync(r.ProjectId, r.ActorId, "finding.assigned", "finding", state.StableFindingKey, ActivityStatus.Succeeded, r.CorrelationId, null, ct);
        await unitOfWork.SaveChangesAsync(ct);

        if (notifyAssignee && realtime is not null)
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("notification.created", ProjectId: r.ProjectId, UserId: r.AssigneeUserId), ct);
        return (await store.GetFindingDetailAsync(r.ProjectId, r.FindingKey, ct))!;
    }
}

public sealed record TransitionFindingStatusCommand(Guid ProjectId, string FindingKey, string Status, string? Reason, string? ResolutionCommitSha, int? ExpectedVersion, Guid ActorId, string CorrelationId)
    : IRequest<Result<FindingDetailDto>>;
public sealed class TransitionFindingStatusCommandHandler(
    ICollaborationStore store,
    IAuthorizationService auth,
    IAuditWriter audit,
    IActivityWriter activity,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<TransitionFindingStatusCommand, Result<FindingDetailDto>>
{
    public async Task<Result<FindingDetailDto>> Handle(TransitionFindingStatusCommand r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.ProjectsRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.FindingsResolve, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to update finding status.");

        var state = await store.GetFindingStateAsync(r.ProjectId, r.FindingKey, ct);
        if (state is null) return ApplicationError.NotFound("FINDING_NOT_FOUND", "Finding was not found.");

        if (r.ExpectedVersion.HasValue && r.ExpectedVersion.Value != state.Version)
            return ApplicationError.Conflict("CONCURRENCY_CONFLICT", "The finding was modified by another user. Reload and retry.");

        FindingWorkflowStatus parsed;
        try { parsed = FindingState.ParseStatus(r.Status); }
        catch (ArgumentException ex) { return ApplicationError.Validation("FINDING_STATE_INVALID", ex.Message); }

        if (parsed is FindingWorkflowStatus.Ignored or FindingWorkflowStatus.FalsePositive &&
            !await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.FindingsSuppress, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Suppressing findings as ignored or false positive requires findings.suppress permission.");

        var now = clock.UtcNow;
        FindingWorkflowStatus previous;
        try { previous = state.TransitionStatus(parsed, r.Reason, r.ResolutionCommitSha, now); }
        catch (ArgumentException ex) { return ApplicationError.Validation("VALIDATION_ERROR", ex.Message); }

        await store.AddFindingStatusHistoryAsync(FindingStatusHistory.Create(
            state.Id, FindingState.ToApiString(previous), FindingState.ToApiString(parsed),
            r.ActorId, r.Reason?.Trim(), r.ResolutionCommitSha?.Trim(), now), ct);
        await audit.WriteAuditAsync(r.ActorId, r.ProjectId, "finding.status_changed", "finding", state.Id, "succeeded",
            new { state.StableFindingKey, from = FindingState.ToApiString(previous), to = FindingState.ToApiString(parsed), r.Reason, r.ResolutionCommitSha }, ct);
        await activity.WriteAsync(r.ProjectId, r.ActorId, "finding.status_changed", "finding", state.StableFindingKey, ActivityStatus.Succeeded, r.CorrelationId, null, ct);
        await unitOfWork.SaveChangesAsync(ct);

        return (await store.GetFindingDetailAsync(r.ProjectId, r.FindingKey, ct))!;
    }
}

public sealed record AddFindingCommentCommand(Guid ProjectId, string FindingKey, string Content, Guid ActorId, string CorrelationId)
    : IRequest<Result<FindingDetailDto>>;
public sealed class AddFindingCommentCommandHandler(
    ICollaborationStore store,
    IAuthorizationService auth,
    IActivityWriter activity,
    IUnitOfWork unitOfWork,
    IClock clock, IWorkspaceRealtimePublisher? realtime = null) : IRequestHandler<AddFindingCommentCommand, Result<FindingDetailDto>>
{
    public async Task<Result<FindingDetailDto>> Handle(AddFindingCommentCommand r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.ProjectsRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.FindingsComment, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to comment on findings.");

        if (string.IsNullOrWhiteSpace(r.Content) || r.Content.Trim().Length > 4000)
            return ApplicationError.Validation("VALIDATION_ERROR", "Comment content must be between 1 and 4000 characters.");

        var state = await store.GetFindingStateAsync(r.ProjectId, r.FindingKey, ct);
        if (state is null) return ApplicationError.NotFound("FINDING_NOT_FOUND", "Finding was not found.");

        var now = clock.UtcNow;
        await store.AddCommentAsync(Comment.Create(r.ProjectId, r.ActorId, "finding", state.StableFindingKey, r.Content.Trim(), null, now), ct);

        var notifyAssignee = state.AssigneeUserId.HasValue &&
            state.AssigneeUserId.Value != r.ActorId &&
            await auth.HasPermissionAsync(state.AssigneeUserId.Value, r.ProjectId, Permissions.ProjectsRead, ct);
        if (notifyAssignee)
        {
            var target = new GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.NotificationTargetDto(
                "finding", null, r.ProjectId, state.StableFindingKey, state.StableFindingKey);
            var payload = GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.SerializePayload(
                "finding_commented",
                new Dictionary<string, string> { ["findingKey"] = state.StableFindingKey, ["ruleCode"] = state.RuleCode },
                target,
                "open_finding");
            var link = GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.BuildCanonicalLink(target);
            await store.AddNotificationAsync(Notification.Create(
                state.AssigneeUserId!.Value, r.ProjectId, "finding_commented",
                "New finding comment",
                "A team member commented on your finding.",
                link, now, null, "discussion", "info", payload, r.ActorId), ct);
        }

        await activity.WriteAsync(r.ProjectId, r.ActorId, "finding.commented", "finding", state.StableFindingKey, ActivityStatus.Succeeded, r.CorrelationId, null, ct);
        await unitOfWork.SaveChangesAsync(ct);

        if (notifyAssignee && realtime is not null)
            await realtime.PublishAsync(new WorkspaceRealtimeEvent("notification.created", ProjectId: r.ProjectId, UserId: state.AssigneeUserId), ct);
        return (await store.GetFindingDetailAsync(r.ProjectId, r.FindingKey, ct))!;
    }
}

// --- Notifications ---

public sealed record ListNotificationsQuery(
    Guid ActorId,
    bool UnreadOnly,
    int Page,
    int PageSize,
    string? Category = null,
    Guid? ProjectId = null,
    bool IncludeArchived = false) : IRequest<Result<PagedResult<NotificationItemDto>>>;

public sealed class ListNotificationsQueryHandler(ICollaborationStore store) : IRequestHandler<ListNotificationsQuery, Result<PagedResult<NotificationItemDto>>>
{
    public async Task<Result<PagedResult<NotificationItemDto>>> Handle(ListNotificationsQuery r, CancellationToken ct)
        => await store.GetUserNotificationsAsync(
            r.ActorId,
            r.UnreadOnly,
            Math.Max(1, r.Page),
            Math.Clamp(r.PageSize, 1, 50),
            ct,
            r.Category,
            r.ProjectId,
            r.IncludeArchived);
}

public sealed record MarkNotificationReadCommand(Guid ActorId, Guid NotificationId) : IRequest<Result>;
public sealed class MarkNotificationReadCommandHandler(ICollaborationStore store, IUnitOfWork unitOfWork) : IRequestHandler<MarkNotificationReadCommand, Result>
{
    public async Task<Result> Handle(MarkNotificationReadCommand r, CancellationToken ct)
    {
        var updated = await store.MarkNotificationReadAsync(r.ActorId, r.NotificationId, ct);
        if (!updated) return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Notification was not found.");
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed record MarkNotificationUnreadCommand(Guid ActorId, Guid NotificationId) : IRequest<Result>;
public sealed class MarkNotificationUnreadCommandHandler(ICollaborationStore store, IUnitOfWork unitOfWork) : IRequestHandler<MarkNotificationUnreadCommand, Result>
{
    public async Task<Result> Handle(MarkNotificationUnreadCommand r, CancellationToken ct)
    {
        var updated = await store.MarkNotificationUnreadAsync(r.ActorId, r.NotificationId, ct);
        if (!updated) return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Notification was not found.");
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed record ArchiveNotificationCommand(Guid ActorId, Guid NotificationId) : IRequest<Result>;
public sealed class ArchiveNotificationCommandHandler(ICollaborationStore store, IUnitOfWork unitOfWork) : IRequestHandler<ArchiveNotificationCommand, Result>
{
    public async Task<Result> Handle(ArchiveNotificationCommand r, CancellationToken ct)
    {
        var updated = await store.ArchiveNotificationAsync(r.ActorId, r.NotificationId, ct);
        if (!updated) return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Notification was not found.");
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed record MarkAllNotificationsReadCommand(Guid ActorId) : IRequest<Result>;
public sealed class MarkAllNotificationsReadCommandHandler(ICollaborationStore store, IUnitOfWork unitOfWork) : IRequestHandler<MarkAllNotificationsReadCommand, Result>
{
    public async Task<Result> Handle(MarkAllNotificationsReadCommand r, CancellationToken ct)
    {
        await store.MarkAllNotificationsReadAsync(r.ActorId, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed record GetActionRequiredQuery(Guid ActorId, Guid? ProjectId = null, int Limit = 50) : IRequest<Result<ActionRequiredSummaryDto>>;
public sealed class GetActionRequiredQueryHandler(ICollaborationStore store) : IRequestHandler<GetActionRequiredQuery, Result<ActionRequiredSummaryDto>>
{
    public async Task<Result<ActionRequiredSummaryDto>> Handle(GetActionRequiredQuery r, CancellationToken ct)
        => await store.GetActionRequiredAsync(r.ActorId, r.ProjectId, Math.Clamp(r.Limit, 1, 100), ct);
}

// --- Dashboard ---

public sealed record GetProjectDashboardQuery(Guid ProjectId, Guid ActorId) : IRequest<Result<ProjectDashboardDto>>;
public sealed class GetProjectDashboardQueryHandler(ICollaborationStore store, IAuthorizationService auth, IClock clock)
    : IRequestHandler<GetProjectDashboardQuery, Result<ProjectDashboardDto>>
{
    public async Task<Result<ProjectDashboardDto>> Handle(GetProjectDashboardQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.ProjectsRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        var dto = await store.GetProjectDashboardAsync(r.ProjectId, clock.UtcNow, ct);
        return dto is null ? ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.") : dto;
    }
}

// --- Reports (Async Durable Worker via Outbox — FR-25) ---

public sealed record CreateReportExportCommand(
    Guid ProjectId,
    Guid ActorId,
    string Format,
    string? BaseCommitSha,
    string? HeadCommitSha,
    string CorrelationId,
    string? IdempotencyKey = null,
    string? OutputLocale = null,
    bool IncludeAiAdvisory = true) : IRequest<Result<ReportExportDto>>;

public sealed class CreateReportExportCommandHandler(
    ICollaborationStore store,
    IProjectIntelligenceStore intelligence,
    IProjectRepository projects,
    IGitRepositoryRepository repositories,
    IJobRepository jobs,
    IOutboxWriter outbox,
    IAuthorizationService auth,
    IAuditWriter audit,
    IActivityWriter activity,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<CreateReportExportCommand, Result<ReportExportDto>>
{
    public async Task<Result<ReportExportDto>> Handle(CreateReportExportCommand r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.ProjectsRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.ReportsExport, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to export reports.");

        var fmt = (r.Format ?? "pdf").Trim().ToLowerInvariant();
        if (fmt is not ("pdf" or "json" or "csv"))
            return ApplicationError.Validation("VALIDATION_ERROR", "Report format must be pdf, json, or csv.");

        if (!OutputLocales.TryNormalize(r.OutputLocale, out var outputLocale))
            return ApplicationError.Validation("UNSUPPORTED_OUTPUT_LOCALE", "Output locale must be one of: vi-VN, en-US.");

        var project = await projects.GetByIdAsync(r.ProjectId, ct);
        if (project is null || project.DeletedAt is not null || project.Status is ProjectStatus.Deleted or ProjectStatus.Deleting)
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");

        // Validate that completed deterministic analysis exists before queueing export — never invent fallback metadata.
        var headHealth = await intelligence.GetRevisionHealthAsync(r.ProjectId, string.IsNullOrWhiteSpace(r.HeadCommitSha) ? "latest" : r.HeadCommitSha.Trim(), ct);
        if (headHealth is null)
            return ApplicationError.Conflict("ANALYSIS_INCOMPLETE", "Completed deterministic analysis for the target revision is required before exporting a report.");

        string? resolvedBaseSha = null;
        if (!string.IsNullOrWhiteSpace(r.BaseCommitSha))
        {
            var baseHealth = await intelligence.GetRevisionHealthAsync(r.ProjectId, r.BaseCommitSha.Trim(), ct);
            if (baseHealth is null)
                return ApplicationError.Conflict("ANALYSIS_INCOMPLETE", "Completed deterministic analysis for the base comparison revision is required before exporting a comparison report.");
            resolvedBaseSha = baseHealth.CommitSha;
        }

        var now = clock.UtcNow;
        var reportType = resolvedBaseSha is not null ? "revision_comparison" : "project_health";
        var triggerKey = !string.IsNullOrWhiteSpace(r.IdempotencyKey)
            ? $"report:{r.ProjectId:N}:{r.IdempotencyKey.Trim()}"
            : $"report:{r.ProjectId:N}:{fmt}:{outputLocale}:{resolvedBaseSha ?? "none"}:{headHealth.CommitSha}:{Guid.NewGuid():N}";

        if (!string.IsNullOrWhiteSpace(r.IdempotencyKey))
        {
            var existingJob = await jobs.GetByIdempotencyKeyAsync(r.ProjectId, JobType.GenerateReport, triggerKey, ct);
            if (existingJob is not null)
            {
                var existingReport = await store.GetReportExportByJobIdAsync(existingJob.Id, ct);
                if (existingReport is not null)
                {
                    return new ReportExportDto(
                        existingReport.Id, existingReport.ProjectId, existingReport.Type, existingReport.Format,
                        existingReport.Status.ToString(), existingReport.BaseCommitSha, existingReport.HeadCommitSha,
                        existingReport.ProvenanceJson, existingReport.ExpiresAt, existingReport.CreatedAt, existingReport.JobId,
                        null, existingReport.OutputLocale, existingReport.IncludeAiAdvisory);
                }
            }
        }

        var repo = await repositories.GetByProjectIdAsync(r.ProjectId, ct);
        var export = ReportExport.Create(
            r.ProjectId, reportType, now, fmt, resolvedBaseSha, headHealth.CommitSha, null, r.ActorId, null, outputLocale, r.IncludeAiAdvisory);

        var payloadJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            reportExportId = export.Id,
            format = fmt,
            baseCommitSha = resolvedBaseSha,
            headCommitSha = headHealth.CommitSha,
            outputLocale,
            includeAiAdvisory = r.IncludeAiAdvisory,
            reportType
        });

        var job = GodForge.Domain.Entities.Ops.Job.Create(
            r.ProjectId,
            repo?.Id,
            JobType.GenerateReport,
            GodForge.Application.Common.Constants.WorkerQueueNames.ReportExport,
            priority: 1,
            payloadJson,
            triggerKey,
            maxAttempts: 3,
            r.ActorId,
            r.CorrelationId,
            availableAt: now,
            now);

        export.AttachJob(job.Id);

        await jobs.AddAsync(job, ct);
        await store.AddPendingReportExportAsync(export, ct);

        await outbox.EnqueueAsync(
            GodForge.Application.Common.Constants.WorkerQueueNames.ReportExport,
            new GodForge.Application.Common.Models.Messages.ReportExportJobMessage
            {
                JobId = job.Id,
                ProjectId = r.ProjectId,
                OrganizationId = project.OrganizationId,
                RepositoryId = repo?.Id,
                ReportExportId = export.Id,
                Format = fmt,
                BaseCommitSha = resolvedBaseSha,
                HeadCommitSha = headHealth.CommitSha,
                RequestedByUserId = r.ActorId,
                OutputLocale = outputLocale,
                IncludeAiAdvisory = r.IncludeAiAdvisory,
                CorrelationId = r.CorrelationId,
                InputHash = triggerKey,
                CreatedAt = now
            },
            ct);

        await audit.WriteAuditAsync(r.ActorId, r.ProjectId, "report.export_requested", "report_export", export.Id, "succeeded",
            new { format = fmt, type = reportType, outputLocale, includeAiAdvisory = r.IncludeAiAdvisory, baseSha = resolvedBaseSha, headSha = headHealth.CommitSha, jobId = job.Id }, ct);
        await activity.WriteAsync(r.ProjectId, r.ActorId, "report.export_requested", "report_export", export.Id.ToString(), ActivityStatus.Succeeded, r.CorrelationId, null, ct);
        await unitOfWork.SaveChangesAsync(ct);

        return new ReportExportDto(export.Id, export.ProjectId, export.Type, export.Format, export.Status.ToString(),
            export.BaseCommitSha, export.HeadCommitSha, export.ProvenanceJson, export.ExpiresAt, export.CreatedAt, export.JobId,
            null, export.OutputLocale, export.IncludeAiAdvisory);
    }
}

public sealed record GetReportExportQuery(Guid ProjectId, Guid ReportId, Guid ActorId) : IRequest<Result<ReportExportDto>>;
public sealed class GetReportExportQueryHandler(ICollaborationStore store, IAuthorizationService auth)
    : IRequestHandler<GetReportExportQuery, Result<ReportExportDto>>
{
    public async Task<Result<ReportExportDto>> Handle(GetReportExportQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Report export was not found.");
        var export = await store.GetReportExportByIdAsync(r.ProjectId, r.ReportId, ct);
        if (export is null)
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Report export was not found.");
        string? checksum = null;
        if (!string.IsNullOrWhiteSpace(export.ProvenanceJson))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(export.ProvenanceJson);
                if (doc.RootElement.TryGetProperty("sha256Checksum", out var cs) && cs.ValueKind == System.Text.Json.JsonValueKind.String)
                    checksum = cs.GetString();
            }
            catch (System.Text.Json.JsonException) { }
        }
        return new ReportExportDto(export.Id, export.ProjectId, export.Type, export.Format, export.Status.ToString(),
            export.BaseCommitSha, export.HeadCommitSha, export.ProvenanceJson, export.ExpiresAt, export.CreatedAt, export.JobId, checksum,
            export.OutputLocale, export.IncludeAiAdvisory);
    }
}

public sealed record ListReportExportsQuery(Guid ProjectId, Guid ActorId, int Page, int PageSize) : IRequest<Result<PagedResult<ReportExportDto>>>;
public sealed class ListReportExportsQueryHandler(ICollaborationStore store, IAuthorizationService auth)
    : IRequestHandler<ListReportExportsQuery, Result<PagedResult<ReportExportDto>>>
{
    public async Task<Result<PagedResult<ReportExportDto>>> Handle(ListReportExportsQuery r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AnalysisRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        return await store.GetReportExportsAsync(r.ProjectId, Math.Max(1, r.Page), Math.Clamp(r.PageSize, 1, 50), ct);
    }
}
