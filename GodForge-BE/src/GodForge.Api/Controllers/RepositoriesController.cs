using GodForge.Api.Contracts.Repositories;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.Delivery;
using GodForge.Application.Features.Repositories.Commands.LinkRepository;
using GodForge.Application.Features.Repositories.Commands.ProvisionHostedRepository;
using GodForge.Application.Features.Repositories.Commands.RecoverHostedRepository;
using GodForge.Application.Features.Repositories.Commands.SetBranchProtection;
using GodForge.Application.Features.Repositories.Commands.TriggerRepositoryAnalysis;
using GodForge.Application.Features.Repositories.DTOs;
using GodForge.Application.Features.Repositories.Queries.BrowseRepository;
using GodForge.Application.Features.Repositories.Queries.GetRepository;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
public sealed class RepositoriesController : BaseApiController
{
    private readonly IMediator _mediator;
    private readonly ICurrentUser _currentUser;
    private readonly IDeliveryPlatformService? _delivery;

    public RepositoriesController(IMediator mediator, ICurrentUser currentUser, IDeliveryPlatformService? delivery = null)
    {
        _mediator = mediator;
        _currentUser = currentUser;
        _delivery = delivery;
    }

    /// <summary>
    /// Links a remote Git repository to the project.
    /// </summary>
    [HttpPost("/api/v1/projects/{projectId:guid}/repository/link")]
    [ProducesResponseType(typeof(ApiResponse<RepositoryDto>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> LinkRepository(
        Guid projectId,
        [FromBody] LinkRepositoryRequest request,
        CancellationToken cancellationToken)
    {
        Result<RepositoryDto> result = await _mediator.Send(new LinkRepositoryCommand(
            projectId,
            request.RemoteUrl,
            request.Provider,
            request.DefaultBranch,
            request.ExternalRepositoryId,
            request.AutoAnalyzeEnabled,
            ActorId,
            CorrelationId), cancellationToken);

        if (!result.IsSuccess)
            return HandleResult(result);

        return CreatedAtAction(
            nameof(GetRepository),
            new { projectId },
            new ApiResponse<RepositoryDto>
            {
                Data = result.Value,
                Meta = new ApiMeta { CorrelationId = CorrelationId }
            });
    }

    /// <summary>
    /// Gets the linked repository for a project.
    /// </summary>
    [HttpGet("/api/v1/projects/{projectId:guid}/repository")]
    [ProducesResponseType(typeof(ApiResponse<RepositoryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetRepository(Guid projectId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetRepositoryQuery(projectId, ActorId), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>
    /// Triggers an asynchronous analysis job for the repository.
    /// </summary>
    [HttpPost("/api/v1/projects/{projectId:guid}/repository/analyze")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AnalyzeRepository(
        Guid projectId,
        [FromBody] TriggerRepositoryAnalysisRequest request,
        CancellationToken cancellationToken)
    {
        Result<Guid> result = await _mediator.Send(new TriggerRepositoryAnalysisCommand(
            projectId,
            request.Branch,
            request.AnalysisProfile,
            request.IncludeAi,
            ActorId,
            CorrelationId,
            request.OutputLocale), cancellationToken);

        if (!result.IsSuccess)
            return HandleResult(result);

        return Accepted(new ApiResponse<object>
        {
            Data = new { jobId = result.Value },
            Meta = new ApiMeta { CorrelationId = CorrelationId }
        });
    }

    private Guid ActorId => RequireActorId(_currentUser);

    [HttpGet("/api/v1/projects/{projectId:guid}/jobs/{jobId:guid}")]
    public async Task<IActionResult> GetOperation(Guid projectId, Guid jobId, CancellationToken cancellationToken)
        => HandleResult(await _mediator.Send(new GodForge.Application.Features.Jobs.Queries.GetJob.GetJobQuery(projectId, jobId, ActorId), cancellationToken));

    [HttpPost("/api/v1/projects/{projectId:guid}/repository/sync")]
    public async Task<IActionResult> Synchronize(Guid projectId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GodForge.Application.Features.Repositories.Commands.SynchronizeRepository.SynchronizeRepositoryCommand(projectId, ActorId, CorrelationId), cancellationToken);
        return result.IsSuccess ? Accepted(new ApiResponse<object> { Data = new { jobId = result.Value }, Meta = new ApiMeta { CorrelationId = CorrelationId } }) : HandleResult(result);
    }

    /// <summary>
    /// Enqueues a durable asynchronous historical Git commit backfill for an already-connected repository.
    /// </summary>
    [HttpPost("/api/v1/projects/{projectId:guid}/repository/backfill-history")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status202Accepted)]
    public async Task<IActionResult> BackfillHistory(Guid projectId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GodForge.Application.Features.Repositories.Commands.SynchronizeRepository.SynchronizeRepositoryCommand(projectId, ActorId, CorrelationId, FullBackfill: true), cancellationToken);
        return result.IsSuccess ? Accepted(new ApiResponse<object> { Data = new { jobId = result.Value }, Meta = new ApiMeta { CorrelationId = CorrelationId } }) : HandleResult(result);
    }

    [HttpGet("/api/v1/projects/{projectId:guid}/repository/branch-protection")]
    public async Task<IActionResult> Protection(Guid projectId, string branch, CancellationToken cancellationToken)
        => HandleResult(await _mediator.Send(new BranchProtectionRequest(projectId, ActorId, branch, null), cancellationToken));

    public sealed record ProtectionBody(bool Enabled);
    [HttpPut("/api/v1/projects/{projectId:guid}/repository/branch-protection")]
    public async Task<IActionResult> Protection(Guid projectId, [FromQuery] string branch, [FromBody] ProtectionBody body, CancellationToken cancellationToken)
        => HandleResult(await _mediator.Send(new BranchProtectionRequest(projectId, ActorId, branch, body.Enabled), cancellationToken));

    [HttpGet("/api/v1/projects/{projectId:guid}/repository/branches")]
    public async Task<IActionResult> Branches(Guid projectId, CancellationToken cancellationToken, int page = 1, int pageSize = 20, [FromQuery] bool enriched = false)
    {
        if (enriched && _delivery is not null)
            return HandleResult(await _delivery.GetEnrichedBranchesAsync(projectId, ActorId, page, pageSize, cancellationToken));
        return await Browse(new(projectId, ActorId, RepositoryBrowseOperation.Branches, Page: page, PageSize: pageSize), cancellationToken);
    }

    [HttpPost("/api/v1/projects/{projectId:guid}/repository/branches")]
    public async Task<IActionResult> CreateBranch(Guid projectId, [FromBody] CreateBranchRequestDto request, CancellationToken cancellationToken)
        => HandleResult(await _delivery!.CreateBranchAsync(projectId, ActorId, request, CorrelationId, cancellationToken));

    [HttpGet("/api/v1/projects/{projectId:guid}/repository/diff")]
    public async Task<IActionResult> GetDiff(Guid projectId, [FromQuery] string baseSha, [FromQuery] string headSha, CancellationToken cancellationToken)
        => HandleResult(await _delivery!.GetRevisionDiffAsync(projectId, ActorId, baseSha, headSha, cancellationToken));

    [HttpGet("/api/v1/projects/{projectId:guid}/repository/commits")]
    public Task<IActionResult> Commits(Guid projectId, CancellationToken cancellationToken, string? branch = null, int page = 1, int pageSize = 20)
        => Browse(new(projectId, ActorId, RepositoryBrowseOperation.Commits, Branch: branch, Page: page, PageSize: pageSize), cancellationToken);

    [HttpGet("/api/v1/projects/{projectId:guid}/repository/tree")]
    public Task<IActionResult> Tree(Guid projectId, CancellationToken cancellationToken, string? commitSha = null, string path = "")
        => Browse(new(projectId, ActorId, RepositoryBrowseOperation.Tree, CommitSha: commitSha, Path: path), cancellationToken);

    [HttpGet("/api/v1/projects/{projectId:guid}/repository/blob")]
    public Task<IActionResult> Blob(Guid projectId, CancellationToken cancellationToken, string? commitSha = null, string path = "")
        => Browse(new(projectId, ActorId, RepositoryBrowseOperation.Blob, CommitSha: commitSha, Path: path), cancellationToken);

    /// <summary>
    /// Returns an authorized, safely decoded and aspect-preserving binary thumbnail (64, 128, 256, or 512px)
    /// for an ordinary Git image or a revision-pinned protected Asset Vault image.
    /// </summary>
    [HttpGet("/api/v1/projects/{projectId:guid}/repository/media/preview")]
    public async Task<IActionResult> MediaPreview(
        Guid projectId,
        [FromQuery] string commitSha,
        [FromQuery] string path,
        [FromQuery] int size = 256,
        [FromQuery] bool pixelArt = false,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(
            new GodForge.Application.Features.Media.GetMediaPreviewQuery(projectId, ActorId, commitSha, path, size, pixelArt),
            cancellationToken);
        if (!result.IsSuccess) return HandleResult(result);

        return BuildSafeMediaResponse(result.Value, asAttachment: false);
    }

    /// <summary>
    /// Returns the authorized original verified image or audio asset at the exact Git commit or revision-pinned Vault version.
    /// </summary>
    [HttpGet("/api/v1/projects/{projectId:guid}/repository/media/original")]
    public async Task<IActionResult> MediaOriginal(
        Guid projectId,
        [FromQuery] string commitSha,
        [FromQuery] string path,
        [FromQuery] bool download = false,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(
            new GodForge.Application.Features.Media.GetMediaOriginalQuery(projectId, ActorId, commitSha, path),
            cancellationToken);
        if (!result.IsSuccess) return HandleResult(result);

        return BuildSafeMediaResponse(result.Value, asAttachment: download);
    }

    /// <summary>
    /// Returns verified media metadata (dimensions, MIME, SHA-256, source, protected version, .import &amp; Godot Sprite/TileSet metadata).
    /// </summary>
    [HttpGet("/api/v1/projects/{projectId:guid}/repository/media/metadata")]
    public async Task<IActionResult> MediaMetadata(
        Guid projectId,
        [FromQuery] string commitSha,
        [FromQuery] string path,
        CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "private, no-store";
        return HandleResult(await _mediator.Send(
            new GodForge.Application.Features.Media.GetMediaMetadataQuery(projectId, ActorId, commitSha, path),
            cancellationToken));
    }

    /// <summary>
    /// Compares a media asset across two exact Git revisions, including RGBA pixel equivalence and dimension/size deltas.
    /// </summary>
    [HttpGet("/api/v1/projects/{projectId:guid}/repository/media/compare")]
    public async Task<IActionResult> CompareMedia(
        Guid projectId,
        [FromQuery] string baseCommitSha,
        [FromQuery] string headCommitSha,
        [FromQuery] string path,
        [FromQuery] string? basePath = null,
        CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "private, no-store";
        return HandleResult(await _mediator.Send(
            new GodForge.Application.Features.Media.CompareMediaRevisionsQuery(projectId, ActorId, baseCommitSha, headCommitSha, path, basePath),
            cancellationToken));
    }

    private IActionResult BuildSafeMediaResponse(GodForge.Application.Features.Media.MediaPreviewBinaryResult media, bool asAttachment)
    {
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["X-GodForge-Media-Source"] = media.Source;
        Response.Headers["X-GodForge-Content-Sha256"] = media.ContentSha256;
        Response.Headers["X-GodForge-Cache-Hit"] = media.CacheHit ? "true" : "false";
        if (media.Width.HasValue) Response.Headers["X-GodForge-Media-Width"] = media.Width.Value.ToString();
        if (media.Height.HasValue) Response.Headers["X-GodForge-Media-Height"] = media.Height.Value.ToString();
        if (media.IsSanitizedSvg)
            Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; sandbox";

        return asAttachment
            ? File(media.Bytes, media.ContentType, media.FileName)
            : File(media.Bytes, media.ContentType);
    }

    private async Task<IActionResult> Browse(BrowseRepositoryQuery query, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "private, no-store";
        return HandleResult(await _mediator.Send(query, cancellationToken));
    }

    [HttpPost("/api/v1/projects/{projectId:guid}/repository/hosted")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ProvisionHosted(Guid projectId, ProvisionHostedRepositoryRequest request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new ProvisionHostedRepositoryCommand(projectId, request.Name, request.DefaultBranch,
            request.IsPrivate, request.AutoAnalyzeEnabled, ActorId, CorrelationId), cancellationToken);
        return result.IsSuccess ? Accepted(new ApiResponse<object>
        {
            Data = new { jobId = result.Value },
            Meta = new ApiMeta { CorrelationId = CorrelationId }
        }) : HandleResult(result);
    }

    /// <summary>
    /// Updates configuration and retries a failed hosted repository setup.
    /// </summary>
    [HttpPut("/api/v1/projects/{projectId:guid}/repository/hosted")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status202Accepted)]
    public Task<IActionResult> ReconfigureFailedHosted(Guid projectId, ProvisionHostedRepositoryRequest request, CancellationToken cancellationToken)
        => ProvisionHosted(projectId, request, cancellationToken);

    /// <summary>
    /// Safely abandons a failed, unprovisioned hosted repository setup so the project returns to a clean setup state.
    /// </summary>
    [HttpDelete("/api/v1/projects/{projectId:guid}/repository/hosted/failed")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> AbandonFailedHosted(Guid projectId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new AbandonFailedHostedRepositoryCommand(projectId, ActorId, CorrelationId), cancellationToken);
        return result.IsSuccess ? NoContent() : HandleResult(result);
    }

    /// <summary>
    /// Verifies provider state and recovers an existing hosted repository created during an interrupted attempt.
    /// </summary>
    [HttpPost("/api/v1/projects/{projectId:guid}/repository/hosted/recover")]
    [ProducesResponseType(typeof(ApiResponse<RecoverHostedRepositoryResult>), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ApiResponse<RecoverHostedRepositoryResult>), StatusCodes.Status200OK)]
    public async Task<IActionResult> RecoverHosted(Guid projectId, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new RecoverHostedRepositoryCommand(projectId, ActorId, CorrelationId), cancellationToken);
        if (!result.IsSuccess)
            return HandleResult(result);

        if (result.Value?.JobId is not null)
        {
            return Accepted(new ApiResponse<RecoverHostedRepositoryResult>
            {
                Data = result.Value,
                Meta = new ApiMeta { CorrelationId = CorrelationId }
            });
        }

        return HandleResult(result);
    }
}
