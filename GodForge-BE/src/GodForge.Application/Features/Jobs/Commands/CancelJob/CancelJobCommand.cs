using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Jobs.DTOs;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Enums;
using MediatR;

namespace GodForge.Application.Features.Jobs.Commands.CancelJob;

public sealed record CancelJobCommand(Guid ProjectId, Guid JobId, Guid ActorId, string? Reason, string CorrelationId) : IRequest<Result<JobDto>>;

public sealed class CancelJobCommandHandler(
    IJobRepository jobs,
    IJobOperationsStore operations,
    IProjectMemberRepository projectMembers,
    IAuthorizationService authorization,
    IAuditWriter auditWriter,
    IActivityWriter activityWriter,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<CancelJobCommand, Result<JobDto>>
{
    public async Task<Result<JobDto>> Handle(CancelJobCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.JobsRead, cancellationToken))
            return ApplicationError.NotFound("JOB_NOT_FOUND", "Job was not found.");

        var job = await jobs.GetByIdAsync(request.JobId, cancellationToken);
        if (job is null || job.ProjectId != request.ProjectId)
            return ApplicationError.NotFound("JOB_NOT_FOUND", "Job was not found.");

        if (!await authorization.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.JobsCancel, cancellationToken))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to cancel this job.");

        var membership = await projectMembers.GetMembershipAsync(request.ProjectId, request.ActorId, cancellationToken);
        if (membership is { Role: ProjectRole.Developer } && job.TriggeredBy != request.ActorId)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Developers may only cancel jobs they triggered.");

        if (job.Status is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled or JobStatus.Timeout or JobStatus.DeadLettered)
            return ApplicationError.Conflict("JOB_NOT_CANCELLABLE", "This job is already in a terminal state.");

        var now = clock.UtcNow;
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? "Cancelled by user." : request.Reason.Trim();
        if (reason.Length > 500) reason = reason[..500];

        if (job.Status == JobStatus.Queued)
        {
            job.RequestCancellation(now);
            job.Cancel(now);
            await operations.AddEventAsync(JobEvent.Create(job.Id, "job_cancelled", job.Progress, reason, null, now), cancellationToken);
        }
        else
        {
            job.RequestCancellation(now);
            await operations.AddEventAsync(JobEvent.Create(job.Id, "cancellation_requested", job.Progress, reason, null, now), cancellationToken);
        }

        await operations.AddCancellationAsync(JobCancellation.Create(job.Id, request.ActorId, reason, now), cancellationToken);
        await auditWriter.WriteAuditAsync(
            request.ActorId, request.ProjectId, "job.cancelled", "job", job.Id, "succeeded",
            new { job.Type, status = job.Status.ToString(), reason }, cancellationToken);
        await activityWriter.WriteAsync(
            request.ProjectId, request.ActorId, "job.cancelled", "job", job.Id.ToString(),
            ActivityStatus.Succeeded, request.CorrelationId, null, cancellationToken);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return JobDto.From(job);
    }
}
