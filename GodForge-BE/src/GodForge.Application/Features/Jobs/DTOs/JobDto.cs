using GodForge.Domain.Entities.Ops;

namespace GodForge.Application.Features.Jobs.DTOs;

public record JobDto(
    Guid Id,
    Guid ProjectId,
    string Type,
    string Status,
    int Progress,
    string? ErrorCode,
    string? ErrorMessage,
    string CorrelationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    int AttemptCount = 0,
    int MaxAttempts = 3,
    DateTimeOffset? LastHeartbeatAt = null,
    DateTimeOffset? CancelledAt = null,
    DateTimeOffset? CancellationRequestedAt = null,
    long? DurationMs = null,
    Guid? TriggeredBy = null,
    Guid? RepositoryId = null,
    string? QueueName = null)
{
    public static JobDto From(Job job)
    {
        var end = job.CompletedAt ?? job.CancelledAt ?? job.TimeoutAt;
        long? durationMs = job.StartedAt.HasValue && end.HasValue
            ? Math.Max(0, (long)(end.Value - job.StartedAt.Value).TotalMilliseconds)
            : null;
        return new(
            job.Id,
            job.ProjectId,
            job.Type.ToString(),
            job.Status.ToString(),
            job.Progress,
            job.ErrorCode,
            job.ErrorMessage,
            job.CorrelationId,
            job.CreatedAt,
            job.StartedAt,
            job.CompletedAt,
            job.AttemptCount,
            job.MaxAttempts,
            job.LastHeartbeatAt,
            job.CancelledAt,
            job.CancellationRequestedAt,
            durationMs,
            job.TriggeredBy,
            job.RepositoryId,
            job.QueueName);
    }
}

public sealed record JobEventDto(
    Guid Id,
    Guid JobId,
    string EventType,
    int? Progress,
    string? Message,
    DateTimeOffset CreatedAt)
{
    public static JobEventDto From(JobEvent e) => new(e.Id, e.JobId, e.EventType, e.Progress, e.Message, e.CreatedAt);
}

public sealed record JobAttemptDto(
    Guid Id,
    Guid JobId,
    int AttemptNumber,
    string? WorkerName,
    string? WorkerInstanceId,
    string Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    int? DurationMs,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static JobAttemptDto From(JobAttempt a) => new(
        a.Id, a.JobId, a.AttemptNumber, a.WorkerName, a.WorkerInstanceId,
        a.Status.ToString(), a.StartedAt, a.CompletedAt, a.DurationMs, a.ErrorCode, a.ErrorMessage);
}

public sealed record JobTimelineDto(
    JobDto Job,
    IReadOnlyList<JobAttemptDto> Attempts,
    IReadOnlyList<JobEventDto> Events);

public sealed record DeadLetterDto(
    Guid Id,
    string QueueName,
    string MessageId,
    string Reason,
    DateTimeOffset CreatedAt);

public sealed record WorkerHeartbeatDto(
    Guid Id,
    string WorkerName,
    string WorkerInstanceId,
    IReadOnlyList<string> Queues,
    string Status,
    DateTimeOffset StartedAt,
    DateTimeOffset LastSeenAt);
