using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.Delivery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/projects/{projectId:guid}/discussions")]
public sealed class DeliveryDiscussionsController(IDeliveryPlatformService delivery, ICurrentUser currentUser) : BaseApiController
{
    private Guid ActorId => RequireActorId(currentUser);

    [HttpGet]
    public async Task<IActionResult> List(
        Guid projectId,
        [FromQuery] string? contextType = null,
        [FromQuery] string? targetId = null,
        [FromQuery] string? branchName = null,
        [FromQuery] string? commitSha = null,
        [FromQuery] string? filePath = null,
        [FromQuery] Guid? pullRequestId = null,
        [FromQuery] string? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => HandleResult(await delivery.ListDiscussionsAsync(projectId, ActorId, contextType, targetId, branchName, commitSha, filePath, pullRequestId, status, page, pageSize, ct));

    [HttpGet("{threadId:guid}")]
    public async Task<IActionResult> GetDetail(Guid projectId, Guid threadId, CancellationToken ct)
        => HandleResult(await delivery.GetDiscussionDetailAsync(projectId, ActorId, threadId, ct));

    [HttpPost]
    public async Task<IActionResult> Create(Guid projectId, [FromBody] CreateDiscussionThreadRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.CreateDiscussionAsync(projectId, ActorId, request, CorrelationId, ct));

    [HttpPost("{threadId:guid}/comments")]
    public async Task<IActionResult> AddComment(Guid projectId, Guid threadId, [FromBody] AddThreadCommentRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.AddDiscussionCommentAsync(projectId, ActorId, threadId, request, CorrelationId, ct));

    [HttpPatch("{threadId:guid}/comments/{commentId:guid}")]
    public async Task<IActionResult> EditComment(Guid projectId, Guid threadId, Guid commentId, [FromBody] EditThreadCommentRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.EditDiscussionCommentAsync(projectId, ActorId, threadId, commentId, request, CorrelationId, ct));

    [HttpDelete("{threadId:guid}/comments/{commentId:guid}")]
    public async Task<IActionResult> DeleteComment(
        Guid projectId,
        Guid threadId,
        Guid commentId,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] ModerateCommentRequestDto? request,
        CancellationToken ct)
        => HandleResult(await delivery.DeleteDiscussionCommentAsync(projectId, ActorId, threadId, commentId, request ?? new ModerateCommentRequestDto(), CorrelationId, ct));

    [HttpPost("{threadId:guid}/resolve")]
    public async Task<IActionResult> Resolve(Guid projectId, Guid threadId, CancellationToken ct)
        => HandleResult(await delivery.ResolveDiscussionAsync(projectId, ActorId, threadId, CorrelationId, ct));

    [HttpPost("{threadId:guid}/reopen")]
    public async Task<IActionResult> Reopen(Guid projectId, Guid threadId, CancellationToken ct)
        => HandleResult(await delivery.ReopenDiscussionAsync(projectId, ActorId, threadId, CorrelationId, ct));

    [HttpPost("{threadId:guid}/evaluate-anchor")]
    public async Task<IActionResult> EvaluateAnchor(Guid projectId, Guid threadId, [FromBody] EvaluateAnchorRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.EvaluateAnchorAsync(projectId, ActorId, threadId, request, ct));
}
