namespace GodForge.Application.Common.Interfaces;

/// <summary>
/// Safe, lightweight real-time invalidation event broadcast to authorized clients.
/// Clients treat this as a refresh trigger; PostgreSQL via API remains the source of truth.
/// Never include secrets, tokens, or raw repository payloads.
/// </summary>
public sealed record WorkspaceRealtimeEvent(
    string EventType,
    Guid? ProjectId = null,
    Guid? UserId = null,
    Guid? JobId = null,
    string? Status = null,
    int? Progress = null,
    string? Stage = null,
    string? ErrorCode = null,
    DateTimeOffset? Timestamp = null);

public interface IWorkspaceRealtimePublisher
{
    Task PublishAsync(WorkspaceRealtimeEvent realtimeEvent, CancellationToken cancellationToken = default);
}
