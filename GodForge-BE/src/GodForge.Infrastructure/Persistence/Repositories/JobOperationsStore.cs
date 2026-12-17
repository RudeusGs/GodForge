using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Domain.Entities.Admin;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories;

public sealed class JobOperationsStore(GodForgeDbContext context) : IJobOperationsStore
{
    public async Task<PagedResult<Job>> GetProjectJobsFilteredAsync(
        Guid projectId, int page, int pageSize, string? status, string? type, CancellationToken cancellationToken = default)
    {
        var query = context.Jobs.AsNoTracking().Where(j => j.ProjectId == projectId);
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<JobStatus>(status, ignoreCase: true, out var parsedStatus))
            query = query.Where(j => j.Status == parsedStatus);
        if (!string.IsNullOrWhiteSpace(type) && Enum.TryParse<JobType>(type, ignoreCase: true, out var parsedType))
            query = query.Where(j => j.Type == parsedType);

        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(j => j.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new PagedResult<Job>(items, page, pageSize, total);
    }

    public async Task<IReadOnlyList<JobEvent>> GetJobEventsAsync(Guid jobId, CancellationToken cancellationToken = default)
        => await context.JobEvents.AsNoTracking()
            .Where(e => e.JobId == jobId)
            .OrderBy(e => e.CreatedAt)
            .Take(200)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<JobAttempt>> GetJobAttemptsAsync(Guid jobId, CancellationToken cancellationToken = default)
        => await context.JobAttempts.AsNoTracking()
            .Where(a => a.JobId == jobId)
            .OrderBy(a => a.AttemptNumber)
            .Take(50)
            .ToListAsync(cancellationToken);

    public async Task AddEventAsync(JobEvent jobEvent, CancellationToken cancellationToken = default)
        => await context.JobEvents.AddAsync(jobEvent, cancellationToken);

    public async Task AddAttemptAsync(JobAttempt attempt, CancellationToken cancellationToken = default)
        => await context.JobAttempts.AddAsync(attempt, cancellationToken);

    public async Task CompleteAttemptAsync(Guid attemptId, int durationMs, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var attempt = await context.JobAttempts.FirstOrDefaultAsync(a => a.Id == attemptId, cancellationToken);
        attempt?.MarkAsCompleted(durationMs, now);
    }

    public async Task FailAttemptAsync(Guid attemptId, string? errorCode, string? errorMessage, int durationMs, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var attempt = await context.JobAttempts.FirstOrDefaultAsync(a => a.Id == attemptId, cancellationToken);
        attempt?.MarkAsFailed(errorCode, errorMessage, null, durationMs, now);
    }

    public async Task FinalizeAttemptAsync(
        Guid jobId,
        int attemptNumber,
        bool succeeded,
        string? errorCode,
        string? errorMessage,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var attempt = await context.JobAttempts
            .FirstOrDefaultAsync(a => a.JobId == jobId && a.AttemptNumber == attemptNumber, cancellationToken);
        if (attempt is null || attempt.Status != RunStatus.Running)
            return;

        var durationMs = (int)Math.Clamp((now - attempt.StartedAt).TotalMilliseconds, 0, int.MaxValue);
        if (succeeded)
            attempt.MarkAsCompleted(durationMs, now);
        else
            attempt.MarkAsFailed(errorCode, errorMessage, null, durationMs, now);
    }

    public async Task FinalizeStaleAttemptsAsync(
        Guid jobId,
        int currentAttemptNumber,
        string errorCode,
        string errorMessage,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var staleAttempts = await context.JobAttempts
            .Where(a => a.JobId == jobId && a.AttemptNumber < currentAttemptNumber && a.Status == RunStatus.Running)
            .ToListAsync(cancellationToken);

        foreach (var attempt in staleAttempts)
        {
            var durationMs = (int)Math.Clamp((now - attempt.StartedAt).TotalMilliseconds, 0, int.MaxValue);
            attempt.MarkAsFailed(errorCode, errorMessage, null, durationMs, now);
        }
    }

    public async Task AddCancellationAsync(JobCancellation cancellation, CancellationToken cancellationToken = default)
        => await context.JobCancellations.AddAsync(cancellation, cancellationToken);

    public async Task<bool> TryRecordInboxAsync(string messageId, string consumerName, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var exists = await context.InboxMessages.AnyAsync(
            m => m.MessageId == messageId && m.ConsumerName == consumerName && m.Status == InboxMessageStatus.Processed,
            cancellationToken);
        if (exists) return false;

        var existing = await context.InboxMessages.FirstOrDefaultAsync(
            m => m.MessageId == messageId && m.ConsumerName == consumerName,
            cancellationToken);
        if (existing is null)
        {
            await context.InboxMessages.AddAsync(InboxMessage.Create(messageId, consumerName, now), cancellationToken);
        }

        return true;
    }

    public async Task MarkInboxProcessedAsync(string messageId, string consumerName, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var existing = await context.InboxMessages.FirstOrDefaultAsync(
            m => m.MessageId == messageId && m.ConsumerName == consumerName,
            cancellationToken);
        existing?.MarkAsProcessed(now);
    }

    public async Task<PagedResult<Job>> GetAdminJobsAsync(int page, int pageSize, string? status, string? type, Guid? projectId, CancellationToken cancellationToken = default)
    {
        var query = context.Jobs.AsNoTracking().AsQueryable();
        if (projectId.HasValue) query = query.Where(j => j.ProjectId == projectId.Value);
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<JobStatus>(status, ignoreCase: true, out var parsedStatus))
            query = query.Where(j => j.Status == parsedStatus);
        if (!string.IsNullOrWhiteSpace(type) && Enum.TryParse<JobType>(type, ignoreCase: true, out var parsedType))
            query = query.Where(j => j.Type == parsedType);

        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(j => j.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new PagedResult<Job>(items, page, pageSize, total);
    }

    public async Task<PagedResult<DeadLetterMessage>> GetDeadLettersAsync(int page, int pageSize, string? queueName, CancellationToken cancellationToken = default)
    {
        var query = context.DeadLetterMessages.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(queueName)) query = query.Where(d => d.QueueName == queueName.Trim());
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(d => d.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new PagedResult<DeadLetterMessage>(items, page, pageSize, total);
    }

    public Task<DeadLetterMessage?> GetDeadLetterByIdAsync(Guid id, CancellationToken cancellationToken = default)
        => context.DeadLetterMessages.FirstOrDefaultAsync(d => d.Id == id, cancellationToken);

    public Task RemoveDeadLetterAsync(DeadLetterMessage message, CancellationToken cancellationToken = default)
    {
        context.DeadLetterMessages.Remove(message);
        return Task.CompletedTask;
    }

    public async Task AddAdminActionAsync(AdminAction action, CancellationToken cancellationToken = default)
        => await context.AdminActions.AddAsync(action, cancellationToken);

    public async Task UpsertWorkerHeartbeatAsync(
        string workerName, string workerInstanceId, List<string> queues,
        WorkerHeartbeatStatus status, string? metadataJson, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var existing = await context.WorkerHeartbeats.FirstOrDefaultAsync(
            w => w.WorkerName == workerName && w.WorkerInstanceId == workerInstanceId,
            cancellationToken);
        if (existing is null)
        {
            var created = WorkerHeartbeat.Create(workerName, workerInstanceId, queues, metadataJson, now);
            created.Heartbeat(status, now);
            await context.WorkerHeartbeats.AddAsync(created, cancellationToken);
        }
        else
        {
            existing.Heartbeat(status, now);
        }
    }

    public async Task<IReadOnlyList<WorkerHeartbeat>> GetWorkerHeartbeatsAsync(CancellationToken cancellationToken = default)
        => await context.WorkerHeartbeats.AsNoTracking()
            .OrderByDescending(w => w.LastSeenAt)
            .Take(100)
            .ToListAsync(cancellationToken);
}
