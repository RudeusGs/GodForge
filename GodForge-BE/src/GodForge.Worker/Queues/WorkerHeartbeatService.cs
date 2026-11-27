using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Domain.Enums;

namespace GodForge.Worker.Queues;

public sealed class WorkerHeartbeatService(
    IServiceScopeFactory scopeFactory,
    IClock clock,
    ILogger<WorkerHeartbeatService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private readonly string _workerName = "GodForge.Worker";
    private readonly string _instanceId = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid().ToString("N")[..8]}";
    private static readonly List<string> ActiveQueues =
    [
        WorkerQueueNames.RepositoryPipeline,
        WorkerQueueNames.HostedRepositoryProvision,
        WorkerQueueNames.HostedRepositoryReconcile,
        WorkerQueueNames.RepositorySync
    ];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await WriteHeartbeatAsync(WorkerHeartbeatStatus.Running, stoppingToken);

        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await WriteHeartbeatAsync(WorkerHeartbeatStatus.Running, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            await WriteHeartbeatAsync(WorkerHeartbeatStatus.Stopped, CancellationToken.None);
        }
    }

    private async Task WriteHeartbeatAsync(WorkerHeartbeatStatus status, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IJobOperationsStore>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await store.UpsertWorkerHeartbeatAsync(_workerName, _instanceId, ActiveQueues, status, null, clock.UtcNow, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Worker heartbeat update failed for {InstanceId}", _instanceId);
        }
    }
}
