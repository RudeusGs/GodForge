using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Analysis.DTOs;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Worker.Handlers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GodForge.UnitTests.Worker.Handlers;

public sealed class ReportExportWorkerHandlerTests
{
    private readonly Mock<IJobRepository> _jobs = new();
    private readonly Mock<ICollaborationStore> _collab = new();
    private readonly Mock<IProjectIntelligenceStore> _intelligence = new();
    private readonly Mock<IProjectRepository> _projects = new();
    private readonly Mock<IOrganizationRepository> _orgs = new();
    private readonly Mock<IGitRepositoryRepository> _repos = new();
    private readonly Mock<IAiAnalysisRepository> _ai = new();
    private readonly Mock<IAuthorizationService> _auth = new();
    private readonly Mock<IObjectStorageService> _storage = new();
    private readonly Mock<IReportDocumentBuilder> _builder = new();
    private readonly Mock<IActivityWriter> _activity = new();
    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IOutboxWriter> _outbox = new();
    private readonly Mock<IClock> _clock = new();
    private readonly DateTimeOffset _now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    private ReportExportWorkerHandler CreateHandler()
    {
        _clock.Setup(c => c.UtcNow).Returns(_now);
        return new ReportExportWorkerHandler(
            _jobs.Object, _collab.Object, _intelligence.Object, _projects.Object, _orgs.Object,
            _repos.Object, _ai.Object, _auth.Object, _storage.Object, _builder.Object,
            _activity.Object, _uow.Object, _clock.Object, NullLogger<ReportExportWorkerHandler>.Instance, _outbox.Object);
    }

    [Fact]
    public async Task HandleAsync_WhenPermissionRevokedBeforeProcessing_FailsExportAndNeverPublishes()
    {
        var (job, export, msg) = SetupClaimedJob();
        _auth.Setup(a => a.HasPermissionAsync(msg.RequestedByUserId, msg.ProjectId, Permissions.ReportsExport, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var res = await CreateHandler().HandleAsync(msg, CancellationToken.None);

        Assert.Equal(JobExecutionDisposition.DeadLetter, res.Disposition);
        Assert.Equal(JobStatus.DeadLettered, job.Status);
        Assert.Equal("SECURITY_FORBIDDEN", job.ErrorCode);
        Assert.Equal(ProcessingStatus.Failed, export.Status);
        _storage.Verify(s => s.PutObjectAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleAsync_WhenPermissionRevokedMidFlightBeforePublish_FailsExportAndNeverPublishes()
    {
        var (job, export, msg) = SetupClaimedJob();
        SetupValidRenderInputs(msg);
        _auth.SetupSequence(a => a.HasPermissionAsync(msg.RequestedByUserId, msg.ProjectId, Permissions.ReportsExport, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true)
            .ReturnsAsync(false);

        var res = await CreateHandler().HandleAsync(msg, CancellationToken.None);

        Assert.Equal(JobExecutionDisposition.DeadLetter, res.Disposition);
        Assert.Equal(JobStatus.DeadLettered, job.Status);
        Assert.Equal("SECURITY_FORBIDDEN", job.ErrorCode);
        Assert.Equal(ProcessingStatus.Failed, export.Status);
        _storage.Verify(s => s.PutObjectAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleAsync_WhenCancelledMidFlightBeforePublish_CancelsJobAndNeverPublishes()
    {
        var (job, export, msg) = SetupClaimedJob();
        SetupValidRenderInputs(msg);
        _auth.Setup(a => a.HasPermissionAsync(msg.RequestedByUserId, msg.ProjectId, Permissions.ReportsExport, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _jobs.SetupSequence(j => j.IsCancellationRequestedAsync(job.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false)
            .ReturnsAsync(true);

        var res = await CreateHandler().HandleAsync(msg, CancellationToken.None);

        Assert.Equal(JobExecutionDisposition.Completed, res.Disposition);
        Assert.Equal(JobStatus.Cancelled, job.Status);
        Assert.Equal(ProcessingStatus.Failed, export.Status);
        _storage.Verify(s => s.PutObjectAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleAsync_WhenAnotherWorkerHoldsFreshLease_SchedulesRecoveryAndDoesNotPublish()
    {
        var job = CreateJob();
        job.MarkRunning(_now);
        var msg = new ReportExportJobMessage { JobId = job.Id, ProjectId = job.ProjectId, ReportExportId = Guid.NewGuid(), RequestedByUserId = Guid.NewGuid(), Format = "pdf" };
        _jobs.Setup(j => j.TryClaimAsync(job.Id, _now, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync((Job?)null);
        _jobs.Setup(j => j.GetByIdAsync(job.Id, It.IsAny<CancellationToken>())).ReturnsAsync(job);

        var res = await CreateHandler().HandleAsync(msg, CancellationToken.None);

        Assert.Equal(JobExecutionDisposition.Completed, res.Disposition);
        _outbox.Verify(o => o.EnqueueScheduledAsync(WorkerQueueNames.ReportExport, It.IsAny<ReportExportJobMessage>(), _now.AddMinutes(10), It.IsAny<CancellationToken>()), Times.Once);
        _storage.Verify(s => s.PutObjectAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleAsync_WhenDuplicateDeliveryAfterCompletion_AcknowledgesWithoutRebuilding()
    {
        var job = CreateJob();
        job.MarkRunning(_now);
        job.MarkCompleted("{}", _now);
        var msg = new ReportExportJobMessage { JobId = job.Id, ProjectId = job.ProjectId, ReportExportId = Guid.NewGuid(), RequestedByUserId = Guid.NewGuid(), Format = "pdf" };
        _jobs.Setup(j => j.TryClaimAsync(job.Id, _now, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync((Job?)null);
        _jobs.Setup(j => j.GetByIdAsync(job.Id, It.IsAny<CancellationToken>())).ReturnsAsync(job);

        var res = await CreateHandler().HandleAsync(msg, CancellationToken.None);

        Assert.Equal(JobExecutionDisposition.Completed, res.Disposition);
        _outbox.VerifyNoOtherCalls();
        _builder.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task HandleAsync_WhenTransientStorageErrorOccurs_SchedulesOutboxRetry()
    {
        var (job, _, msg) = SetupClaimedJob();
        SetupValidRenderInputs(msg);
        _auth.Setup(a => a.HasPermissionAsync(msg.RequestedByUserId, msg.ProjectId, Permissions.ReportsExport, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _jobs.Setup(j => j.GetByIdAsync(job.Id, It.IsAny<CancellationToken>())).ReturnsAsync(job);
        _storage.Setup(s => s.PutObjectAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("MinIO temporary disconnect"));

        var res = await CreateHandler().HandleAsync(msg, CancellationToken.None);

        Assert.Equal(JobExecutionDisposition.Completed, res.Disposition);
        Assert.Equal(JobStatus.Retrying, job.Status);
        _outbox.Verify(o => o.EnqueueScheduledAsync(WorkerQueueNames.ReportExport, It.IsAny<ReportExportJobMessage>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private (Job Job, ReportExport Export, ReportExportJobMessage Message) SetupClaimedJob()
    {
        var job = CreateJob();
        job.MarkRunning(_now);
        var actorId = Guid.NewGuid();
        var export = ReportExport.Create(
            job.ProjectId,
            "technical_report",
            _now,
            format: "pdf",
            baseCommitSha: null,
            headCommitSha: new string('a', 40),
            jobId: job.Id,
            requestedBy: actorId);
        var msg = new ReportExportJobMessage
        {
            JobId = job.Id,
            ProjectId = job.ProjectId,
            ReportExportId = export.Id,
            RequestedByUserId = actorId,
            Format = "pdf",
            HeadCommitSha = new string('a', 40),
            CorrelationId = "corr-rep"
        };
        _jobs.Setup(j => j.TryClaimAsync(job.Id, _now, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(job);
        _jobs.Setup(j => j.IsCancellationRequestedAsync(job.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        _collab.Setup(c => c.GetReportExportByIdAsync(job.ProjectId, export.Id, It.IsAny<CancellationToken>())).ReturnsAsync(export);
        return (job, export, msg);
    }

    private void SetupValidRenderInputs(ReportExportJobMessage msg)
    {
        var org = Organization.Create("Demo Studio", "demo-studio", msg.RequestedByUserId, _now);
        var proj = Project.Create(org.Id, "Emberfall", "emberfall", null, "4.3", ProjectVisibility.Private, msg.RequestedByUserId, _now);
        _projects.Setup(p => p.GetByIdAsync(msg.ProjectId, It.IsAny<CancellationToken>())).ReturnsAsync(proj);
        _orgs.Setup(o => o.GetByIdAsync(org.Id, It.IsAny<CancellationToken>())).ReturnsAsync(org);
        _intelligence.Setup(i => i.GetRevisionHealthAsync(msg.ProjectId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RevisionHealthDto(Guid.NewGuid(), msg.HeadCommitSha!, 98, 100, 100, 88, 100, 100, 1, 0, 1, 0, "1.0.0", "1.0.0", "current-default-v1", "incremental", _now, [], 3, 12, 120.5, null));
        _builder.Setup(b => b.BuildReport(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<RevisionHealthDto>(), It.IsAny<RevisionComparisonDto?>(), It.IsAny<DateTimeOffset>(), It.IsAny<AiAdvisoryResponseDto?>(), It.IsAny<string>(), It.IsAny<bool>()))
            .Returns((System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\nPage 1 of 1\n%%EOF"), "application/pdf", "pdf", "{}"));
    }

    private Job CreateJob() => Job.Create(Guid.NewGuid(), null, JobType.GenerateReport, WorkerQueueNames.ReportExport, 0, "{}", "rep-key", 3, Guid.NewGuid(), "corr-rep", _now, _now);
}
