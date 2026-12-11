using System.Text.Json;
using GodForge.Api.Services;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Application.Features.Intelligence.Queries;
using GodForge.Domain.Entities.Storage;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

/// <summary>
/// The Code Intelligence API of a project revision.
/// </summary>
/// <remarks>
/// <para>
/// Every endpoint is bound to a single immutable revision. The revision is
/// either named explicitly through the commit SHA or resolved to the latest
/// analyzed snapshot of the project. A graph, its symbols and its source
/// therefore always describe the same commit.
/// </para>
/// <para>
/// The endpoints are read-only projections of the canonical analysis. They
/// never recompute the analysis on the request path and never return the
/// complete symbol graph of a project.
/// </para>
/// </remarks>
[Authorize]
[Route("api/v1/projects/{projectId:guid}/code-intelligence")]
public sealed class CodeIntelligenceController(
    IMediator mediator,
    ICurrentUser currentUser,
    ICollaborationStore collabStore,
    IObjectStorageService storage,
    Application.Common.Security.IAuthorizationService authorization,
    IUnitOfWork unitOfWork,
    IClock clock) : BaseApiController
{
    private Guid ActorId => RequireActorId(currentUser);

    /// <summary>
    /// The architecture overview: the derived modules and their aggregated
    /// relationships. This is the default view of the Code Intelligence
    /// workspace.
    /// </summary>
    [HttpGet("feature")]
    public async Task<IActionResult> GetFeature(Guid projectId, [FromQuery] string moduleKey,
        [FromQuery] string? commitSha = null, [FromQuery] int filePage = 1,
        [FromQuery] string? focusNodeKey = null, [FromQuery] int relationshipPage = 1, CancellationToken ct = default)
        => HandleResult(await mediator.Send(new GetFeatureGraphQuery(projectId, commitSha, ActorId, moduleKey, filePage, focusNodeKey, relationshipPage), ct));

    [HttpGet("architecture")]
    public async Task<IActionResult> GetArchitecture(
        Guid projectId,
        [FromQuery] string? commitSha = null,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(new GetArchitectureOverviewQuery(projectId, commitSha, ActorId), ct));

    /// <summary>
    /// Searches the symbol table of the revision.
    /// </summary>
    [HttpGet("symbols")]
    public async Task<IActionResult> SearchSymbols(
        Guid projectId,
        [FromQuery] string? commitSha = null,
        [FromQuery] string? q = null,
        [FromQuery] string? kind = null,
        [FromQuery] string? moduleKey = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new SearchSymbolsQuery(projectId, commitSha, ActorId, q, kind, moduleKey, page, pageSize), ct));

    /// <summary>
    /// Resolves the declaration of a symbol. Used by "go to definition".
    /// </summary>
    /// <remarks>
    /// When several declarations match, all candidates are returned so the
    /// caller can present a candidate selector instead of silently choosing
    /// one.
    /// </remarks>
    [HttpGet("symbols/definition")]
    public async Task<IActionResult> GetDefinition(
        Guid projectId,
        [FromQuery] string? commitSha = null,
        [FromQuery] string? symbolId = null,
        [FromQuery] string? qualifiedName = null,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new GetSymbolDefinitionQuery(projectId, commitSha, ActorId, symbolId, qualifiedName), ct));

    /// <summary>
    /// Finds all indexed references to a symbol within the revision.
    /// </summary>
    [HttpGet("symbols/{symbolId}/references")]
    public async Task<IActionResult> GetReferences(
        Guid projectId,
        string symbolId,
        [FromQuery] string? commitSha = null,
        [FromQuery] string? kind = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new GetSymbolReferencesQuery(projectId, commitSha, ActorId, symbolId, kind, page, pageSize), ct));

    /// <summary>
    /// Loads the evidence of the relationship between two files.
    /// </summary>
    [HttpGet("relationships/evidence")]
    public async Task<IActionResult> GetRelationshipEvidence(
        Guid projectId,
        [FromQuery] string sourceFilePath,
        [FromQuery] string targetFilePath,
        [FromQuery] string? commitSha = null, [FromQuery] string? kind = null,
        [FromQuery] bool resolvedOnly = false, [FromQuery] int page = 1,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new GetRelationshipEvidenceQuery(projectId, commitSha, ActorId, sourceFilePath, targetFilePath, kind, resolvedOnly, page), ct));

    /// <summary>
    /// Loads the underlying file relationships of an aggregated module edge.
    /// </summary>
    [HttpGet("relationships/modules")]
    public async Task<IActionResult> GetModuleRelationshipByQuery(Guid projectId,
        [FromQuery] string sourceModuleKey, [FromQuery] string targetModuleKey,
        [FromQuery] string? commitSha = null, [FromQuery] int page = 1, CancellationToken ct = default)
        => HandleResult(await mediator.Send(new GetModuleRelationshipEvidenceQuery(projectId, commitSha, ActorId, sourceModuleKey, targetModuleKey, page), ct));

    [HttpGet("relationships/modules/{sourceModuleKey}/{targetModuleKey}")]
    public async Task<IActionResult> GetModuleRelationshipEvidence(
        Guid projectId,
        string sourceModuleKey,
        string targetModuleKey,
        [FromQuery] string? commitSha = null,
        [FromQuery] int page = 1,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new GetModuleRelationshipEvidenceQuery(projectId, commitSha, ActorId, sourceModuleKey, targetModuleKey, page), ct));

    /// <summary>
    /// The bounded call hierarchy of a function.
    /// </summary>
    [HttpGet("call-hierarchy")]
    public async Task<IActionResult> GetCallHierarchy(
        Guid projectId,
        [FromQuery] string symbolId,
        [FromQuery] string? commitSha = null,
        [FromQuery] int depth = 1,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new GetCallHierarchyQuery(projectId, commitSha, ActorId, symbolId, depth), ct));

    /// <summary>
    /// The signal relationships of the revision.
    /// </summary>
    [HttpGet("signals")]
    public async Task<IActionResult> GetSignals(
        Guid projectId,
        [FromQuery] string? commitSha = null,
        [FromQuery] string? signalName = null,
        [FromQuery] int page = 1,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new GetSignalRelationshipsQuery(projectId, commitSha, ActorId, signalName, page), ct));

    /// <summary>
    /// The usages of a variable or property.
    /// </summary>
    [HttpGet("variables/{symbolId}/usage")]
    public async Task<IActionResult> GetVariableUsage(
        Guid projectId,
        string symbolId,
        [FromQuery] string? commitSha = null,
        [FromQuery] int page = 1,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new GetVariableUsageQuery(projectId, commitSha, ActorId, symbolId, page), ct));

    /// <summary>
    /// Executes the unified server-side filtered dependency graph query.
    /// Filtering occurs strictly before pagination, and source/target node types are evaluated independently.
    /// </summary>
    [HttpPost("graph/query")]
    public async Task<IActionResult> QueryFilteredGraph(
        Guid projectId,
        [FromBody] FilteredGraphFilterSpec? filter,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new QueryFilteredGraphQuery(projectId, ActorId, filter ?? new FilteredGraphFilterSpec()), ct));

    /// <summary>
    /// Returns the deterministic revision-bound architecture summary (totals independent of UI pagination).
    /// </summary>
    [HttpGet("summary")]
    public async Task<IActionResult> GetArchitectureSummary(
        Guid projectId,
        [FromQuery] string? commitSha = null,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new GetArchitectureSummaryQuery(projectId, commitSha, ActorId), ct));

    /// <summary>
    /// Returns the module-by-module Dependency Structure Matrix (DSM) with strict per-metric separation.
    /// </summary>
    [HttpGet("matrix")]
    public async Task<IActionResult> GetDependencyMatrix(
        Guid projectId,
        [FromQuery] string? commitSha = null,
        [FromQuery] string? metric = null,
        [FromQuery] string[]? referenceKinds = null,
        [FromQuery] string[]? resolutionStatuses = null,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new GetDependencyMatrixQuery(
                projectId,
                commitSha,
                ActorId,
                metric,
                referenceKinds,
                resolutionStatuses,
                search,
                sort,
                page,
                pageSize), ct));

    /// <summary>
    /// Finds bounded shortest directed dependency paths between files, modules, or symbols.
    /// </summary>
    [HttpGet("paths")]
    public async Task<IActionResult> FindDependencyPaths(
        Guid projectId,
        [FromQuery] string sourceType,
        [FromQuery] string sourceId,
        [FromQuery] string targetType,
        [FromQuery] string targetId,
        [FromQuery] string? commitSha = null,
        [FromQuery] int maxDepth = 6,
        [FromQuery] int maxPaths = 5,
        [FromQuery] bool includeReverse = false,
        [FromQuery] string[]? relationKinds = null,
        [FromQuery] bool includeSymbolRefs = true,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new FindDependencyPathsQuery(
                projectId,
                commitSha,
                ActorId,
                sourceType,
                sourceId,
                targetType,
                targetId,
                maxDepth,
                maxPaths,
                includeReverse,
                relationKinds,
                includeSymbolRefs), ct));

    /// <summary>
    /// Returns factual architecture hotspots (fan-in, fan-out, referenced symbols, shared resources, cycles, churn).
    /// </summary>
    [HttpGet("hotspots")]
    public async Task<IActionResult> GetArchitectureHotspots(
        Guid projectId,
        [FromQuery] string? commitSha = null,
        [FromQuery] int limit = 15,
        [FromQuery] string? baseCommitSha = null,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new GetArchitectureHotspotsQuery(projectId, commitSha, ActorId, limit, baseCommitSha), ct));

    /// <summary>
    /// Returns a server-computed estimate (file/symbol/reference counts, estimated bytes and approximate tokens) for an AI Context Export.
    /// </summary>
    [HttpPost("context-exports/estimate")]
    public async Task<IActionResult> EstimateAiContextExport(
        Guid projectId,
        [FromBody] AiContextExportRequest? request,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new EstimateAiContextExportQuery(projectId, ActorId, request ?? new AiContextExportRequest()), ct));

    /// <summary>
    /// Queues a durable asynchronous AI Context Export job (JSON, XML, Markdown, or structured ZIP Context Pack).
    /// </summary>
    [HttpPost("context-exports")]
    public async Task<IActionResult> CreateAiContextExport(
        Guid projectId,
        [FromBody] AiContextExportRequest? request,
        CancellationToken ct = default)
    {
        var idempotencyKey = Request.Headers["Idempotency-Key"].FirstOrDefault();
        var res = await mediator.Send(new CreateAiContextExportCommand(
            projectId,
            ActorId,
            request ?? new AiContextExportRequest(),
            CorrelationId,
            idempotencyKey), ct);

        return res.IsSuccess
            ? Accepted(
                $"/api/v1/projects/{projectId}/code-intelligence/context-exports/{res.Value.Id}",
                new ApiResponse<AiContextExportItemDto>
                {
                    Data = res.Value,
                    Meta = new ApiMeta { CorrelationId = CorrelationId }
                })
            : HandleResult(res);
    }

    /// <summary>
    /// Lists AI Context Export records for the project.
    /// </summary>
    [HttpGet("context-exports")]
    public async Task<IActionResult> ListAiContextExports(
        Guid projectId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new ListAiContextExportsQuery(projectId, ActorId, page, pageSize), ct));

    /// <summary>
    /// Gets metadata and status of a single AI Context Export.
    /// </summary>
    [HttpGet("context-exports/{exportId:guid}")]
    public async Task<IActionResult> GetAiContextExport(
        Guid projectId,
        Guid exportId,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(
            new GetAiContextExportQuery(projectId, exportId, ActorId), ct));

    /// <summary>
    /// Requests a short-lived authorized download URL for a completed AI Context Export.
    /// Re-verifies project permissions (including RepositoryRead if the export contains source).
    /// </summary>
    [HttpPost("context-exports/{exportId:guid}/download")]
    public async Task<IActionResult> RequestAiContextExportDownload(
        Guid projectId,
        Guid exportId,
        CancellationToken ct = default)
    {
        var (export, errorResult) = await AuthorizeContextExportDownloadAsync(projectId, exportId, ct);
        if (errorResult is not null)
            return errorResult;

        var fileName = ExtractFileName(export!);
        var signed = storage.CreateSignedDownloadUrl(
            export!.FilePath!,
            $"/api/v1/projects/{projectId}/code-intelligence/context-exports/{exportId}/content");

        if (export.ArtifactId.HasValue)
        {
            await collabStore.AddArtifactAccessLogAsync(
                ArtifactAccessLog.Create(export.ArtifactId.Value, ActorId, null, "ai_context_download_requested", clock.UtcNow),
                ct);
            await unitOfWork.SaveChangesAsync(ct);
        }

        return Ok(new ApiResponse<object>
        {
            Data = new
            {
                exportId = export.Id,
                format = export.Format,
                fileName,
                downloadUrl = signed.DownloadUrl,
                expiresAt = signed.ExpiresAt,
                isExternalSignedUrl = signed.IsExternalSignedUrl
            },
            Meta = new ApiMeta { CorrelationId = CorrelationId }
        });
    }

    /// <summary>
    /// Streams the AI Context Export artifact directly to the caller without buffering into memory.
    /// </summary>
    [HttpGet("context-exports/{exportId:guid}/content")]
    public async Task<IActionResult> DownloadAiContextExportContent(
        Guid projectId,
        Guid exportId,
        CancellationToken ct = default)
    {
        var (export, errorResult) = await AuthorizeContextExportDownloadAsync(projectId, exportId, ct);
        if (errorResult is not null)
            return errorResult;

        var stream = await storage.GetObjectStreamAsync(export!.FilePath!, ct);
        if (stream is null)
            return NotFound(ApiErrorResponseFactory.Create(HttpContext, "RESOURCE_NOT_FOUND", "Context export artifact was not found."));

        var contentType = export.Format switch
        {
            "xml" => "application/xml; charset=utf-8",
            "markdown" => "text/markdown; charset=utf-8",
            "zip" => "application/zip",
            _ => "application/json; charset=utf-8"
        };

        Response.Headers.CacheControl = "private, no-store";
        return File(stream, contentType, ExtractFileName(export), enableRangeProcessing: false);
    }

    private async Task<(ReportExport? Export, IActionResult? ErrorResult)> AuthorizeContextExportDownloadAsync(
        Guid projectId,
        Guid exportId,
        CancellationToken ct)
    {
        if (!await authorization.HasPermissionAsync(ActorId, projectId, Permissions.AnalysisRead, ct))
            return (null, NotFound(ApiErrorResponseFactory.Create(HttpContext, "RESOURCE_NOT_FOUND", "Context export was not found.")));

        if (!await authorization.HasPermissionAsync(ActorId, projectId, Permissions.ReportsExport, ct))
            return (null, StatusCode(StatusCodes.Status403Forbidden, ApiErrorResponseFactory.Create(HttpContext, "SECURITY_FORBIDDEN", "You do not have permission to download project context exports.")));

        var export = await collabStore.GetReportExportByIdAsync(projectId, exportId, ct);
        if (export is null || !string.Equals(export.Type, AiContextExportRules.ExportType, StringComparison.Ordinal))
            return (null, NotFound(ApiErrorResponseFactory.Create(HttpContext, "RESOURCE_NOT_FOUND", "Context export was not found.")));

        if (ContainsSourceContent(export.ProvenanceJson) &&
            !await authorization.HasPermissionAsync(ActorId, projectId, Permissions.RepositoryRead, ct))
        {
            return (null, StatusCode(StatusCodes.Status403Forbidden, ApiErrorResponseFactory.Create(HttpContext, "SECURITY_FORBIDDEN", "Repository read permission is required to download exports containing source code.")));
        }

        if (export.Status != Domain.Enums.ProcessingStatus.Ready || string.IsNullOrWhiteSpace(export.FilePath))
            return (null, Conflict(ApiErrorResponseFactory.Create(HttpContext, "EXPORT_NOT_READY", $"Context export is currently {export.Status}.")));

        if (export.ExpiresAt.HasValue && export.ExpiresAt.Value <= clock.UtcNow)
            return (null, StatusCode(StatusCodes.Status410Gone, ApiErrorResponseFactory.Create(HttpContext, "EXPORT_EXPIRED", "This context export has expired under retention policy.")));

        return (export, null);
    }

    private static bool ContainsSourceContent(string? provenanceJson)
    {
        if (string.IsNullOrWhiteSpace(provenanceJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(provenanceJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("includeFullSource", out var full) && full.ValueKind == JsonValueKind.True)
                return true;
            if (root.TryGetProperty("includeSourceExcerpts", out var excerpts) && excerpts.ValueKind == JsonValueKind.True)
                return true;
        }
        catch (JsonException) { }
        return false;
    }

    private static string ExtractFileName(ReportExport export)
    {
        if (!string.IsNullOrWhiteSpace(export.ProvenanceJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(export.ProvenanceJson);
                if (doc.RootElement.TryGetProperty("fileName", out var fn) &&
                    fn.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(fn.GetString()))
                {
                    return fn.GetString()!;
                }
            }
            catch (JsonException) { }
        }

        var ext = export.Format switch
        {
            "xml" => "xml",
            "markdown" => "md",
            "zip" => "zip",
            _ => "json"
        };
        return $"godforge-ai-context-{export.Id:N}.{ext}";
    }
}
