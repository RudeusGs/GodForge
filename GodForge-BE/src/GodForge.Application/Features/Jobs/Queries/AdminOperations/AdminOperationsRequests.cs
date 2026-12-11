using System.Text.Json;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Jobs.DTOs;
using GodForge.Domain.Entities.Admin;
using MediatR;

namespace GodForge.Application.Features.Jobs.Queries.AdminOperations;

public sealed record GetAdminJobsQuery(Guid ActorId, int Page, int PageSize, string? Status, string? Type, Guid? ProjectId)
    : IRequest<Result<PagedResult<JobDto>>>;

public sealed class GetAdminJobsQueryHandler(IJobOperationsStore operations, IAuthorizationService authorization)
    : IRequestHandler<GetAdminJobsQuery, Result<PagedResult<JobDto>>>
{
    public async Task<Result<PagedResult<JobDto>>> Handle(GetAdminJobsQuery request, CancellationToken cancellationToken)
    {
        if (!await authorization.IsSystemAdminAsync(request.ActorId, cancellationToken))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "System administrator access is required.");

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var paged = await operations.GetAdminJobsAsync(page, pageSize, request.Status, request.Type, request.ProjectId, cancellationToken);
        return new PagedResult<JobDto>(paged.Items.Select(JobDto.From).ToList(), paged.Page, paged.PageSize, paged.TotalItems);
    }
}

public sealed record GetDeadLettersQuery(Guid ActorId, int Page, int PageSize, string? QueueName)
    : IRequest<Result<PagedResult<DeadLetterDto>>>;

public sealed class GetDeadLettersQueryHandler(IJobOperationsStore operations, IAuthorizationService authorization)
    : IRequestHandler<GetDeadLettersQuery, Result<PagedResult<DeadLetterDto>>>
{
    public async Task<Result<PagedResult<DeadLetterDto>>> Handle(GetDeadLettersQuery request, CancellationToken cancellationToken)
    {
        if (!await authorization.IsSystemAdminAsync(request.ActorId, cancellationToken))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "System administrator access is required.");

        var page = Math.Max(1, request.Page);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var paged = await operations.GetDeadLettersAsync(page, pageSize, request.QueueName, cancellationToken);
        var items = paged.Items.Select(d => new DeadLetterDto(d.Id, d.QueueName, d.MessageId, d.Reason, d.CreatedAt)).ToList();
        return new PagedResult<DeadLetterDto>(items, paged.Page, paged.PageSize, paged.TotalItems);
    }
}

public sealed record RequeueDeadLetterCommand(Guid ActorId, Guid DeadLetterId, string Reason, string CorrelationId)
    : IRequest<Result>;

public sealed class RequeueDeadLetterCommandHandler(
    IJobOperationsStore operations,
    IAuthorizationService authorization,
    IOutboxWriter outbox,
    IAuditWriter auditWriter,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<RequeueDeadLetterCommand, Result>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Result> Handle(RequeueDeadLetterCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.IsSystemAdminAsync(request.ActorId, cancellationToken))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "System administrator access is required.");

        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length < 3)
            return ApplicationError.Validation("VALIDATION_ERROR", "An audit reason of at least 3 characters is required.");

        var dlq = await operations.GetDeadLetterByIdAsync(request.DeadLetterId, cancellationToken);
        if (dlq is null)
            return ApplicationError.NotFound("RESOURCE_NOT_FOUND", "Dead-letter message was not found.");

        WorkerMessage? message = DeserializeMessage(dlq.QueueName, dlq.PayloadJson);
        if (message is null)
            return ApplicationError.Conflict("WORKER_MESSAGE_INVALID", "Dead-letter payload cannot be reconstructed into a valid worker message.");

        var now = clock.UtcNow;
        var reason = request.Reason.Trim();
        await outbox.EnqueueAsync(dlq.QueueName, message, cancellationToken);
        await operations.RemoveDeadLetterAsync(dlq, cancellationToken);
        await operations.AddAdminActionAsync(
            AdminAction.Create(request.ActorId, "dead_letter", dlq.Id, "dead_letter.requeue", reason, "succeeded", request.CorrelationId, now),
            cancellationToken);
        await auditWriter.WriteAuditAsync(
            request.ActorId, null, "admin.dead_letter.requeue", "dead_letter", dlq.Id, "succeeded",
            new { dlq.QueueName, dlq.MessageId, reason }, cancellationToken);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private static WorkerMessage? DeserializeMessage(string queue, string payloadJson)
    {
        try
        {
            return queue switch
            {
                WorkerQueueNames.RepositorySync => JsonSerializer.Deserialize<RepositorySyncJobMessage>(payloadJson, JsonOptions),
                WorkerQueueNames.HostedRepositoryProvision => JsonSerializer.Deserialize<HostedRepositoryProvisionJobMessage>(payloadJson, JsonOptions),
                WorkerQueueNames.HostedRepositoryReconcile => JsonSerializer.Deserialize<HostedRepositoryReconcileJobMessage>(payloadJson, JsonOptions),
                WorkerQueueNames.RepositoryPipeline => JsonSerializer.Deserialize<RepositoryAnalysisJobMessage>(payloadJson, JsonOptions),
                WorkerQueueNames.ReportExport => JsonSerializer.Deserialize<ReportExportJobMessage>(payloadJson, JsonOptions),
                WorkerQueueNames.RepositoryContext => JsonSerializer.Deserialize<AiContextExportJobMessage>(payloadJson, JsonOptions),
                WorkerQueueNames.ForgejoIdentityProvision => JsonSerializer.Deserialize<ForgejoIdentityProvisionJobMessage>(payloadJson, JsonOptions),
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed record GetWorkerHeartbeatsQuery(Guid ActorId) : IRequest<Result<IReadOnlyList<WorkerHeartbeatDto>>>;

public sealed class GetWorkerHeartbeatsQueryHandler(IJobOperationsStore operations, IAuthorizationService authorization)
    : IRequestHandler<GetWorkerHeartbeatsQuery, Result<IReadOnlyList<WorkerHeartbeatDto>>>
{
    public async Task<Result<IReadOnlyList<WorkerHeartbeatDto>>> Handle(GetWorkerHeartbeatsQuery request, CancellationToken cancellationToken)
    {
        if (!await authorization.IsSystemAdminAsync(request.ActorId, cancellationToken))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "System administrator access is required.");

        var workers = await operations.GetWorkerHeartbeatsAsync(cancellationToken);
        return workers.Select(w => new WorkerHeartbeatDto(
            w.Id, w.WorkerName, w.WorkerInstanceId, w.Queues, w.Status.ToString(), w.StartedAt, w.LastSeenAt)).ToList();
    }
}
