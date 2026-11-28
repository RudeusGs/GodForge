using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.Jobs.Commands.CancelJob;
using GodForge.Application.Features.Jobs.Commands.RetryJob;
using GodForge.Application.Features.Jobs.Queries.GetJobTimeline;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/projects/{projectId:guid}/jobs")]
public sealed class JobsController(IMediator mediator, ICurrentUser currentUser) : BaseApiController
{
    public sealed record CancelJobRequest(string? Reason);

    [HttpGet("{jobId:guid}/timeline")]
    [HttpGet("{jobId:guid}/events")]
    public async Task<IActionResult> GetTimeline(Guid projectId, Guid jobId, CancellationToken cancellationToken)
        => HandleResult(await mediator.Send(new GetJobTimelineQuery(projectId, jobId, RequireActorId(currentUser)), cancellationToken));

    [HttpPost("{jobId:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid projectId, Guid jobId, [FromBody] CancelJobRequest? request, CancellationToken cancellationToken)
        => HandleResult(await mediator.Send(
            new CancelJobCommand(projectId, jobId, RequireActorId(currentUser), request?.Reason, CorrelationId),
            cancellationToken));

    [HttpPost("{jobId:guid}/retry")]
    public async Task<IActionResult> Retry(Guid projectId, Guid jobId, CancellationToken cancellationToken)
        => HandleResult(await mediator.Send(
            new RetryJobCommand(projectId, jobId, RequireActorId(currentUser), CorrelationId),
            cancellationToken));
}
