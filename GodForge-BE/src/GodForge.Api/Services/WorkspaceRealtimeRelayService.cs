using System.Text.Json;
using GodForge.Api.Hubs;
using GodForge.Application.Common.Interfaces;
using GodForge.Infrastructure.Messaging;
using Microsoft.AspNetCore.SignalR;
using StackExchange.Redis;

namespace GodForge.Api.Services;

/// <summary>
/// Relays safe real-time invalidation events from Redis Pub/Sub (emitted by Worker and API nodes)
/// to authorized SignalR clients connected to <see cref="WorkspaceHub"/>.
/// </summary>
public sealed class WorkspaceRealtimeRelayService : BackgroundService
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IHubContext<WorkspaceHub> _hubContext;
    private readonly ILogger<WorkspaceRealtimeRelayService> _logger;
    private readonly IConnectionMultiplexer? _redis;

    public WorkspaceRealtimeRelayService(
        IHubContext<WorkspaceHub> hubContext,
        ILogger<WorkspaceRealtimeRelayService> logger,
        IConnectionMultiplexer? redis = null)
    {
        _hubContext = hubContext;
        _logger = logger;
        _redis = redis;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_redis is null)
        {
            _logger.LogDebug("WorkspaceRealtimeRelayService inactive because Redis is not configured.");
            return;
        }

        var subscriber = _redis.GetSubscriber();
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
                    if (evt is null)
                        continue;

                    if (evt.ProjectId is { } projectId && projectId != Guid.Empty)
                    {
                        await _hubContext.Clients
                            .Group(WorkspaceHub.ProjectGroup(projectId))
                            .SendAsync("workspaceEvent", evt, stoppingToken);
                    }

                    if (evt.UserId is { } userId && userId != Guid.Empty)
                    {
                        await _hubContext.Clients
                            .Group(WorkspaceHub.UserGroup(userId))
                            .SendAsync("workspaceEvent", evt, stoppingToken);
                    }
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
            _logger.LogWarning(ex, "WorkspaceRealtimeRelayService stopped unexpectedly.");
        }
        finally
        {
            if (queue is not null)
            {
                try { await queue.UnsubscribeAsync(); } catch { /* ignore shutdown errors */ }
            }
        }
    }
}
