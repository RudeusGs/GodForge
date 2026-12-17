using GodForge.Application.Common.Models;
using GodForge.Domain.Entities.Admin;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Enums;

namespace GodForge.Application.Common.Interfaces;

public interface IJobOperationsStore
{
    Task<PagedResult<Job>> GetProjectJobsFilteredAsync(
        Guid projectId, int page, int pageSize, string? status, string? type, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JobEvent>> GetJobEventsAsync(Guid jobId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JobAttempt>> GetJobAttemptsAsync(Guid jobId, CancellationToken cancellationToken = default);
    Task AddEventAsync(JobEvent jobEvent, CancellationToken cancellationToken = default);
    Task AddAttemptAsync(JobAttempt attempt, CancellationToken cancellationToken = default);
    Task CompleteAttemptAsync(Guid attemptId, int durationMs, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task FailAttemptAsync(Guid attemptId, string? errorCode, string? errorMessage, int durationMs, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task FinalizeAttemptAsync(Guid jobId, int attemptNumber, bool succeeded, string? errorCode, string? errorMessage, DateTimeOffset now, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
    Task FinalizeStaleAttemptsAsync(Guid jobId, int currentAttemptNumber, string errorCode, string errorMessage, DateTimeOffset now, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
    Task AddCancellationAsync(JobCancellation cancellation, CancellationToken cancellationToken = default);
    Task<bool> TryRecordInboxAsync(string messageId, string consumerName, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task MarkInboxProcessedAsync(string messageId, string consumerName, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<PagedResult<Job>> GetAdminJobsAsync(int page, int pageSize, string? status, string? type, Guid? projectId, CancellationToken cancellationToken = default);
    Task<PagedResult<DeadLetterMessage>> GetDeadLettersAsync(int page, int pageSize, string? queueName, CancellationToken cancellationToken = default);
    Task<DeadLetterMessage?> GetDeadLetterByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task RemoveDeadLetterAsync(DeadLetterMessage message, CancellationToken cancellationToken = default);
    Task AddAdminActionAsync(AdminAction action, CancellationToken cancellationToken = default);
    Task UpsertWorkerHeartbeatAsync(string workerName, string workerInstanceId, List<string> queues, WorkerHeartbeatStatus status, string? metadataJson, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkerHeartbeat>> GetWorkerHeartbeatsAsync(CancellationToken cancellationToken = default);
}
