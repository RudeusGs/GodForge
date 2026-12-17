using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Collaboration;
using GodForge.Domain.Entities.Storage;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/projects/{projectId:guid}")]
public sealed class DashboardAndReportsController(
    IMediator mediator,
    ICurrentUser currentUser,
    ICollaborationStore collabStore,
    IObjectStorageService storage,
    Application.Common.Security.IAuthorizationService authorization,
    IUnitOfWork unitOfWork,
    IClock clock) : BaseApiController
{
    public sealed record CreateReportRequest(
        string Format = "pdf",
        string? BaseCommitSha = null,
        string? HeadCommitSha = null,
        string? OutputLocale = null,
        bool IncludeAiAdvisory = true);

    private Guid ActorId => RequireActorId(currentUser);

    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard(Guid projectId, CancellationToken ct)
        => HandleResult(await mediator.Send(new GetProjectDashboardQuery(projectId, ActorId), ct));

    [HttpGet("reports")]
    public async Task<IActionResult> ListReports(Guid projectId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => HandleResult(await mediator.Send(new ListReportExportsQuery(projectId, ActorId, page, pageSize), ct));

    [HttpGet("reports/{reportId:guid}")]
    public async Task<IActionResult> GetReport(Guid projectId, Guid reportId, CancellationToken ct)
        => HandleResult(await mediator.Send(new GetReportExportQuery(projectId, reportId, ActorId), ct));

    [HttpPost("reports")]
    public async Task<IActionResult> CreateReport(Guid projectId, [FromBody] CreateReportRequest? request, CancellationToken ct)
    {
        var idempotencyKey = Request.Headers["Idempotency-Key"].FirstOrDefault();
        var res = await mediator.Send(new CreateReportExportCommand(
            projectId,
            ActorId,
            request?.Format ?? "pdf",
            request?.BaseCommitSha,
            request?.HeadCommitSha,
            CorrelationId,
            idempotencyKey,
            request?.OutputLocale,
            request?.IncludeAiAdvisory ?? true), ct);
        return res.IsSuccess
            ? Accepted($"/api/v1/projects/{projectId}/reports/{res.Value.Id}", new ApiResponse<ReportExportDto> { Data = res.Value, Meta = new ApiMeta { CorrelationId = CorrelationId } })
            : HandleResult(res);
    }

    [HttpPost("reports/{reportId:guid}/download")]
    public async Task<IActionResult> RequestReportDownload(Guid projectId, Guid reportId, CancellationToken ct)
    {
        if (!await authorization.HasPermissionAsync(ActorId, projectId, Permissions.AnalysisRead, ct))
            return NotFound();
        var export = await collabStore.GetReportExportByIdAsync(projectId, reportId, ct);
        if (export is null || string.Equals(export.Type, "ai_context_export", StringComparison.Ordinal))
            return NotFound();
        if (export.Status != Domain.Enums.ProcessingStatus.Ready || string.IsNullOrWhiteSpace(export.FilePath))
            return Conflict(new { error = new { code = "REPORT_NOT_READY", message = $"Report export is currently {export.Status}.", correlationId = CorrelationId } });
        if (export.ExpiresAt.HasValue && export.ExpiresAt.Value <= clock.UtcNow)
            return StatusCode(410, new { error = new { code = "REPORT_EXPIRED", message = "This report export has expired under retention policy.", correlationId = CorrelationId } });

        var signed = storage.CreateSignedDownloadUrl(export.FilePath, $"/api/v1/projects/{projectId}/reports/{reportId}/content");
        if (export.ArtifactId.HasValue)
        {
            await collabStore.AddArtifactAccessLogAsync(ArtifactAccessLog.Create(export.ArtifactId.Value, ActorId, null, "download_requested", clock.UtcNow), ct);
            await unitOfWork.SaveChangesAsync(ct);
        }

        return Ok(new ApiResponse<object>
        {
            Data = new { reportId = export.Id, format = export.Format, fileName = $"godforge-report-{export.Id:N}.{export.Format}", downloadUrl = signed.DownloadUrl, expiresAt = signed.ExpiresAt, isExternalSignedUrl = signed.IsExternalSignedUrl },
            Meta = new ApiMeta { CorrelationId = CorrelationId }
        });
    }

    [HttpGet("reports/{reportId:guid}/content")]
    public async Task<IActionResult> DownloadReportContent(Guid projectId, Guid reportId, CancellationToken ct)
    {
        if (!await authorization.HasPermissionAsync(ActorId, projectId, Permissions.AnalysisRead, ct))
            return NotFound();
        var export = await collabStore.GetReportExportByIdAsync(projectId, reportId, ct);
        if (export is null || string.Equals(export.Type, "ai_context_export", StringComparison.Ordinal))
            return NotFound();
        if (export.Status != Domain.Enums.ProcessingStatus.Ready || string.IsNullOrWhiteSpace(export.FilePath))
            return Conflict(new { error = new { code = "REPORT_NOT_READY", message = "Report export is not ready for download.", correlationId = CorrelationId } });
        if (export.ExpiresAt.HasValue && export.ExpiresAt.Value <= clock.UtcNow)
            return StatusCode(410, new { error = new { code = "REPORT_EXPIRED", message = "This report export has expired.", correlationId = CorrelationId } });

        var bytes = await storage.GetObjectBytesAsync(export.FilePath, ct);
        if (bytes is null) return NotFound();

        if (export.ArtifactId.HasValue)
        {
            await collabStore.AddArtifactAccessLogAsync(ArtifactAccessLog.Create(export.ArtifactId.Value, ActorId, null, "content_downloaded", clock.UtcNow), ct);
            await unitOfWork.SaveChangesAsync(ct);
        }

        var contentType = export.Format switch
        {
            "pdf" => "application/pdf",
            "csv" => "text/csv; charset=utf-8",
            _ => "application/json"
        };
        Response.Headers.CacheControl = "private, no-store";
        return File(bytes, contentType, $"godforge-report-{export.Id:N}.{export.Format}");
    }
}
