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

public enum WorkspaceAccessRevocationScope
{
    ProjectMembership = 1,
    OrganizationMembership = 2,
    Session = 3,
    User = 4,
    ProjectDeleted = 5
}

/// <summary>
/// Server-to-server authorization revocation control message broadcast across API instances
/// so active SignalR connections lose unauthorized project subscriptions or are aborted immediately.
/// </summary>
public sealed record WorkspaceRealtimeControlEvent(
    WorkspaceAccessRevocationScope Scope,
    Guid? UserId = null,
    Guid? ProjectId = null,
    Guid? OrganizationId = null,
    Guid? SessionId = null,
    IReadOnlyCollection<Guid>? ProjectIds = null,
    string? Reason = null,
    DateTimeOffset? Timestamp = null);

public interface IWorkspaceRealtimePublisher
{
    Task PublishAsync(WorkspaceRealtimeEvent realtimeEvent, CancellationToken cancellationToken = default);

    Task PublishControlEventAsync(WorkspaceRealtimeControlEvent controlEvent, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
