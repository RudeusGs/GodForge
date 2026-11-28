using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Jobs.Commands.CancelJob;
using GodForge.Application.Features.Jobs.Commands.RetryJob;
using GodForge.Application.Features.Jobs.Queries.AdminOperations;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Enums;
using Moq;

namespace GodForge.UnitTests.Application.Jobs;

public sealed class JobOperationsTests
{
    private readonly DateTimeOffset _now = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CancelJob_QueuedJob_CancelsImmediatelyAndAudits()
    {
        var projectId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var job = Job.Create(projectId, Guid.NewGuid(), JobType.AnalyzeProject, WorkerQueueNames.RepositoryPipeline, 0, null, "k1", 3, actorId, "corr", _now, _now);

        var jobs = new Mock<IJobRepository>();
        jobs.Setup(j => j.GetByIdAsync(job.Id, It.IsAny<CancellationToken>())).ReturnsAsync(job);
        var ops = new Mock<IJobOperationsStore>();
        var members = new Mock<IProjectMemberRepository>();
        members.Setup(m => m.GetMembershipAsync(projectId, actorId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ProjectMember.Create(projectId, Guid.NewGuid(), actorId, ProjectRole.Developer, ProjectMemberSource.Direct, null, _now));
        var auth = new Mock<IAuthorizationService>();
        auth.Setup(a => a.HasPermissionAsync(actorId, projectId, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var audit = new Mock<IAuditWriter>();
        var activity = new Mock<IActivityWriter>();
        var uow = new Mock<IUnitOfWork>();
        var clock = new Mock<IClock>();
        clock.Setup(c => c.UtcNow).Returns(_now);

        var handler = new CancelJobCommandHandler(jobs.Object, ops.Object, members.Object, auth.Object, audit.Object, activity.Object, uow.Object, clock.Object);
        var result = await handler.Handle(new CancelJobCommand(projectId, job.Id, actorId, "No longer needed", "corr"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("Cancelled", result.Value.Status);
        Assert.Equal(JobStatus.Cancelled, job.Status);
        ops.Verify(o => o.AddCancellationAsync(It.IsAny<JobCancellation>(), It.IsAny<CancellationToken>()), Times.Once);
        uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CancelJob_DeveloperCancellingOtherUsersJob_ReturnsForbidden()
    {
        var projectId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var job = Job.Create(projectId, Guid.NewGuid(), JobType.AnalyzeProject, WorkerQueueNames.RepositoryPipeline, 0, null, "k1", 3, otherUserId, "corr", _now, _now);

        var jobs = new Mock<IJobRepository>();
        jobs.Setup(j => j.GetByIdAsync(job.Id, It.IsAny<CancellationToken>())).ReturnsAsync(job);
        var members = new Mock<IProjectMemberRepository>();
        members.Setup(m => m.GetMembershipAsync(projectId, actorId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ProjectMember.Create(projectId, Guid.NewGuid(), actorId, ProjectRole.Developer, ProjectMemberSource.Direct, null, _now));
        var auth = new Mock<IAuthorizationService>();
        auth.Setup(a => a.HasPermissionAsync(actorId, projectId, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var handler = new CancelJobCommandHandler(jobs.Object, Mock.Of<IJobOperationsStore>(), members.Object, auth.Object, Mock.Of<IAuditWriter>(), Mock.Of<IActivityWriter>(), Mock.Of<IUnitOfWork>(), Mock.Of<IClock>());
        var result = await handler.Handle(new CancelJobCommand(projectId, job.Id, actorId, null, "corr"), CancellationToken.None);

        Assert.True(result.IsError);
        Assert.Equal("SECURITY_FORBIDDEN", result.Error?.Code);
    }

    [Fact]
    public async Task RetryJob_FailedAnalysisJob_RequeuesAndEnqueuesOutbox()
    {
        var orgId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var project = Project.Create(orgId, "Game", "game", null, "4.3", ProjectVisibility.Private, actorId, _now);
        var job = Job.Create(project.Id, Guid.NewGuid(), JobType.AnalyzeProject, WorkerQueueNames.RepositoryPipeline, 0, "{\"branch\":\"main\",\"analysisProfile\":\"health_overview\",\"includeAi\":false}", "k2", 3, actorId, "corr", _now, _now);
        job.MarkRunning(_now);
        job.MarkFailed("PARSER_FAILED", "Transient parse failure", _now);

        var jobs = new Mock<IJobRepository>();
        jobs.Setup(j => j.GetByIdAsync(job.Id, It.IsAny<CancellationToken>())).ReturnsAsync(job);
        var projects = new Mock<IProjectRepository>();
        projects.Setup(p => p.GetByIdAsync(project.Id, It.IsAny<CancellationToken>())).ReturnsAsync(project);
        var auth = new Mock<IAuthorizationService>();
        auth.Setup(a => a.HasPermissionAsync(actorId, project.Id, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var outbox = new Mock<IOutboxWriter>();
        var uow = new Mock<IUnitOfWork>();
        var clock = new Mock<IClock>();
        clock.Setup(c => c.UtcNow).Returns(_now);

        var handler = new RetryJobCommandHandler(jobs.Object, Mock.Of<IJobOperationsStore>(), projects.Object, Mock.Of<GodForge.Application.Features.Collaboration.ICollaborationStore>(), auth.Object, outbox.Object, Mock.Of<IAuditWriter>(), Mock.Of<IActivityWriter>(), uow.Object, clock.Object);
        var result = await handler.Handle(new RetryJobCommand(project.Id, job.Id, actorId, "corr"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("Queued", result.Value.Status);
        outbox.Verify(o => o.EnqueueAsync(WorkerQueueNames.RepositoryPipeline, It.IsAny<WorkerMessage>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RequeueDeadLetter_NonAdmin_ReturnsForbidden()
    {
        var auth = new Mock<IAuthorizationService>();
        auth.Setup(a => a.IsSystemAdminAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var handler = new RequeueDeadLetterCommandHandler(Mock.Of<IJobOperationsStore>(), auth.Object, Mock.Of<IOutboxWriter>(), Mock.Of<IAuditWriter>(), Mock.Of<IUnitOfWork>(), Mock.Of<IClock>());
        var result = await handler.Handle(new RequeueDeadLetterCommand(Guid.NewGuid(), Guid.NewGuid(), "Manual retry", "corr"), CancellationToken.None);

        Assert.True(result.IsError);
        Assert.Equal("SECURITY_FORBIDDEN", result.Error?.Code);
    }
}
