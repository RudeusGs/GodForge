using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Jobs.DTOs;
using MediatR;

namespace GodForge.Application.Features.Jobs.Queries.GetJobTimeline;

public sealed record GetJobTimelineQuery(Guid ProjectId, Guid JobId, Guid ActorId) : IRequest<Result<JobTimelineDto>>;

public sealed class GetJobTimelineQueryHandler(
    IJobRepository jobs,
    IJobOperationsStore operations,
    IAuthorizationService authorization) : IRequestHandler<GetJobTimelineQuery, Result<JobTimelineDto>>
{
    public async Task<Result<JobTimelineDto>> Handle(GetJobTimelineQuery request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.JobsRead, cancellationToken))
            return ApplicationError.NotFound("JOB_NOT_FOUND", "Job was not found.");

        var job = await jobs.GetByIdAsync(request.JobId, cancellationToken);
        if (job is null || job.ProjectId != request.ProjectId)
            return ApplicationError.NotFound("JOB_NOT_FOUND", "Job was not found.");

        var attempts = await operations.GetJobAttemptsAsync(job.Id, cancellationToken);
        var events = await operations.GetJobEventsAsync(job.Id, cancellationToken);

        return new JobTimelineDto(
            JobDto.From(job),
            attempts.Select(JobAttemptDto.From).ToList(),
            events.Select(JobEventDto.From).ToList());
    }
}
