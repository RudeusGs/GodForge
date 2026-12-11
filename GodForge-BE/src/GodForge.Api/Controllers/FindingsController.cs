using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Delivery;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/projects/{projectId:guid}/findings")]
public sealed class FindingsController(IMediator mediator, ICurrentUser currentUser, IDeliveryPlatformService? delivery = null) : BaseApiController
{
    public sealed record AssignRequest(Guid? AssigneeUserId, string? Priority, DateTimeOffset? DueDate);
    public sealed record TransitionStatusRequest(string Status, string? Reason, string? ResolutionCommitSha, int? ExpectedVersion);
    public sealed record AddCommentRequest(string Content);
    public sealed record LinkWorkItemRequest(string WorkItemKey, string? BranchName = null);

    private Guid ActorId => RequireActorId(currentUser);

    [HttpGet]
    public async Task<IActionResult> ListFindings(
        Guid projectId,
        [FromQuery] string? status = null,
        [FromQuery] string? severity = null,
        [FromQuery] Guid? assigneeId = null,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(new ListProjectFindingsQuery(projectId, ActorId, status, severity, assigneeId, search, page, pageSize), ct));

    [HttpGet("{findingKey}")]
    public async Task<IActionResult> GetFinding(Guid projectId, string findingKey, CancellationToken ct)
        => HandleResult(await mediator.Send(new GetFindingDetailQuery(projectId, findingKey, ActorId), ct));

    [HttpPost("{findingKey}/assignment")]
    public async Task<IActionResult> Assign(Guid projectId, string findingKey, [FromBody] AssignRequest request, CancellationToken ct)
        => HandleResult(await mediator.Send(new AssignFindingCommand(projectId, findingKey, request.AssigneeUserId, request.Priority, request.DueDate, ActorId, CorrelationId), ct));

    [HttpPatch("{findingKey}/status")]
    public async Task<IActionResult> UpdateStatus(Guid projectId, string findingKey, [FromBody] TransitionStatusRequest request, CancellationToken ct)
        => HandleResult(await mediator.Send(new TransitionFindingStatusCommand(projectId, findingKey, request.Status, request.Reason, request.ResolutionCommitSha, request.ExpectedVersion, ActorId, CorrelationId), ct));

    [HttpPost("{findingKey}/comments")]
    public async Task<IActionResult> AddComment(Guid projectId, string findingKey, [FromBody] AddCommentRequest request, CancellationToken ct)
        => HandleResult(await mediator.Send(new AddFindingCommentCommand(projectId, findingKey, request.Content, ActorId, CorrelationId), ct));

    [HttpGet("{findingKey}/branches")]
    public async Task<IActionResult> GetFindingBranches(Guid projectId, string findingKey, CancellationToken ct)
        => HandleResult(await delivery!.GetFindingBranchesAsync(projectId, ActorId, findingKey, ct));

    [HttpPost("{findingKey}/convert-to-work-item")]
    public async Task<IActionResult> ConvertToWorkItem(Guid projectId, string findingKey, [FromBody] ConvertFindingToWorkItemRequestDto? request, CancellationToken ct)
        => HandleResult(await delivery!.ConvertFindingToWorkItemAsync(projectId, ActorId, findingKey, request ?? new ConvertFindingToWorkItemRequestDto(), CorrelationId, ct));

    [HttpPost("{findingKey}/link-work-item")]
    public async Task<IActionResult> LinkToWorkItem(Guid projectId, string findingKey, [FromBody] LinkWorkItemRequest request, CancellationToken ct)
        => HandleResult(await delivery!.LinkFindingToWorkItemAsync(projectId, ActorId, findingKey, request.WorkItemKey, request.BranchName, CorrelationId, ct));
}
