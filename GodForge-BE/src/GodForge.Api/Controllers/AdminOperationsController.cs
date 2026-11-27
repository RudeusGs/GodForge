using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.Jobs.Queries.AdminOperations;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/admin/operations")]
public sealed class AdminOperationsController(IMediator mediator, ICurrentUser currentUser) : BaseApiController
{
    public sealed record RequeueRequest(string Reason);

    [HttpGet("jobs")]
    public async Task<IActionResult> GetJobs(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? status = null,
        [FromQuery] string? type = null,
        [FromQuery] Guid? projectId = null,
        CancellationToken cancellationToken = default)
        => HandleResult(await mediator.Send(
            new GetAdminJobsQuery(RequireActorId(currentUser), page, pageSize, status, type, projectId),
            cancellationToken));

    [HttpGet("dead-letters")]
    public async Task<IActionResult> GetDeadLetters(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? queueName = null,
        CancellationToken cancellationToken = default)
        => HandleResult(await mediator.Send(
            new GetDeadLettersQuery(RequireActorId(currentUser), page, pageSize, queueName),
            cancellationToken));

    [HttpPost("dead-letters/{id:guid}/requeue")]
    public async Task<IActionResult> RequeueDeadLetter(Guid id, [FromBody] RequeueRequest request, CancellationToken cancellationToken)
        => HandleResult(await mediator.Send(
            new RequeueDeadLetterCommand(RequireActorId(currentUser), id, request.Reason, CorrelationId),
            cancellationToken));

    [HttpGet("workers")]
    public async Task<IActionResult> GetWorkers(CancellationToken cancellationToken)
        => HandleResult(await mediator.Send(new GetWorkerHeartbeatsQuery(RequireActorId(currentUser)), cancellationToken));
}
