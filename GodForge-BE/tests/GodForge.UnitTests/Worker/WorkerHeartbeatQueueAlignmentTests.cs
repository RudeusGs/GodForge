using GodForge.Application.Common.Constants;
using GodForge.Worker.Queues;

namespace GodForge.UnitTests.Worker;

public sealed class WorkerHeartbeatQueueAlignmentTests
{
    [Fact]
    public void WorkerHeartbeat_ActiveQueues_MatchesAllConsumedRabbitMqQueues()
    {
        var expected = new[]
        {
            WorkerQueueNames.RepositoryPipeline,
            WorkerQueueNames.HostedRepositoryProvision,
            WorkerQueueNames.HostedRepositoryReconcile,
            WorkerQueueNames.RepositorySync,
            WorkerQueueNames.ReportExport,
            WorkerQueueNames.RepositoryContext,
            WorkerQueueNames.ForgejoIdentityProvision,
        };

        Assert.Equal(expected.OrderBy(q => q, StringComparer.Ordinal), WorkerQueueNames.ActiveWorkerQueues.OrderBy(q => q, StringComparer.Ordinal));
        Assert.Equal(WorkerQueueNames.ActiveWorkerQueues, WorkerHeartbeatService.ActiveQueues);
        Assert.DoesNotContain(WorkerQueueNames.DeadLetter, WorkerHeartbeatService.ActiveQueues);
    }
}
