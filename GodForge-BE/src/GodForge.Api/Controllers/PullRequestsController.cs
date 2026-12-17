using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.Delivery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/projects/{projectId:guid}/pull-requests")]
public sealed class PullRequestsController(IDeliveryPlatformService delivery, ICurrentUser currentUser) : BaseApiController
{
    public sealed record AssignReviewersBody(IReadOnlyList<Guid> ReviewerUserIds);

    private Guid ActorId => RequireActorId(currentUser);

    [HttpGet]
    public async Task<IActionResult> List(
        Guid projectId,
        [FromQuery] string? state = null,
        [FromQuery] string? branch = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => HandleResult(await delivery.ListPullRequestsAsync(projectId, ActorId, state, branch, page, pageSize, ct));

    [HttpPost("sync")]
    public async Task<IActionResult> Sync(Guid projectId, CancellationToken ct)
    {
        var result = await delivery.SyncPullRequestsAsync(projectId, ActorId, CorrelationId, ct);
        if (!result.IsSuccess || result.Value is null)
            return HandleResult(result);

        var sync = result.Value;
        return Ok(new
        {
            data = sync.PullRequests,
            meta = new
            {
                correlationId = CorrelationId,
                isComplete = sync.IsComplete,
                pagesFetched = sync.PagesFetched,
                maxPages = sync.MaxPages,
                syncedCount = sync.PullRequests.Count,
                completenessNote = sync.CompletenessNote,
            }
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create(Guid projectId, [FromBody] CreatePullRequestRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.CreatePullRequestAsync(projectId, ActorId, request, CorrelationId, ct));

    [HttpGet("{pullRequestId:guid}")]
    public async Task<IActionResult> GetDetail(Guid projectId, Guid pullRequestId, CancellationToken ct)
        => HandleResult(await delivery.GetPullRequestDetailAsync(projectId, ActorId, pullRequestId, ct));

    [HttpPost("{pullRequestId:guid}/reviewers")]
    public async Task<IActionResult> AssignReviewers(Guid projectId, Guid pullRequestId, [FromBody] AssignReviewersBody request, CancellationToken ct)
        => HandleResult(await delivery.AssignPullRequestReviewersAsync(projectId, ActorId, pullRequestId, request.ReviewerUserIds ?? [], CorrelationId, ct));

    [HttpPost("{pullRequestId:guid}/reviews")]
    public async Task<IActionResult> SubmitReview(Guid projectId, Guid pullRequestId, [FromBody] SubmitPullRequestReviewRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.SubmitPullRequestReviewAsync(projectId, ActorId, pullRequestId, request, CorrelationId, ct));

    [HttpPost("{pullRequestId:guid}/merge")]
    public async Task<IActionResult> Merge(Guid projectId, Guid pullRequestId, [FromBody] MergePullRequestRequestDto? request, CancellationToken ct)
        => HandleResult(await delivery.MergePullRequestAsync(projectId, ActorId, pullRequestId, request ?? new MergePullRequestRequestDto(), CorrelationId, ct));
}
