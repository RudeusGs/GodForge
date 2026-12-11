using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace GodForge.Infrastructure.Messaging;

public sealed class RedisWorkspaceRealtimePublisher : IWorkspaceRealtimePublisher
{
    public const string ChannelName = "godforge:realtime:events";
    public const string ControlChannelName = "godforge:realtime:control";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IConnectionMultiplexer? _redis;
    private readonly IClock _clock;
    private readonly ILogger<RedisWorkspaceRealtimePublisher> _logger;

    /// <summary>
    /// In-process listener invoked when Redis is unavailable so single-instance deployments
    /// still deliver authorized realtime invalidation events.
    /// </summary>
    public event Func<WorkspaceRealtimeEvent, CancellationToken, Task>? LocalEventPublished;

    /// <summary>
    /// In-process listener invoked immediately on every access revocation control event so the
    /// originating API instance evicts SignalR connections without waiting for a Redis round-trip.
    /// </summary>
    public event Func<WorkspaceRealtimeControlEvent, CancellationToken, Task>? LocalControlEventPublished;

    public RedisWorkspaceRealtimePublisher(
        IClock clock,
        ILogger<RedisWorkspaceRealtimePublisher> logger,
        IConnectionMultiplexer? redis = null)
    {
        _clock = clock;
        _logger = logger;
        _redis = redis;
    }

    public async Task PublishAsync(WorkspaceRealtimeEvent realtimeEvent, CancellationToken cancellationToken = default)
    {
        if (realtimeEvent.ProjectId is null && realtimeEvent.UserId is null)
            return;

        var normalized = realtimeEvent.Timestamp is null
            ? realtimeEvent with { Timestamp = _clock.UtcNow }
            : realtimeEvent;

        if (_redis is not null && _redis.IsConnected)
        {
            try
            {
                var payload = JsonSerializer.Serialize(normalized, SerializerOptions);
                await _redis.GetSubscriber().PublishAsync(RedisChannel.Literal(ChannelName), payload);
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Redis realtime event publish failed for {EventType}; falling back to local dispatch.", normalized.EventType);
            }
        }

        await InvokeLocalHandlersAsync(LocalEventPublished, normalized, cancellationToken);
    }

    public async Task PublishControlEventAsync(WorkspaceRealtimeControlEvent controlEvent, CancellationToken cancellationToken = default)
    {
        var normalized = controlEvent.Timestamp is null
            ? controlEvent with { Timestamp = _clock.UtcNow }
            : controlEvent;

        // Always evict local connections immediately so the originating instance never leaks
        // events in the window before Redis pub/sub fan-out returns.
        await InvokeLocalHandlersAsync(LocalControlEventPublished, normalized, cancellationToken);

        if (_redis is null || !_redis.IsConnected)
            return;

        try
        {
            var payload = JsonSerializer.Serialize(normalized, SerializerOptions);
            await _redis.GetSubscriber().PublishAsync(RedisChannel.Literal(ControlChannelName), payload);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Best-effort Redis realtime control publish failed for scope {Scope}.", normalized.Scope);
        }
    }

    private async Task InvokeLocalHandlersAsync<T>(
        Func<T, CancellationToken, Task>? handler,
        T payload,
        CancellationToken cancellationToken)
    {
        if (handler is null)
            return;

        foreach (var subscriber in handler.GetInvocationList().Cast<Func<T, CancellationToken, Task>>())
        {
            try
            {
                await subscriber(payload, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Local realtime handler failed for {PayloadType}.", typeof(T).Name);
            }
        }
    }
}
