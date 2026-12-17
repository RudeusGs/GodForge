using System.Text.Json;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Analysis.DTOs;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Application.Features.Jobs.Commands.RetryJob;
using GodForge.Application.Features.Settings;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Messaging;
using GodForge.Infrastructure.Persistence;
using GodForge.Infrastructure.Persistence.Repositories;
using GodForge.Worker.Handlers;
using GodForge.Worker.Handlers.Stages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GodForge.IntegrationTests.Persistence;

[Collection(PostgresPersistenceCollection.CollectionName)]
public sealed class JobRetryLifecyclePostgresTests(PostgresPersistenceFixture fixture)
{
    private readonly DateTimeOffset _baseTime = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ManualRetryAfterAttempt1_PreservesOriginalRequesterUniqueAttemptsAndPublishesOnce()
    {
        var (org, project, repo, requester, retrier) = await SeedProjectAsync("manual-retry");
        var sha1 = new string('a', 40);
        var sha2 = new string('b', 40);

        Guid jobId;
        await using (var seed = fixture.CreateContext())
        {
            var job = Job.Create(
                project.Id, repo.Id, JobType.AnalyzeProject, WorkerQueueNames.RepositoryPipeline,
                0, JsonSerializer.Serialize(new { branch = "main", analysisProfile = "health_overview", includeAi = false }),
                $"manual-retry-{Guid.NewGuid():N}", maxAttempts: 2, triggeredBy: requester.Id,
                correlationId: "corr-manual-1", availableAt: _baseTime, now: _baseTime);
            seed.Jobs.Add(job);
            await seed.SaveChangesAsync();
            jobId = job.Id;
        }

        // Attempt 1: non-retryable failure -> dead-lettered, attempt 1 finalized, repo not stuck Cloning.
        var clock = new MutableClock(_baseTime);
        var workspace1 = new Mock<IRepositoryWorkspaceService>();
        workspace1.Setup(w => w.SyncAsync(repo.Id, repo.RemoteUrl, "main", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Invalid git remote configuration."));

        await using (var ctx1 = fixture.CreateContext())
        {
            var handler1 = CreateAnalysisHandler(ctx1, clock, workspace1.Object, allowActor: true);
            var res1 = await handler1.HandleAsync(BuildAnalysisMessage(jobId, org.Id, project.Id, repo.Id), CancellationToken.None);
            Assert.Equal(JobExecutionDisposition.DeadLetter, res1.Disposition);
        }

        await using (var verify1 = fixture.CreateContext())
        {
            var j1 = await verify1.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.DeadLettered, j1.Status);
            Assert.Equal(1, j1.AttemptCount);
            Assert.Equal(requester.Id, j1.TriggeredBy);

            var r1 = await verify1.GitRepositories.AsNoTracking().SingleAsync(r => r.Id == repo.Id);
            Assert.NotEqual(GitRepositoryStatus.Cloning, r1.GitRepositoryStatus);

            var attempts1 = await verify1.JobAttempts.AsNoTracking().Where(a => a.JobId == jobId).ToListAsync();
            var a1 = Assert.Single(attempts1);
            Assert.Equal(1, a1.AttemptNumber);
            Assert.Equal(RunStatus.Failed, a1.Status);
            Assert.NotNull(a1.CompletedAt);
        }

        // Manual retry by distinct actor `retrier`
        clock.Advance(TimeSpan.FromMinutes(1));
        await using (var retryCtx = fixture.CreateContext())
        {
            var auth = new Mock<IAuthorizationService>();
            auth.Setup(a => a.HasPermissionAsync(retrier.Id, project.Id, Permissions.JobsRead, It.IsAny<CancellationToken>())).ReturnsAsync(true);
            auth.Setup(a => a.HasPermissionAsync(retrier.Id, project.Id, Permissions.AnalysisTrigger, It.IsAny<CancellationToken>())).ReturnsAsync(true);

            var retryHandler = new RetryJobCommandHandler(
                new JobRepository(retryCtx),
                new JobOperationsStore(retryCtx),
                new ProjectRepository(retryCtx),
                new CollaborationStore(retryCtx),
                auth.Object,
                new OutboxWriter(retryCtx, clock),
                Mock.Of<IAuditWriter>(),
                Mock.Of<IActivityWriter>(),
                new UnitOfWork(retryCtx),
                clock,
                new OrganizationRepository(retryCtx));

            var retryResult = await retryHandler.Handle(new RetryJobCommand(project.Id, jobId, retrier.Id, "corr-manual-retry"), CancellationToken.None);
            Assert.True(retryResult.IsSuccess);
        }

        await using (var verifyRetry = fixture.CreateContext())
        {
            var jr = await verifyRetry.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Queued, jr.Status);
            Assert.Equal(1, jr.AttemptCount); // Historical counter preserved!
            Assert.Equal(1, jr.CycleAttemptOffset); // Fresh cycle budget!
            Assert.Equal(requester.Id, jr.TriggeredBy); // Original requester preserved!
            Assert.Equal(retrier.Id, jr.RetriedBy); // Retry actor recorded distinctly!
        }

        // Attempt 2: succeeds with sha2 (different commit) -> AttemptNumber = 2, no ux_job_attempts_job_number collision.
        clock.Advance(TimeSpan.FromSeconds(10));
        var workspace2 = new Mock<IRepositoryWorkspaceService>();
        workspace2.Setup(w => w.SyncAsync(repo.Id, repo.RemoteUrl, "main", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkspaceSyncResult("unused-wt", sha2, "main", 512));

        await using (var ctx2 = fixture.CreateContext())
        {
            var handler2 = CreateAnalysisHandler(ctx2, clock, workspace2.Object, allowActor: true);
            var res2 = await handler2.HandleAsync(BuildAnalysisMessage(jobId, org.Id, project.Id, repo.Id), CancellationToken.None);
            Assert.Equal(JobExecutionDisposition.Completed, res2.Disposition);
        }

        await using (var verify2 = fixture.CreateContext())
        {
            var j2 = await verify2.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Completed, j2.Status);
            Assert.Equal(100, j2.Progress);
            Assert.Equal(2, j2.AttemptCount);
            Assert.Equal(requester.Id, j2.TriggeredBy);
            Assert.Equal(retrier.Id, j2.RetriedBy);

            var attempts = await verify2.JobAttempts.AsNoTracking()
                .Where(a => a.JobId == jobId)
                .OrderBy(a => a.AttemptNumber)
                .ToListAsync();
            Assert.Equal(2, attempts.Count);
            Assert.Equal(1, attempts[0].AttemptNumber);
            Assert.Equal(RunStatus.Failed, attempts[0].Status);
            Assert.NotNull(attempts[0].CompletedAt);
            Assert.Equal(2, attempts[1].AttemptNumber);
            Assert.Equal(RunStatus.Completed, attempts[1].Status);
            Assert.NotNull(attempts[1].CompletedAt);

            var runs = await verify2.AnalysisRuns.AsNoTracking().Where(r => r.JobId == jobId).ToListAsync();
            var completedRun = Assert.Single(runs);
            Assert.Equal(RunStatus.Completed, completedRun.Status);
            Assert.Equal(1, await verify2.HealthReports.AsNoTracking().CountAsync(h => h.JobId == jobId));
            Assert.Equal(sha2, (await verify2.RepositorySnapshots.AsNoTracking().SingleAsync(s => s.Id == completedRun.SnapshotId)).CommitHash);
        }
    }

    [Fact]
    public async Task AutoRetryAfter75PercentAndMovedHead_ResetsProgressAtomicallyPinsShaAndPublishesOnce()
    {
        var (org, project, repo, requester, _) = await SeedProjectAsync("auto-retry-75");
        var shaA = new string('1', 40);
        var shaB = new string('2', 40);

        Guid jobId;
        await using (var seed = fixture.CreateContext())
        {
            var job = Job.Create(
                project.Id, repo.Id, JobType.AnalyzeProject, WorkerQueueNames.RepositoryPipeline,
                0, JsonSerializer.Serialize(new { branch = "main", analysisProfile = "health_overview", includeAi = true }),
                $"auto75-{Guid.NewGuid():N}", maxAttempts: 3, triggeredBy: requester.Id,
                correlationId: "corr-auto-75", availableAt: _baseTime, now: _baseTime);
            seed.Jobs.Add(job);
            await seed.SaveChangesAsync();
            jobId = job.Id;
        }

        // Attempt 1: reaches 75% (resolves main -> shaA) and throws transient IOException in AI stage at 85%.
        var clock = new MutableClock(_baseTime);
        var workspace = new Mock<IRepositoryWorkspaceService>();
        workspace.Setup(w => w.SyncAsync(repo.Id, repo.RemoteUrl, "main", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkspaceSyncResult("wt-a", shaA, "main", 256));
        workspace.Setup(w => w.SyncRevisionAsync(repo.Id, repo.RemoteUrl, "main", shaA, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkspaceSyncResult("wt-a-pinned", shaA, "main", 256));

        var aiProviderFailOnce = new Mock<IAiAnalysisProvider>();
        aiProviderFailOnce.SetupGet(p => p.ProviderName).Returns("gemini");
        aiProviderFailOnce.SetupGet(p => p.ModelName).Returns("gemini-test");
        aiProviderFailOnce.Setup(p => p.AnalyzeAsync(It.IsAny<AiAnalysisRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Transient upstream AI timeout"));

        await using (var ctx1 = fixture.CreateContext())
        {
            var handler1 = CreateAnalysisHandler(ctx1, clock, workspace.Object, allowActor: true, aiProvider: aiProviderFailOnce.Object);
            var res1 = await handler1.HandleAsync(BuildAnalysisMessage(jobId, org.Id, project.Id, repo.Id, includeAi: true), CancellationToken.None);
            Assert.Equal(JobExecutionDisposition.Completed, res1.Disposition);
        }

        await using (var verify1 = fixture.CreateContext())
        {
            var j1 = await verify1.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Retrying, j1.Status);
            Assert.True(j1.Progress >= 75);
            Assert.Equal(shaA, j1.PinnedCommitSha);

            // Repository must NOT be left Cloning; no AnalysisRun left Running; no premature HealthReport published.
            var r1 = await verify1.GitRepositories.AsNoTracking().SingleAsync(r => r.Id == repo.Id);
            Assert.NotEqual(GitRepositoryStatus.Cloning, r1.GitRepositoryStatus);
            Assert.Empty(await verify1.AnalysisRuns.AsNoTracking().Where(r => r.JobId == jobId && r.Status == RunStatus.Running).ToListAsync());
            Assert.Equal(0, await verify1.HealthReports.AsNoTracking().CountAsync(h => h.JobId == jobId));

            var a1 = Assert.Single(await verify1.JobAttempts.AsNoTracking().Where(a => a.JobId == jobId).ToListAsync());
            Assert.Equal(RunStatus.Failed, a1.Status);
            Assert.Equal("JOB_TRANSIENT_FAILURE", a1.ErrorCode);
            Assert.NotNull(a1.CompletedAt);
        }

        // Branch HEAD moves to shaB before Attempt 2!
        workspace.Setup(w => w.SyncAsync(repo.Id, repo.RemoteUrl, "main", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkspaceSyncResult("wt-b", shaB, "main", 256));

        // Attempt 2 runs after backoff: TryClaimAsync resets Progress to 0 atomically, pins to shaA, and succeeds!
        clock.Advance(TimeSpan.FromMinutes(2));
        var aiProviderOk = new Mock<IAiAnalysisProvider>();
        aiProviderOk.SetupGet(p => p.ProviderName).Returns("gemini");
        aiProviderOk.SetupGet(p => p.ModelName).Returns("gemini-test");
        aiProviderOk.Setup(p => p.AnalyzeAsync(It.IsAny<AiAnalysisRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiAnalysisResult(true, true, "OK", [], 10, 10, null));

        await using (var ctx2 = fixture.CreateContext())
        {
            var handler2 = CreateAnalysisHandler(ctx2, clock, workspace.Object, allowActor: true, aiProvider: aiProviderOk.Object);
            var res2 = await handler2.HandleAsync(BuildAnalysisMessage(jobId, org.Id, project.Id, repo.Id, includeAi: true), CancellationToken.None);
            Assert.Equal(JobExecutionDisposition.Completed, res2.Disposition);
        }

        // Redelivery after completion must be a no-op with zero extra publications or attempts.
        await using (var ctxRedeliver = fixture.CreateContext())
        {
            var handlerRedeliver = CreateAnalysisHandler(ctxRedeliver, clock, workspace.Object, allowActor: true, aiProvider: aiProviderOk.Object);
            var resRedeliver = await handlerRedeliver.HandleAsync(BuildAnalysisMessage(jobId, org.Id, project.Id, repo.Id, includeAi: true), CancellationToken.None);
            Assert.Equal(JobExecutionDisposition.Completed, resRedeliver.Disposition);
        }

        await using (var verify2 = fixture.CreateContext())
        {
            var j2 = await verify2.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Completed, j2.Status);
            Assert.Equal(100, j2.Progress);
            Assert.Equal(2, j2.AttemptCount);

            var attempts = await verify2.JobAttempts.AsNoTracking().Where(a => a.JobId == jobId).OrderBy(a => a.AttemptNumber).ToListAsync();
            Assert.Equal(2, attempts.Count);
            Assert.All(attempts, a => Assert.NotNull(a.CompletedAt));
            Assert.Equal(RunStatus.Completed, attempts[1].Status);

            var run = Assert.Single(await verify2.AnalysisRuns.AsNoTracking().Where(r => r.JobId == jobId).ToListAsync());
            Assert.Equal(RunStatus.Completed, run.Status);
            var snap = await verify2.RepositorySnapshots.AsNoTracking().SingleAsync(s => s.Id == run.SnapshotId);
            Assert.Equal(shaA, snap.CommitHash); // Pinned to shaA despite main moving to shaB!
            Assert.Equal(1, await verify2.HealthReports.AsNoTracking().CountAsync(h => h.JobId == jobId));
        }

        workspace.Verify(w => w.SyncRevisionAsync(repo.Id, repo.RemoteUrl, "main", shaA, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReportExportAutoRetryAfter60Percent_ResetsProgressFinalizesAttemptsAndPublishesOnce()
    {
        var (org, project, repo, requester, _) = await SeedProjectAsync("report-retry-60");
        var sha = new string('c', 40);

        Guid jobId;
        Guid exportId;
        await using (var seed = fixture.CreateContext())
        {
            var job = Job.Create(
                project.Id, repo.Id, JobType.GenerateReport, WorkerQueueNames.ReportExport,
                0, JsonSerializer.Serialize(new { format = "pdf" }),
                $"rep60-{Guid.NewGuid():N}", maxAttempts: 3, triggeredBy: requester.Id,
                correlationId: "corr-rep-60", availableAt: _baseTime, now: _baseTime);
            var export = ReportExport.Create(project.Id, "technical_report", _baseTime, format: "pdf", jobId: job.Id);
            seed.Jobs.Add(job);
            seed.ReportExports.Add(export);
            await seed.SaveChangesAsync();
            jobId = job.Id;
            exportId = export.Id;
        }

        var msg = new ReportExportJobMessage
        {
            JobId = jobId,
            OrganizationId = org.Id,
            ProjectId = project.Id,
            ReportExportId = exportId,
            RequestedByUserId = requester.Id,
            Format = "pdf",
            HeadCommitSha = sha,
            CorrelationId = "corr-rep-60"
        };

        var clock = new MutableClock(_baseTime);
        var storageFailOnce = new Mock<IObjectStorageService>();
        storageFailOnce.Setup(s => s.PutObjectAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("MinIO transient failure after 60%"));

        await using (var ctx1 = fixture.CreateContext())
        {
            var handler1 = CreateReportHandler(ctx1, clock, storageFailOnce.Object, sha, allowExport: true);
            var res1 = await handler1.HandleAsync(msg, CancellationToken.None);
            Assert.Equal(JobExecutionDisposition.Completed, res1.Disposition);
        }

        await using (var verify1 = fixture.CreateContext())
        {
            var j1 = await verify1.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Retrying, j1.Status);
            Assert.Equal(60, j1.Progress);
            var a1 = Assert.Single(await verify1.JobAttempts.AsNoTracking().Where(a => a.JobId == jobId).ToListAsync());
            Assert.Equal(RunStatus.Failed, a1.Status);
            Assert.Equal("REPORT_STORAGE_TRANSIENT", a1.ErrorCode);
            Assert.NotNull(a1.CompletedAt);
        }

        // Attempt 2 succeeds after progress resets from 60 -> 0 -> 20 -> 60 -> 100
        clock.Advance(TimeSpan.FromMinutes(2));
        var storageOk = new Mock<IObjectStorageService>();
        storageOk.Setup(s => s.PutObjectAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string key, Stream _, string _, CancellationToken _) => new StoredObjectResult(key, "sha256-ok", 128));

        await using (var ctx2 = fixture.CreateContext())
        {
            var handler2 = CreateReportHandler(ctx2, clock, storageOk.Object, sha, allowExport: true);
            var res2 = await handler2.HandleAsync(msg, CancellationToken.None);
            Assert.Equal(JobExecutionDisposition.Completed, res2.Disposition);
        }

        await using (var verify2 = fixture.CreateContext())
        {
            var j2 = await verify2.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Completed, j2.Status);
            Assert.Equal(100, j2.Progress);
            Assert.Equal(2, j2.AttemptCount);

            var exp = await verify2.ReportExports.AsNoTracking().SingleAsync(e => e.Id == exportId);
            Assert.Equal(ProcessingStatus.Ready, exp.Status);
            Assert.NotNull(exp.ArtifactId);
            Assert.Equal(1, await verify2.Artifacts.AsNoTracking().CountAsync(a => a.ProjectId == project.Id));

            var attempts = await verify2.JobAttempts.AsNoTracking().Where(a => a.JobId == jobId).OrderBy(a => a.AttemptNumber).ToListAsync();
            Assert.Equal(2, attempts.Count);
            Assert.All(attempts, a => Assert.NotNull(a.CompletedAt));
            Assert.Equal(RunStatus.Completed, attempts[1].Status);
        }
    }

    [Fact]
    public async Task LateCancellationAndStagedRunCommitMismatch_NeverPublishCancelledOrCrossCommitRun()
    {
        var (org, project, repo, requester, retrier) = await SeedProjectAsync("late-cancel-moved-head");
        var shaA = new string('d', 40);
        var shaB = new string('e', 40);

        Guid jobId;
        await using (var seed = fixture.CreateContext())
        {
            var job = Job.Create(
                project.Id, repo.Id, JobType.AnalyzeProject, WorkerQueueNames.RepositoryPipeline,
                0, JsonSerializer.Serialize(new { branch = "main", analysisProfile = "health_overview", includeAi = true }),
                $"cancel-{Guid.NewGuid():N}", maxAttempts: 3, triggeredBy: requester.Id,
                correlationId: "corr-cancel", availableAt: _baseTime, now: _baseTime);
            seed.Jobs.Add(job);
            await seed.SaveChangesAsync();
            jobId = job.Id;
        }

        var clock = new MutableClock(_baseTime);
        var workspace = new Mock<IRepositoryWorkspaceService>();
        workspace.Setup(w => w.SyncAsync(repo.Id, repo.RemoteUrl, "main", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkspaceSyncResult("wt-a", shaA, "main", 256));

        // Simulate late cancellation arriving while AI stage is executing (at 85% before final publication)
        var aiProviderCancelsJob = new Mock<IAiAnalysisProvider>();
        aiProviderCancelsJob.SetupGet(p => p.ProviderName).Returns("gemini");
        aiProviderCancelsJob.SetupGet(p => p.ModelName).Returns("gemini-test");
        aiProviderCancelsJob.Setup(p => p.AnalyzeAsync(It.IsAny<AiAnalysisRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (AiAnalysisRequest _, CancellationToken _) =>
            {
                await using var cancelCtx = fixture.CreateContext();
                var j = await cancelCtx.Jobs.SingleAsync(x => x.Id == jobId);
                j.RequestCancellation(clock.UtcNow);
                await cancelCtx.SaveChangesAsync();
                return new AiAnalysisResult(true, true, "Should be discarded", [], 10, 10, null);
            });

        await using (var ctx1 = fixture.CreateContext())
        {
            var handler1 = CreateAnalysisHandler(ctx1, clock, workspace.Object, allowActor: true, aiProvider: aiProviderCancelsJob.Object);
            var res1 = await handler1.HandleAsync(BuildAnalysisMessage(jobId, org.Id, project.Id, repo.Id, includeAi: true), CancellationToken.None);
            Assert.Equal(JobExecutionDisposition.Completed, res1.Disposition);
        }

        await using (var verifyCancel = fixture.CreateContext())
        {
            var jc = await verifyCancel.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Cancelled, jc.Status);
            Assert.Equal(0, await verifyCancel.HealthReports.AsNoTracking().CountAsync(h => h.JobId == jobId));
            Assert.Empty(await verifyCancel.AnalysisRuns.AsNoTracking().Where(r => r.JobId == jobId && r.Status == RunStatus.Running).ToListAsync());
            var rc = await verifyCancel.GitRepositories.AsNoTracking().SingleAsync(r => r.Id == repo.Id);
            Assert.NotEqual(GitRepositoryStatus.Cloning, rc.GitRepositoryStatus);

            var a1 = Assert.Single(await verifyCancel.JobAttempts.AsNoTracking().Where(a => a.JobId == jobId).ToListAsync());
            Assert.Equal(RunStatus.Failed, a1.Status);
            Assert.Equal("JOB_CANCELLED", a1.ErrorCode);
            Assert.NotNull(a1.CompletedAt);
        }

        // Now insert a pre-existing stale AnalysisRun for shaA bound to jobId, manually retry after HEAD moves to shaB,
        // and verify PersistenceStage NEVER reuses shaA's AnalysisRun for shaB!
        await using (var seedStale = fixture.CreateContext())
        {
            var snapA = RepositorySnapshot.Create(repo.Id, shaA, "main", clock.UtcNow);
            seedStale.RepositorySnapshots.Add(snapA);
            var staleRun = AnalysisRun.Create(project.Id, repo.Id, snapA.Id, null, jobId, clock.UtcNow);
            seedStale.AnalysisRuns.Add(staleRun);
            var job = await seedStale.Jobs.SingleAsync(j => j.Id == jobId);
            job.Retry(clock.UtcNow.AddSeconds(5), retrier.Id);
            await seedStale.SaveChangesAsync();
        }

        clock.Advance(TimeSpan.FromSeconds(10));
        workspace.Setup(w => w.SyncAsync(repo.Id, repo.RemoteUrl, "main", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkspaceSyncResult("wt-b", shaB, "main", 256));

        await using (var ctx2 = fixture.CreateContext())
        {
            var handler2 = CreateAnalysisHandler(ctx2, clock, workspace.Object, allowActor: true);
            var res2 = await handler2.HandleAsync(BuildAnalysisMessage(jobId, org.Id, project.Id, repo.Id), CancellationToken.None);
            Assert.Equal(JobExecutionDisposition.Completed, res2.Disposition);
        }

        await using (var verifyB = fixture.CreateContext())
        {
            var jb = await verifyB.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            Assert.Equal(JobStatus.Completed, jb.Status);

            var activeRun = Assert.Single(await verifyB.AnalysisRuns.AsNoTracking().Where(r => r.JobId == jobId).ToListAsync());
            Assert.Equal(RunStatus.Completed, activeRun.Status);
            var snap = await verifyB.RepositorySnapshots.AsNoTracking().SingleAsync(s => s.Id == activeRun.SnapshotId);
            Assert.Equal(shaB, snap.CommitHash);

            // Old shaA run was finalized Failed and detached from JobId (no Running runs remain!)
            Assert.Empty(await verifyB.AnalysisRuns.AsNoTracking().Where(r => r.ProjectId == project.Id && r.Status == RunStatus.Running).ToListAsync());
            Assert.Equal(1, await verifyB.HealthReports.AsNoTracking().CountAsync(h => h.JobId == jobId));
        }
    }

    [Fact]
    public async Task StaleClaimReclaim_FinalizesAbandonedAttemptAndCompletesOnNewAttempt()
    {
        var (org, project, repo, requester, _) = await SeedProjectAsync("stale-claim");
        var sha = new string('f', 40);

        Guid jobId;
        await using (var seed = fixture.CreateContext())
        {
            var job = Job.Create(
                project.Id, repo.Id, JobType.AnalyzeProject, WorkerQueueNames.RepositoryPipeline,
                0, JsonSerializer.Serialize(new { branch = "main" }),
                $"stale-{Guid.NewGuid():N}", maxAttempts: 3, triggeredBy: requester.Id,
                correlationId: "corr-stale", availableAt: _baseTime, now: _baseTime);
            job.MarkRunning(_baseTime);
            job.UpdateProgress(55, _baseTime);
            seed.Jobs.Add(job);
            seed.JobAttempts.Add(JobAttempt.Create(job.Id, 1, "GodForge.Worker", "crashed-worker", _baseTime));
            await seed.SaveChangesAsync();
            jobId = job.Id;
        }

        // 40 minutes later (> 30m ClaimStaleAfter), Worker 2 reclaims the job.
        var clock = new MutableClock(_baseTime.AddMinutes(40));
        var workspace = new Mock<IRepositoryWorkspaceService>();
        workspace.Setup(w => w.SyncAsync(repo.Id, repo.RemoteUrl, "main", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WorkspaceSyncResult("wt-reclaim", sha, "main", 256));

        await using (var ctx = fixture.CreateContext())
        {
            var handler = CreateAnalysisHandler(ctx, clock, workspace.Object, allowActor: true);
            var res = await handler.HandleAsync(BuildAnalysisMessage(jobId, org.Id, project.Id, repo.Id), CancellationToken.None);
            Assert.Equal(JobExecutionDisposition.Completed, res.Disposition);
        }

        await using (var verify = fixture.CreateContext())
        {
            var attempts = await verify.JobAttempts.AsNoTracking().Where(a => a.JobId == jobId).OrderBy(a => a.AttemptNumber).ToListAsync();
            Assert.Equal(2, attempts.Count);
            Assert.Equal(RunStatus.Failed, attempts[0].Status);
            Assert.Equal("STALE_CLAIM_RECLAIMED", attempts[0].ErrorCode);
            Assert.NotNull(attempts[0].CompletedAt);
            Assert.Equal(RunStatus.Completed, attempts[1].Status);
            Assert.NotNull(attempts[1].CompletedAt);
        }
    }

    private RepositoryAnalysisPipelineHandler CreateAnalysisHandler(
        GodForgeDbContext ctx,
        IClock clock,
        IRepositoryWorkspaceService workspace,
        bool allowActor,
        IAiAnalysisProvider? aiProvider = null)
    {
        var detAnalyzer = new Mock<IDeterministicProjectAnalyzer>();
        detAnalyzer.Setup(a => a.AnalyzeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DeterministicProjectSummary(true, 3, 1, 0, 1, 3, 256, []));
        var ctxBuilder = new Mock<IRepositoryContextBuilder>();
        ctxBuilder.Setup(b => b.BuildAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RepositoryContextArtifact("ctx", "hash-1", 3, 0, false, ["project.godot"], []));
        var graphBuilder = new Mock<IDependencyGraphBuilder>();
        graphBuilder.Setup(g => g.BuildAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid pid, Guid rid, Guid sid, Guid aid, string _, CancellationToken _) =>
                (DependencyGraphSnapshot.Create(pid, rid, sid, aid, "graph-hash-1", 0, 0, 0, clock.UtcNow),
                 Array.Empty<DependencyGraphNode>(),
                 Array.Empty<DependencyGraphEdge>()));

        var uow = new UnitOfWork(ctx);
        var runs = new AnalysisRunRepository(ctx);
        var detStage = new RepositoryDeterministicAnalysisStage(workspace, detAnalyzer.Object, ctxBuilder.Object);
        var persistenceStage = new RepositoryAnalysisPersistenceStage(
            new RepositorySnapshotRepository(ctx),
            new HealthReportRepository(ctx),
            new DependencyGraphSnapshotRepository(ctx),
            runs,
            graphBuilder.Object,
            clock,
            unitOfWork: uow);

        var provider = aiProvider ?? CreateDisabledAiProvider();
        var aiPolicy = new Mock<IAiExecutionPolicy>();
        aiPolicy.Setup(p => p.IsAllowedAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var aiStage = new RepositoryAiAnalysisStage(new AiAnalysisRepository(ctx), provider, clock, aiPolicy.Object);

        var auth = new Mock<IAuthorizationService>();
        auth.Setup(a => a.HasPermissionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), Permissions.AnalysisTrigger, It.IsAny<CancellationToken>()))
            .ReturnsAsync(allowActor);

        var services = new ServiceCollection();
        services.AddScoped<IJobRepository>(_ => new JobRepository(fixture.CreateContext()));
        var sp = services.BuildServiceProvider();

        return new RepositoryAnalysisPipelineHandler(
            new JobRepository(ctx),
            new GitRepositoryRepository(ctx),
            new OutboxWriter(ctx, clock),
            detStage,
            persistenceStage,
            aiStage,
            uow,
            sp.GetRequiredService<IServiceScopeFactory>(),
            clock,
            NullLogger<RepositoryAnalysisPipelineHandler>.Instance,
            new JobOperationsStore(ctx),
            realtime: null,
            authorization: auth.Object,
            projects: new ProjectRepository(ctx),
            organizations: new OrganizationRepository(ctx),
            analysisRuns: runs);
    }

    private ReportExportWorkerHandler CreateReportHandler(
        GodForgeDbContext ctx,
        IClock clock,
        IObjectStorageService storage,
        string sha,
        bool allowExport)
    {
        var intel = new Mock<IProjectIntelligenceStore>();
        intel.Setup(i => i.GetRevisionHealthAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RevisionHealthDto(
                Guid.NewGuid(), sha, 90, 90, 90, 90, 90, 90,
                0, 0, 0, 0, "2.0.0", "2.0.0", "current-default-v1", "full", clock.UtcNow, []));
        var builder = new Mock<IReportDocumentBuilder>();
        builder.Setup(b => b.BuildReport(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(),
                It.IsAny<RevisionHealthDto>(), It.IsAny<RevisionComparisonDto?>(), It.IsAny<DateTimeOffset>(),
                It.IsAny<AiAdvisoryResponseDto?>(), It.IsAny<string>(), It.IsAny<bool>()))
            .Returns(("%PDF-1.4\n"u8.ToArray(), "application/pdf", "pdf", "{}"));
        var auth = new Mock<IAuthorizationService>();
        auth.Setup(a => a.HasPermissionAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), Permissions.ReportsExport, It.IsAny<CancellationToken>()))
            .ReturnsAsync(allowExport);

        return new ReportExportWorkerHandler(
            new JobRepository(ctx),
            new CollaborationStore(ctx),
            intel.Object,
            new ProjectRepository(ctx),
            new OrganizationRepository(ctx),
            new GitRepositoryRepository(ctx),
            new AiAnalysisRepository(ctx),
            auth.Object,
            storage,
            builder.Object,
            Mock.Of<IActivityWriter>(),
            new UnitOfWork(ctx),
            clock,
            NullLogger<ReportExportWorkerHandler>.Instance,
            new OutboxWriter(ctx, clock),
            new JobOperationsStore(ctx));
    }

    private static IAiAnalysisProvider CreateDisabledAiProvider()
    {
        var mock = new Mock<IAiAnalysisProvider>();
        mock.SetupGet(p => p.ProviderName).Returns("gemini");
        mock.SetupGet(p => p.ModelName).Returns("gemini-disabled");
        mock.Setup(p => p.AnalyzeAsync(It.IsAny<AiAnalysisRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiAnalysisResult(false, false, null, [], null, null, null));
        return mock.Object;
    }

    private static RepositoryAnalysisJobMessage BuildAnalysisMessage(
        Guid jobId, Guid orgId, Guid projectId, Guid repoId, bool includeAi = false)
        => new()
        {
            JobId = jobId,
            OrganizationId = orgId,
            ProjectId = projectId,
            RepositoryId = repoId,
            CorrelationId = "corr-test",
            Branch = "main",
            AnalysisProfile = "health_overview",
            IncludeAi = includeAi
        };

    private async Task<(Organization Org, Project Project, GitRepository Repo, User Requester, User Retrier)> SeedProjectAsync(string slugSuffix)
    {
        await using var ctx = fixture.CreateContext();
        var suffix = $"{slugSuffix}-{Guid.NewGuid():N}"[..Math.Min(32, slugSuffix.Length + 10)];
        var requester = User.Create($"req-{suffix}@example.com", "Requester", "hash", _baseTime);
        var retrier = User.Create($"ret-{suffix}@example.com", "Retrier", "hash", _baseTime);
        var org = Organization.Create($"Org {suffix}", $"org-{suffix}", requester.Id, _baseTime);
        var project = Project.Create(org.Id, $"Proj {suffix}", $"proj-{suffix}", null, "4.3", ProjectVisibility.Private, requester.Id, _baseTime);
        var repo = GitRepository.CreateLinked(project.Id, "https://github.com/example/game.git", GitProvider.GitHub, "main", null, false, _baseTime);
        ctx.AddRange(requester, retrier, org, project, repo);
        await ctx.SaveChangesAsync();
        return (org, project, repo, requester, retrier);
    }

    private sealed class MutableClock(DateTimeOffset initial) : IClock
    {
        public DateTimeOffset UtcNow { get; private set; } = initial;
        public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);
    }
}
