using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace GodForge.Infrastructure.Messaging;

public sealed class RedisWorkspaceRealtimePublisher : IWorkspaceRealtimePublisher
{
    public const string ChannelName = "godforge:realtime:events";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IConnectionMultiplexer? _redis;
    private readonly IClock _clock;
    private readonly ILogger<RedisWorkspaceRealtimePublisher> _logger;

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
        if (_redis is null || !_redis.IsConnected)
            return;

        if (realtimeEvent.ProjectId is null && realtimeEvent.UserId is null)
            return;

        try
        {
            var normalized = realtimeEvent.Timestamp is null
                ? realtimeEvent with { Timestamp = _clock.UtcNow }
                : realtimeEvent;
            var payload = JsonSerializer.Serialize(normalized, SerializerOptions);
            await _redis.GetSubscriber().PublishAsync(RedisChannel.Literal(ChannelName), payload);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Best-effort realtime event publish skipped for {EventType}.", realtimeEvent.EventType);
        }
    }
}
