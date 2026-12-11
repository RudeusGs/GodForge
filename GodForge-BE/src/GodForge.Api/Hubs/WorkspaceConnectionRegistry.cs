using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace GodForge.Api.Hubs;

/// <summary>
/// Tracks live SignalR connections on this API node together with their bound identity,
/// session, JWT expiration, and joined projects so server-side authorization revocation
/// and token expiration take effect immediately across all tabs, devices, and instances.
/// </summary>
public sealed class WorkspaceConnectionRegistry
{
    private readonly ConcurrentDictionary<string, WorkspaceConnectionState> _connections = new(StringComparer.Ordinal);

    public void Register(WorkspaceConnectionState state)
    {
        _connections[state.ConnectionId] = state;
    }

    public bool TryGet(string connectionId, out WorkspaceConnectionState state)
        => _connections.TryGetValue(connectionId, out state!);

    public WorkspaceConnectionState? Unregister(string connectionId)
        => _connections.TryRemove(connectionId, out var removed) ? removed : null;

    public void AddProject(string connectionId, Guid projectId)
    {
        if (_connections.TryGetValue(connectionId, out var state))
            state.JoinedProjects[projectId] = 0;
    }

    public bool RemoveProject(string connectionId, Guid projectId)
        => _connections.TryGetValue(connectionId, out var state) && state.JoinedProjects.TryRemove(projectId, out _);

    public IReadOnlyList<WorkspaceConnectionState> GetConnectionsForProject(Guid projectId)
        => _connections.Values.Where(c => c.JoinedProjects.ContainsKey(projectId)).ToArray();

    public IReadOnlyList<WorkspaceConnectionState> GetConnectionsForUser(Guid userId)
        => _connections.Values.Where(c => c.UserId == userId).ToArray();

    public IReadOnlyList<WorkspaceConnectionState> GetConnectionsForSession(Guid sessionId)
        => _connections.Values.Where(c => c.SessionId == sessionId).ToArray();

    public IReadOnlyList<WorkspaceConnectionState> GetAllConnections()
        => _connections.Values.ToArray();

    public int ActiveConnectionCount => _connections.Count;
}

public sealed class WorkspaceConnectionState
{
    private readonly Action _abort;

    public WorkspaceConnectionState(
        string connectionId,
        Guid userId,
        Guid sessionId,
        string securityStamp,
        string? jti,
        DateTimeOffset tokenExpiresAt,
        Action abort)
    {
        ConnectionId = connectionId;
        UserId = userId;
        SessionId = sessionId;
        SecurityStamp = securityStamp;
        Jti = jti;
        TokenExpiresAt = tokenExpiresAt;
        _abort = abort;
    }

    public string ConnectionId { get; }
    public Guid UserId { get; }
    public Guid SessionId { get; }
    public string SecurityStamp { get; }
    public string? Jti { get; }
    public DateTimeOffset TokenExpiresAt { get; }
    public ConcurrentDictionary<Guid, byte> JoinedProjects { get; } = new();

    public void Abort()
    {
        try
        {
            _abort();
        }
        catch
        {
            // Connection may already be closed/disposed.
        }
    }

    public static WorkspaceConnectionState FromHubContext(
        HubCallerContext context,
        Guid userId,
        Guid sessionId,
        string securityStamp,
        string? jti,
        DateTimeOffset tokenExpiresAt)
        => new(
            context.ConnectionId,
            userId,
            sessionId,
            securityStamp,
            jti,
            tokenExpiresAt,
            context.Abort);
}
