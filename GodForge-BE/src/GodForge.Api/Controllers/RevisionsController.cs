using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.Analysis.Queries.GetAiAdvisory;
using GodForge.Application.Features.Intelligence.Queries;
using GodForge.Application.Features.Repositories.Commands.TriggerRepositoryAnalysis;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/projects/{projectId:guid}")]
public sealed class RevisionsController(IMediator mediator, ICurrentUser currentUser) : BaseApiController
{
    public sealed record CompareRevisionsRequest(string BaseCommitSha, string HeadCommitSha);
    public sealed record SuppressFindingRequest(string RuleCode, string? FilePath, string? NodePath, string Reason, DateTimeOffset? SuppressedUntil);
    public sealed record TriggerAiAdvisoryRequest(string? Branch, string AnalysisProfile = "health_overview", string? OutputLocale = null);

    private Guid ActorId => RequireActorId(currentUser);

    [HttpGet("revisions")]
    public async Task<IActionResult> ListRevisions(Guid projectId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => HandleResult(await mediator.Send(new ListRevisionsQuery(projectId, ActorId, page, pageSize), ct));

    [HttpGet("revisions/{commitSha}/validation")]
    public async Task<IActionResult> GetValidation(Guid projectId, string commitSha, CancellationToken ct)
        => HandleResult(await mediator.Send(new GetRevisionValidationQuery(projectId, commitSha, ActorId), ct));

    [HttpGet("revisions/{commitSha}/scenes")]
    public async Task<IActionResult> ListScenes(Guid projectId, string commitSha, [FromQuery] string? search = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => HandleResult(await mediator.Send(new ListScenesQuery(projectId, commitSha, ActorId, search, page, pageSize), ct));

    [HttpGet("revisions/{commitSha}/scenes/{sceneId:guid}")]
    public async Task<IActionResult> GetSceneDetail(Guid projectId, string commitSha, Guid sceneId, CancellationToken ct)
        => HandleResult(await mediator.Send(new GetSceneDetailQuery(projectId, commitSha, sceneId, ActorId), ct));

    [HttpGet("revisions/{commitSha}/scripts")]
    public async Task<IActionResult> ListScripts(Guid projectId, string commitSha, [FromQuery] string? search = null, CancellationToken ct = default)
        => HandleResult(await mediator.Send(new ListScriptsQuery(projectId, commitSha, ActorId, search), ct));

    [HttpGet("revisions/{commitSha}/assets")]
    public async Task<IActionResult> ListAssets(
        Guid projectId, string commitSha,
        [FromQuery] string? assetType = null, [FromQuery] string? search = null,
        [FromQuery] bool? onlyOrphans = null, [FromQuery] bool? onlyDuplicates = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? moduleKey = null, [FromQuery] string? folderPrefix = null,
        [FromQuery] long? minSizeBytes = null, [FromQuery] long? maxSizeBytes = null,
        [FromQuery] int? minWidth = null, [FromQuery] int? maxWidth = null,
        [FromQuery] int? minHeight = null, [FromQuery] int? maxHeight = null,
        [FromQuery] string? sortBy = null, CancellationToken ct = default)
        => HandleResult(await mediator.Send(new ListRevisionAssetsQuery(
            projectId, commitSha, ActorId, assetType, search, onlyOrphans, onlyDuplicates, page, pageSize,
            moduleKey, folderPrefix, minSizeBytes, maxSizeBytes, minWidth, maxWidth, minHeight, maxHeight, sortBy), ct));

    [HttpGet("revisions/{commitSha}/graph")]
    public async Task<IActionResult> GetGraph(
        Guid projectId, string commitSha,
        [FromQuery] string? nodeType = null, [FromQuery] string? search = null,
        [FromQuery] string? rootNodeKey = null, [FromQuery] int depth = 3, [FromQuery] bool impact = false, CancellationToken ct = default)
        => HandleResult(await mediator.Send(new GetBoundedGraphQuery(projectId, commitSha, ActorId, nodeType, search, rootNodeKey, depth, impact), ct));

    [HttpGet("revisions/{commitSha}/health")]
    public async Task<IActionResult> GetHealth(Guid projectId, string commitSha, CancellationToken ct)
        => HandleResult(await mediator.Send(new GetRevisionHealthQuery(projectId, commitSha, ActorId), ct));

    [HttpGet("revisions/{commitSha}/ai-advisory")]
    public async Task<IActionResult> GetAiAdvisory(Guid projectId, string commitSha, [FromQuery] string? locale = null, [FromQuery] bool allowEmpty = false, CancellationToken ct = default)
        => HandleResult(await mediator.Send(new GetAiAdvisoryQuery(projectId, ActorId, commitSha, locale, allowEmpty), ct));

    [HttpPost("revisions/{commitSha}/ai-advisory")]
    public async Task<IActionResult> TriggerAiAdvisory(Guid projectId, string commitSha, [FromBody] TriggerAiAdvisoryRequest? request, CancellationToken ct)
    {
        var result = await mediator.Send(new TriggerRepositoryAnalysisCommand(
            projectId, request?.Branch, request?.AnalysisProfile ?? "health_overview", true, ActorId, CorrelationId, request?.OutputLocale), ct);
        return result.IsSuccess
            ? Accepted(new ApiResponse<object> { Data = new { jobId = result.Value }, Meta = new ApiMeta { CorrelationId = CorrelationId } })
            : HandleResult(result);
    }

    [HttpPost("revisions/compare")]
    public async Task<IActionResult> CompareRevisions(Guid projectId, [FromBody] CompareRevisionsRequest request, CancellationToken ct)
        => HandleResult(await mediator.Send(new CompareRevisionsCommand(projectId, request.BaseCommitSha, request.HeadCommitSha, ActorId), ct));

    [HttpGet("comparisons/{comparisonId:guid}")]
    public async Task<IActionResult> GetComparison(Guid projectId, Guid comparisonId, CancellationToken ct)
        => HandleResult(await mediator.Send(new GetComparisonQuery(projectId, comparisonId, ActorId), ct));

    [HttpPost("findings/{findingKey}/suppressions")]
    public async Task<IActionResult> CreateSuppression(Guid projectId, string findingKey, [FromBody] SuppressFindingRequest request, CancellationToken ct)
        => HandleResult(await mediator.Send(new SuppressFindingCommand(projectId, request.RuleCode, request.FilePath, request.NodePath, request.Reason, request.SuppressedUntil, ActorId), ct));

    [HttpDelete("findings/{findingKey}/suppressions/{suppressionId:guid}")]
    public async Task<IActionResult> RevokeSuppression(Guid projectId, string findingKey, Guid suppressionId, CancellationToken ct)
    {
        var result = await mediator.Send(new RevokeSuppressionCommand(projectId, suppressionId, ActorId), ct);
        return result.IsSuccess ? NoContent() : HandleResult(result);
    }
}
