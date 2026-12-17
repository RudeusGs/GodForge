using System.Text.Json;
using System.Text.Json.Nodes;
using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Ops;

public sealed class Job : BaseAuditableEntity
{
    public Guid ProjectId { get; private set; }
    public Guid? RepositoryId { get; private set; }
    public JobType Type { get; private set; }
    public JobStatus Status { get; private set; }
    public string QueueName { get; private set; } = null!;
    public int Priority { get; private set; }
    public int Progress { get; private set; }
    public string? Payload { get; private set; }
    public string? Result { get; private set; }
    public string? Metadata { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public int MaxAttempts { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTimeOffset AvailableAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public DateTimeOffset? TimeoutAt { get; private set; }
    public DateTimeOffset? LastHeartbeatAt { get; private set; }
    public Guid? ClaimToken { get; private set; }
    public DateTimeOffset? CancellationRequestedAt { get; private set; }
    public string? ErrorCode { get; private set; }
    public string? ErrorMessage { get; private set; }
    public Guid? TriggeredBy { get; private set; }
    public string CorrelationId { get; private set; } = default!;

    private Job() { }

    public static Job Create(Guid projectId, Guid? repositoryId, JobType type, string queueName, int priority, string? payload, string? idempotencyKey, int maxAttempts, Guid? triggeredBy, string correlationId, DateTimeOffset availableAt, DateTimeOffset now)
    {
        EnumGuard.ThrowIfUndefined(type, nameof(type));
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (maxAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), "A job must allow at least one attempt.");

        return new Job
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            RepositoryId = repositoryId,
            Type = type,
            Status = JobStatus.Queued,
            QueueName = queueName,
            Priority = priority,
            Progress = 0,
            Payload = payload,
            IdempotencyKey = idempotencyKey,
            MaxAttempts = maxAttempts,
            AttemptCount = 0,
            AvailableAt = availableAt,
            TriggeredBy = triggeredBy,
            CorrelationId = correlationId,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public int CycleAttemptOffset => ReadMetadataInt("cycleAttemptOffset");
    public int CycleAttemptCount => Math.Max(0, AttemptCount - CycleAttemptOffset);
    public bool HasRemainingRetryBudget => CycleAttemptCount < MaxAttempts;
    public Guid? RetriedBy => ReadMetadataGuid("retriedBy");
    public Guid? EffectiveActorId => RetriedBy ?? TriggeredBy;
    public string? PinnedCommitSha => ReadMetadataString("pinnedCommitSha");

    public void MarkRunning(DateTimeOffset now)
    {
        EnsureStatus(JobStatus.Queued, JobStatus.Retrying);
        if (AvailableAt > now)
            throw new InvalidOperationException("A job cannot run before its available time.");

        Status = JobStatus.Running;
        Progress = 0;
        StartedAt ??= now;
        LastHeartbeatAt = now;
        ClaimToken = Guid.NewGuid();
        AttemptCount++;
        ErrorCode = null;
        ErrorMessage = null;
        UpdatedAt = now;
    }

    public void RetryHostedProvision(DateTimeOffset now, Guid actorId)
    {
        if (Type != JobType.ProvisionHostedRepository || Status is not (JobStatus.Failed or JobStatus.DeadLettered))
            throw new InvalidOperationException("Only failed hosted provisioning can be retried.");
        if (actorId == Guid.Empty) throw new ArgumentException("A retry actor is required.", nameof(actorId));
        UpdateMetadata(node =>
        {
            node["cycleAttemptOffset"] = AttemptCount;
            node["retriedBy"] = actorId.ToString("D");
            node["retriedAt"] = now.ToString("O");
            node.Remove("pinnedCommitSha");
        });
        Status = JobStatus.Queued;
        Progress = 0;
        AvailableAt = now;
        CompletedAt = null;
        ErrorCode = null;
        ErrorMessage = null;
        UpdatedAt = now;
    }

    public void Retry(DateTimeOffset now, Guid actorId)
    {
        EnsureStatus(JobStatus.Failed, JobStatus.Timeout, JobStatus.DeadLettered, JobStatus.Cancelled);
        if (actorId == Guid.Empty) throw new ArgumentException("A retry actor is required.", nameof(actorId));
        UpdateMetadata(node =>
        {
            node["cycleAttemptOffset"] = AttemptCount;
            node["retriedBy"] = actorId.ToString("D");
            node["retriedAt"] = now.ToString("O");
            node.Remove("pinnedCommitSha");
        });
        Status = JobStatus.Queued;
        Progress = 0;
        AvailableAt = now;
        StartedAt = null;
        CompletedAt = null;
        CancelledAt = null;
        TimeoutAt = null;
        CancellationRequestedAt = null;
        ClaimToken = null;
        ErrorCode = null;
        ErrorMessage = null;
        UpdatedAt = now;
    }

    public void PinResolvedCommitSha(string commitSha, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commitSha);
        var normalized = commitSha.Trim().ToLowerInvariant();
        if (string.Equals(PinnedCommitSha, normalized, StringComparison.OrdinalIgnoreCase))
            return;

        UpdateMetadata(node => node["pinnedCommitSha"] = normalized);
        UpdatedAt = now;
    }

    public void MarkTimedOut(string errorCode, string errorMessage, DateTimeOffset now)
    {
        EnsureStatus(JobStatus.Running);
        TimeoutAt = now;
        SetFailure(JobStatus.Timeout, errorCode, errorMessage, now);
    }

    public void UpdateProgress(int progress, DateTimeOffset now)
    {
        EnsureStatus(JobStatus.Running);
        if (progress is < 0 or > 99)
            throw new ArgumentOutOfRangeException(nameof(progress), "Running job progress must be between 0 and 99.");
        if (progress < Progress)
            throw new InvalidOperationException("Job progress cannot move backwards.");

        Progress = progress;
        LastHeartbeatAt = now;
        UpdatedAt = now;
    }

    public void MarkCompleted(string? result, DateTimeOffset now)
    {
        EnsureStatus(JobStatus.Running);
        Status = JobStatus.Completed;
        Progress = 100;
        Result = result;
        ErrorCode = null;
        ErrorMessage = null;
        CompletedAt = now;
        LastHeartbeatAt = now;
        ClaimToken = null;
        UpdatedAt = now;
    }

    public void MarkFailed(string errorCode, string errorMessage, DateTimeOffset now)
    {
        EnsureStatus(JobStatus.Running);
        SetFailure(JobStatus.Failed, errorCode, errorMessage, now);
    }

    public void MarkRetrying(string errorCode, string errorMessage, DateTimeOffset availableAt, DateTimeOffset now)
    {
        EnsureStatus(JobStatus.Running);
        if (availableAt <= now)
            throw new ArgumentOutOfRangeException(nameof(availableAt), "A retry must be scheduled in the future.");

        Status = JobStatus.Retrying;
        ErrorCode = Required(errorCode, nameof(errorCode));
        ErrorMessage = Required(errorMessage, nameof(errorMessage));
        AvailableAt = availableAt;
        LastHeartbeatAt = now;
        ClaimToken = null;
        UpdatedAt = now;
    }

    public void MarkDeadLettered(string errorCode, string errorMessage, DateTimeOffset now)
    {
        EnsureStatus(JobStatus.Running, JobStatus.Queued, JobStatus.Retrying);
        SetFailure(JobStatus.DeadLettered, errorCode, errorMessage, now);
    }

    public void RequestCancellation(DateTimeOffset now)
    {
        if (IsTerminal(Status))
            return;

        CancellationRequestedAt ??= now;
        UpdatedAt = now;
    }

    public void Cancel(DateTimeOffset now)
    {
        if (IsTerminal(Status))
            return;

        Status = JobStatus.Cancelled;
        CancelledAt = now;
        LastHeartbeatAt = now;
        ClaimToken = null;
        UpdatedAt = now;
    }

    private void SetFailure(JobStatus status, string errorCode, string errorMessage, DateTimeOffset now)
    {
        Status = status;
        ErrorCode = Required(errorCode, nameof(errorCode));
        ErrorMessage = Required(errorMessage, nameof(errorMessage));
        CompletedAt = now;
        LastHeartbeatAt = now;
        ClaimToken = null;
        UpdatedAt = now;
    }

    private void EnsureStatus(params JobStatus[] allowed)
    {
        if (!allowed.Contains(Status))
            throw new InvalidOperationException($"Job transition is not valid from status '{Status}'.");
    }

    private static bool IsTerminal(JobStatus status)
        => status is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled or JobStatus.Timeout or JobStatus.DeadLettered;

    private static string Required(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        return value;
    }

    private void UpdateMetadata(Action<JsonObject> mutate)
    {
        JsonObject root;
        try
        {
            root = !string.IsNullOrWhiteSpace(Metadata) && JsonNode.Parse(Metadata) is JsonObject parsed
                ? parsed
                : new JsonObject();
        }
        catch (JsonException)
        {
            root = new JsonObject();
        }

        mutate(root);
        Metadata = root.ToJsonString();
    }

    private int ReadMetadataInt(string key)
    {
        if (string.IsNullOrWhiteSpace(Metadata)) return 0;
        try
        {
            using var doc = JsonDocument.Parse(Metadata);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(key, out var prop) &&
                prop.TryGetInt32(out var val) &&
                val >= 0)
            {
                return val;
            }
        }
        catch (JsonException) { }
        return 0;
    }

    private Guid? ReadMetadataGuid(string key)
    {
        if (string.IsNullOrWhiteSpace(Metadata)) return null;
        try
        {
            using var doc = JsonDocument.Parse(Metadata);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(key, out var prop) &&
                prop.ValueKind == JsonValueKind.String &&
                Guid.TryParse(prop.GetString(), out var guid) &&
                guid != Guid.Empty)
            {
                return guid;
            }
        }
        catch (JsonException) { }
        return null;
    }

    private string? ReadMetadataString(string key)
    {
        if (string.IsNullOrWhiteSpace(Metadata)) return null;
        try
        {
            using var doc = JsonDocument.Parse(Metadata);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(key, out var prop) &&
                prop.ValueKind == JsonValueKind.String)
            {
                var value = prop.GetString();
                return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
        }
        catch (JsonException) { }
        return null;
    }
}
