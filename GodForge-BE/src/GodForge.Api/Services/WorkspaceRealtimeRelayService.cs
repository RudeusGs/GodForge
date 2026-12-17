using System.Text.Json;
using GodForge.Api.Hubs;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Security;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Messaging;
using Microsoft.AspNetCore.SignalR;
using StackExchange.Redis;

namespace GodForge.Api.Services;

/// <summary>
/// Relays safe real-time invalidation events from Redis Pub/Sub (or local fallback)
/// to verified, currently-authorized SignalR connections on <see cref="WorkspaceHub"/>,
/// and enforces server-side access revocation and JWT expiration across all tabs,
/// devices, and API instances without relying on client-side LeaveProject calls.
/// </summary>
public sealed class WorkspaceRealtimeRelayService : BackgroundService
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan DefaultRevalidationInterval = TimeSpan.FromSeconds(15);

    private readonly IHubContext<WorkspaceHub> _hubContext;
    private readonly WorkspaceConnectionRegistry _registry;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IClock _clock;
    private readonly ILogger<WorkspaceRealtimeRelayService> _logger;
    private readonly RedisWorkspaceRealtimePublisher? _localPublisher;
    private readonly IConnectionMultiplexer? _redis;
    private readonly TimeSpan _revalidationInterval = DefaultRevalidationInterval;

    public WorkspaceRealtimeRelayService(
        IHubContext<WorkspaceHub> hubContext,
        WorkspaceConnectionRegistry registry,
        IServiceScopeFactory scopeFactory,
        IClock clock,
        ILogger<WorkspaceRealtimeRelayService> logger,
        RedisWorkspaceRealtimePublisher? localPublisher = null,
        IConnectionMultiplexer? redis = null)
    {
        _hubContext = hubContext;
        _registry = registry;
        _scopeFactory = scopeFactory;
        _clock = clock;
        _logger = logger;
        _localPublisher = localPublisher;
        _redis = redis;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Func<WorkspaceRealtimeEvent, CancellationToken, Task>? localEventHandler = null;
        Func<WorkspaceRealtimeControlEvent, CancellationToken, Task>? localControlHandler = null;

        if (_localPublisher is not null)
        {
            localEventHandler = (evt, ct) => RelayEventAsync(evt, ct);
            localControlHandler = (ctrl, ct) => ApplyControlEventAsync(ctrl, ct);
            _localPublisher.LocalEventPublished += localEventHandler;
            _localPublisher.LocalControlEventPublished += localControlHandler;
        }

        try
        {
            var tasks = new List<Task>
            {
                RunRevalidationLoopAsync(stoppingToken)
            };

            if (_redis is not null)
            {
                tasks.Add(RunRedisEventLoopAsync(stoppingToken));
                tasks.Add(RunRedisControlLoopAsync(stoppingToken));
            }
            else
            {
                _logger.LogDebug("WorkspaceRealtimeRelayService running in local-only mode because Redis is not configured.");
            }

            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown.
        }
        finally
        {
            if (_localPublisher is not null)
            {
                if (localEventHandler is not null)
                    _localPublisher.LocalEventPublished -= localEventHandler;
                if (localControlHandler is not null)
                    _localPublisher.LocalControlEventPublished -= localControlHandler;
            }
        }
    }

    private async Task RunRedisEventLoopAsync(CancellationToken stoppingToken)
    {
        var subscriber = _redis!.GetSubscriber();
        var channel = RedisChannel.Literal(RedisWorkspaceRealtimePublisher.ChannelName);
        ChannelMessageQueue? queue = null;

        try
        {
            queue = await subscriber.SubscribeAsync(channel);
            _logger.LogInformation("Subscribed to Redis realtime channel {Channel}.", RedisWorkspaceRealtimePublisher.ChannelName);

            await foreach (var message in queue.WithCancellation(stoppingToken))
            {
                if (message.Message.IsNullOrEmpty)
                    continue;

                try
                {
                    var evt = JsonSerializer.Deserialize<WorkspaceRealtimeEvent>(message.Message.ToString(), SerializerOptions);
                    if (evt is not null)
                        await RelayEventAsync(evt, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to relay workspace realtime event.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "WorkspaceRealtimeRelayService event loop stopped unexpectedly.");
        }
        finally
        {
            if (queue is not null)
            {
                try { await queue.UnsubscribeAsync(); } catch { /* ignore shutdown errors */ }
            }
        }
    }

    private async Task RunRedisControlLoopAsync(CancellationToken stoppingToken)
    {
        var subscriber = _redis!.GetSubscriber();
        var channel = RedisChannel.Literal(RedisWorkspaceRealtimePublisher.ControlChannelName);
        ChannelMessageQueue? queue = null;

        try
        {
            queue = await subscriber.SubscribeAsync(channel);
            _logger.LogInformation("Subscribed to Redis realtime control channel {Channel}.", RedisWorkspaceRealtimePublisher.ControlChannelName);

            await foreach (var message in queue.WithCancellation(stoppingToken))
            {
                if (message.Message.IsNullOrEmpty)
                    continue;

                try
                {
                    var control = JsonSerializer.Deserialize<WorkspaceRealtimeControlEvent>(message.Message.ToString(), SerializerOptions);
                    if (control is not null)
                        await ApplyControlEventAsync(control, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to process workspace realtime revocation control event.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "WorkspaceRealtimeRelayService control loop stopped unexpectedly.");
        }
        finally
        {
            if (queue is not null)
            {
                try { await queue.UnsubscribeAsync(); } catch { /* ignore shutdown errors */ }
            }
        }
    }

    private async Task RunRevalidationLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_revalidationInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await SweepActiveConnectionsAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Graceful shutdown.
        }
    }

    public async Task ApplyControlEventAsync(WorkspaceRealtimeControlEvent control, CancellationToken cancellationToken)
    {
        switch (control.Scope)
        {
            case WorkspaceAccessRevocationScope.ProjectMembership
                when control.UserId is { } userId && control.ProjectId is { } projectId:
                foreach (var conn in _registry.GetConnectionsForUser(userId))
                {
                    await EvictFromProjectAsync(conn, projectId, cancellationToken);
                }
                break;

            case WorkspaceAccessRevocationScope.OrganizationMembership
                when control.UserId is { } orgUserId:
                var userConns = _registry.GetConnectionsForUser(orgUserId);
                if (control.ProjectIds is { Count: > 0 } revokedProjects)
                {
                    foreach (var conn in userConns)
                    {
                        foreach (var projectId in revokedProjects)
                            await EvictFromProjectAsync(conn, projectId, cancellationToken);
                    }
                }
                else
                {
                    await RevalidateConnectionsAsync(userConns, cancellationToken);
                }
                break;

            case WorkspaceAccessRevocationScope.ProjectDeleted
                when control.ProjectId is { } deletedProjectId:
                foreach (var conn in _registry.GetConnectionsForProject(deletedProjectId))
                {
                    await EvictFromProjectAsync(conn, deletedProjectId, cancellationToken);
                }
                break;

            case WorkspaceAccessRevocationScope.Session
                when control.SessionId is { } sessionId:
                foreach (var conn in _registry.GetConnectionsForSession(sessionId))
                {
                    await EvictAndAbortConnectionAsync(conn, cancellationToken);
                }
                break;

            case WorkspaceAccessRevocationScope.User
                when control.UserId is { } disabledUserId:
                foreach (var conn in _registry.GetConnectionsForUser(disabledUserId))
                {
                    await EvictAndAbortConnectionAsync(conn, cancellationToken);
                }
                break;
        }
    }

    public async Task RelayEventAsync(WorkspaceRealtimeEvent evt, CancellationToken cancellationToken)
    {
        var projectCandidates = evt.ProjectId is { } projectId && projectId != Guid.Empty
            ? _registry.GetConnectionsForProject(projectId)
            : Array.Empty<WorkspaceConnectionState>();
        var userCandidates = evt.UserId is { } userId && userId != Guid.Empty
            ? _registry.GetConnectionsForUser(userId)
            : Array.Empty<WorkspaceConnectionState>();

        if (projectCandidates.Count == 0 && userCandidates.Count == 0)
            return;

        using var scope = _scopeFactory.CreateScope();
        var authService = scope.ServiceProvider.GetRequiredService<Application.Common.Security.IAuthorizationService>();
        var sessionValidation = scope.ServiceProvider.GetRequiredService<ISessionValidationService>();
        var tokenBlacklist = scope.ServiceProvider.GetRequiredService<ITokenBlacklistService>();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var now = _clock.UtcNow;

        var sessionValidityCache = new Dictionary<string, bool>(StringComparer.Ordinal);
        var projectAccessCache = new Dictionary<(Guid UserId, Guid ProjectId), bool>();
        var deliveredConnectionIds = new HashSet<string>(StringComparer.Ordinal);

        var isUserTargeted = evt.UserId is { } checkUserId && checkUserId != Guid.Empty;
        if (!isUserTargeted && evt.ProjectId is { } targetProjectId && targetProjectId != Guid.Empty)
        {
            foreach (var conn in projectCandidates)
            {
                if (!await IsConnectionSessionValidAsync(conn, now, sessionValidation, tokenBlacklist, users, sessionValidityCache, cancellationToken))
                {
                    await EvictAndAbortConnectionAsync(conn, cancellationToken);
                    continue;
                }

                if (!await HasProjectAccessAsync(conn.UserId, targetProjectId, authService, projectAccessCache, cancellationToken))
                {
                    await EvictFromProjectAsync(conn, targetProjectId, cancellationToken);
                    continue;
                }

                await _hubContext.Clients
                    .Client(conn.ConnectionId)
                    .SendAsync("workspaceEvent", evt, cancellationToken);
                deliveredConnectionIds.Add(conn.ConnectionId);
            }
        }

        if (evt.UserId is { } targetUserId && targetUserId != Guid.Empty)
        {
            foreach (var conn in userCandidates)
            {
                if (deliveredConnectionIds.Contains(conn.ConnectionId))
                    continue;

                if (!await IsConnectionSessionValidAsync(conn, now, sessionValidation, tokenBlacklist, users, sessionValidityCache, cancellationToken))
                {
                    await EvictAndAbortConnectionAsync(conn, cancellationToken);
                    continue;
                }

                if (evt.ProjectId is { } scopedProjectId && scopedProjectId != Guid.Empty &&
                    !await HasProjectAccessAsync(conn.UserId, scopedProjectId, authService, projectAccessCache, cancellationToken))
                {
                    await EvictFromProjectAsync(conn, scopedProjectId, cancellationToken);
                    continue;
                }

                await _hubContext.Clients
                    .Client(conn.ConnectionId)
                    .SendAsync("workspaceEvent", evt, cancellationToken);
            }
        }
    }

    public Task SweepActiveConnectionsAsync(CancellationToken cancellationToken)
        => RevalidateConnectionsAsync(_registry.GetAllConnections(), cancellationToken);

    private async Task RevalidateConnectionsAsync(
        IReadOnlyList<WorkspaceConnectionState> connections,
        CancellationToken cancellationToken)
    {
        if (connections.Count == 0)
            return;

        using var scope = _scopeFactory.CreateScope();
        var authService = scope.ServiceProvider.GetRequiredService<Application.Common.Security.IAuthorizationService>();
        var sessionValidation = scope.ServiceProvider.GetRequiredService<ISessionValidationService>();
        var tokenBlacklist = scope.ServiceProvider.GetRequiredService<ITokenBlacklistService>();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var now = _clock.UtcNow;

        var sessionValidityCache = new Dictionary<string, bool>(StringComparer.Ordinal);
        var projectAccessCache = new Dictionary<(Guid UserId, Guid ProjectId), bool>();

        foreach (var conn in connections)
        {
            if (!await IsConnectionSessionValidAsync(conn, now, sessionValidation, tokenBlacklist, users, sessionValidityCache, cancellationToken))
            {
                await EvictAndAbortConnectionAsync(conn, cancellationToken);
                continue;
            }

            foreach (var projectId in conn.JoinedProjects.Keys.ToArray())
            {
                if (!await HasProjectAccessAsync(conn.UserId, projectId, authService, projectAccessCache, cancellationToken))
                {
                    await EvictFromProjectAsync(conn, projectId, cancellationToken);
                }
            }
        }
    }

    private static async Task<bool> IsConnectionSessionValidAsync(
        WorkspaceConnectionState conn,
        DateTimeOffset now,
        ISessionValidationService sessionValidation,
        ITokenBlacklistService tokenBlacklist,
        IUserRepository users,
        Dictionary<string, bool> cache,
        CancellationToken cancellationToken)
    {
        if (conn.TokenExpiresAt <= now)
            return false;

        var key = $"{conn.SessionId:N}:{conn.UserId:N}:{conn.SecurityStamp}:{conn.Jti ?? string.Empty}";
        if (cache.TryGetValue(key, out var cached))
            return cached;

        var valid = true;
        if (!string.IsNullOrWhiteSpace(conn.Jti) &&
            await tokenBlacklist.IsBlacklistedAsync(conn.Jti, cancellationToken))
        {
            valid = false;
        }

        if (valid && !await sessionValidation.IsValidAsync(conn.SessionId, conn.UserId, conn.SecurityStamp, now, cancellationToken))
        {
            valid = false;
        }

        if (valid)
        {
            var user = await users.GetByIdAsync(conn.UserId, cancellationToken);
            valid = user is { Status: UserStatus.Active, DeletedAt: null }
                && string.Equals(user.SecurityStamp, conn.SecurityStamp, StringComparison.Ordinal);
        }

        cache[key] = valid;
        return valid;
    }

    private static async Task<bool> HasProjectAccessAsync(
        Guid userId,
        Guid projectId,
        Application.Common.Security.IAuthorizationService authService,
        Dictionary<(Guid UserId, Guid ProjectId), bool> cache,
        CancellationToken cancellationToken)
    {
        var key = (userId, projectId);
        if (cache.TryGetValue(key, out var cached))
            return cached;

        var allowed = await authService.HasPermissionAsync(userId, projectId, Permissions.ProjectsRead, cancellationToken);
        cache[key] = allowed;
        return allowed;
    }

    private async Task EvictFromProjectAsync(WorkspaceConnectionState conn, Guid projectId, CancellationToken cancellationToken)
    {
        _registry.RemoveProject(conn.ConnectionId, projectId);
        try
        {
            await _hubContext.Groups.RemoveFromGroupAsync(conn.ConnectionId, WorkspaceHub.ProjectGroup(projectId), cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Group removal failed while evicting connection {ConnectionId} from project {ProjectId}.", conn.ConnectionId, projectId);
        }
    }

    private async Task EvictAndAbortConnectionAsync(WorkspaceConnectionState conn, CancellationToken cancellationToken)
    {
        _registry.Unregister(conn.ConnectionId);
        foreach (var projectId in conn.JoinedProjects.Keys.ToArray())
        {
            conn.JoinedProjects.TryRemove(projectId, out _);
            try
            {
                await _hubContext.Groups.RemoveFromGroupAsync(conn.ConnectionId, WorkspaceHub.ProjectGroup(projectId), cancellationToken);
            }
            catch
            {
                // Ignore group cleanup errors while terminating connection.
            }
        }

        try
        {
            await _hubContext.Groups.RemoveFromGroupAsync(conn.ConnectionId, WorkspaceHub.UserGroup(conn.UserId), cancellationToken);
        }
        catch
        {
            // Ignore group cleanup errors while terminating connection.
        }

        conn.Abort();
    }
}
