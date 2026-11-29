using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.Intelligence.Queries;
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
public sealed class CodeIntelligenceController(IMediator mediator, ICurrentUser currentUser) : BaseApiController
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
}
