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
using GodForge.Application.Features.Repositories.Commands.TriggerRepositoryAnalysis;
using GodForge.Application.Features.Settings;
using GodForge.Domain.Common;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Worker.Handlers;
using GodForge.Worker.Handlers.Stages;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace GodForge.UnitTests.Worker.Handlers;

public sealed class LanguageAwarePipelineTests
{
    private readonly DateTimeOffset _now = new(2026, 11, 27, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task TriggerRepositoryAnalysis_PropagatesValidatedLocaleIntoJobPayloadAndWorkerMessage()
    {
        var projectId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var repo = GitRepository.CreateLinked(projectId, "https://example.test/game.git", GitProvider.Generic, "main", null, false, _now);

        var repos = new Mock<IGitRepositoryRepository>();
        repos.Setup(r => r.GetByProjectIdAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(repo);

        Job? persistedJob = null;
        var jobs = new Mock<IJobRepository>();
        jobs.Setup(j => j.AddAsync(It.IsAny<Job>(), It.IsAny<CancellationToken>()))
            .Callback<Job, CancellationToken>((j, _) => persistedJob = j)
            .Returns(Task.CompletedTask);

        WorkerMessage? enqueued = null;
        var outbox = new Mock<IOutboxWriter>();
        outbox.Setup(o => o.EnqueueAsync(It.IsAny<string>(), It.IsAny<WorkerMessage>(), It.IsAny<CancellationToken>()))
            .Callback<string, WorkerMessage, CancellationToken>((_, msg, _) => enqueued = msg)
            .Returns(Task.CompletedTask);

        var auth = new Mock<IAuthorizationService>();
        auth.Setup(a => a.HasPermissionAsync(actorId, projectId, Permissions.AnalysisTrigger, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var policy = new Mock<IAiExecutionPolicy>();
        policy.Setup(p => p.IsAllowedAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var clock = new Mock<IClock>();
        clock.Setup(c => c.UtcNow).Returns(_now);

        var handler = new TriggerRepositoryAnalysisCommandHandler(
            repos.Object, jobs.Object, auth.Object, outbox.Object, Mock.Of<IUnitOfWork>(), clock.Object, policy.Object);

        var res = await handler.Handle(
            new TriggerRepositoryAnalysisCommand(projectId, "main", "health_overview", true, actorId, "corr-vi", "vi-VN"),
            CancellationToken.None);

        Assert.True(res.IsSuccess);
        Assert.NotNull(persistedJob);
        Assert.Contains("\"outputLocale\":\"vi-VN\"", persistedJob!.Payload);
        var msg = Assert.IsType<RepositoryAnalysisJobMessage>(enqueued);
        Assert.Equal("vi-VN", msg.OutputLocale);
    }

    [Fact]
    public async Task TriggerRepositoryAnalysis_UnsupportedLocale_ReturnsValidationErrorWithoutCreatingJob()
    {
        var projectId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var auth = new Mock<IAuthorizationService>();
        auth.Setup(a => a.HasPermissionAsync(actorId, projectId, Permissions.AnalysisTrigger, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var jobs = new Mock<IJobRepository>();

        var handler = new TriggerRepositoryAnalysisCommandHandler(
            Mock.Of<IGitRepositoryRepository>(), jobs.Object, auth.Object, Mock.Of<IOutboxWriter>(), Mock.Of<IUnitOfWork>(), Mock.Of<IClock>(), Mock.Of<IAiExecutionPolicy>());

        var res = await handler.Handle(
            new TriggerRepositoryAnalysisCommand(projectId, "main", "health_overview", true, actorId, "corr-bad", "ja-JP"),
            CancellationToken.None);

        Assert.False(res.IsSuccess);
        Assert.Equal("UNSUPPORTED_OUTPUT_LOCALE", res.Error?.Code);
        jobs.Verify(j => j.AddAsync(It.IsAny<Job>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RetryJob_PreservesOriginalOutputLocaleForBothAnalyzeAndReportJobs()
    {
        var orgId = Guid.NewGuid();
        var project = Project.Create(orgId, "Emberfall", "emberfall", null, "4.3", ProjectVisibility.Private, Guid.NewGuid(), _now);
        var actorId = Guid.NewGuid();

        var analyzeJob = Job.Create(project.Id, Guid.NewGuid(), JobType.AnalyzeProject, WorkerQueueNames.RepositoryPipeline, 0,
            JsonSerializer.Serialize(new { branch = "main", analysisProfile = "health_overview", includeAi = true, outputLocale = "vi-VN" }),
            "k-ai", 3, actorId, "c1", _now, _now);
        analyzeJob.MarkDeadLettered("ERR", "failed", _now);

        var reportId = Guid.NewGuid();
        var reportJob = Job.Create(project.Id, null, JobType.GenerateReport, WorkerQueueNames.ReportExport, 1,
            JsonSerializer.Serialize(new { reportExportId = reportId, format = "pdf", headCommitSha = new string('a', 40), outputLocale = "vi-VN", includeAiAdvisory = false }),
            "k-rep", 3, actorId, "c2", _now, _now);
        reportJob.MarkDeadLettered("ERR", "failed", _now);

        var jobs = new Mock<IJobRepository>();
        jobs.Setup(j => j.GetByIdAsync(analyzeJob.Id, It.IsAny<CancellationToken>())).ReturnsAsync(analyzeJob);
        jobs.Setup(j => j.GetByIdAsync(reportJob.Id, It.IsAny<CancellationToken>())).ReturnsAsync(reportJob);

        var projects = new Mock<IProjectRepository>();
        projects.Setup(p => p.GetByIdAsync(project.Id, It.IsAny<CancellationToken>())).ReturnsAsync(project);

        var auth = new Mock<IAuthorizationService>();
        auth.Setup(a => a.HasPermissionAsync(actorId, project.Id, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var enqueued = new List<WorkerMessage>();
        var outbox = new Mock<IOutboxWriter>();
        outbox.Setup(o => o.EnqueueAsync(It.IsAny<string>(), It.IsAny<WorkerMessage>(), It.IsAny<CancellationToken>()))
            .Callback<string, WorkerMessage, CancellationToken>((_, m, _) => enqueued.Add(m))
            .Returns(Task.CompletedTask);

        var clock = new Mock<IClock>();
        clock.Setup(c => c.UtcNow).Returns(_now);

        var handler = new RetryJobCommandHandler(
            jobs.Object, Mock.Of<IJobOperationsStore>(), projects.Object, Mock.Of<ICollaborationStore>(),
            auth.Object, outbox.Object, Mock.Of<IAuditWriter>(), Mock.Of<IActivityWriter>(), Mock.Of<IUnitOfWork>(), clock.Object);

        var res1 = await handler.Handle(new RetryJobCommand(project.Id, analyzeJob.Id, actorId, "c-retry-1"), CancellationToken.None);
        var res2 = await handler.Handle(new RetryJobCommand(project.Id, reportJob.Id, actorId, "c-retry-2"), CancellationToken.None);

        Assert.True(res1.IsSuccess);
        Assert.True(res2.IsSuccess);
        var retriedAnalyze = Assert.IsType<RepositoryAnalysisJobMessage>(enqueued[0]);
        Assert.Equal("vi-VN", retriedAnalyze.OutputLocale);
        var retriedReport = Assert.IsType<ReportExportJobMessage>(enqueued[1]);
        Assert.Equal("vi-VN", retriedReport.OutputLocale);
        Assert.False(retriedReport.IncludeAiAdvisory);
    }

    [Fact]
    public async Task RepositoryAiAnalysisStage_CachesAndPersistsSeparatelyPerOutputLocale()
    {
        var git = GitRepository.CreateLinked(Guid.NewGuid(), "https://example.test/game.git", GitProvider.Generic, "main", null, false, _now);
        var sha = new string('d', 40);
        var persistedRuns = new List<AiAnalysisRun>();

        var aiRepo = new Mock<IAiAnalysisRepository>();
        aiRepo.Setup(r => r.GetCompletedAsync(
                git.Id, sha, "health_overview", "gemini", "gemini-3.8-flash", RepositoryAiAnalysisStage.PromptVersion,
                It.IsAny<string>(), "ctx-hash", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, string _, string _, string _, string _, string _, string locale, string _, CancellationToken _) =>
                persistedRuns.FirstOrDefault(x => x.OutputLocale == locale && x.Status == RunStatus.Completed));
        aiRepo.Setup(r => r.AddRunAsync(It.IsAny<AiAnalysisRun>(), It.IsAny<CancellationToken>()))
            .Callback<AiAnalysisRun, CancellationToken>((run, _) => persistedRuns.Add(run))
            .Returns(Task.CompletedTask);

        var provider = new Mock<IAiAnalysisProvider>();
        provider.SetupGet(p => p.ProviderName).Returns("gemini");
        provider.SetupGet(p => p.ModelName).Returns("gemini-3.8-flash");
        provider.Setup(p => p.AnalyzeAsync(It.IsAny<AiAnalysisRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AiAnalysisRequest req, CancellationToken _) => new AiAnalysisResult(
                true, true,
                req.OutputLocale == "vi-VN" ? "Tóm tắt tiếng Việt" : "English summary",
                [], 100, 50, null, req.OutputLocale));

        var policy = new Mock<IAiExecutionPolicy>();
        policy.Setup(p => p.IsAllowedAsync(git.ProjectId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var clock = new Mock<IClock>();
        clock.Setup(c => c.UtcNow).Returns(_now);

        var stage = new RepositoryAiAnalysisStage(aiRepo.Object, provider.Object, clock.Object, policy.Object);
        var det = new RepositoryDeterministicStageResult(
            new WorkspaceSyncResult("unused", sha, "main", 100),
            new DeterministicProjectSummary(true, 1, 1, 0, 0, 1, 100, []),
            new RepositoryContextArtifact("ctx", "ctx-hash", 1, 0, false, ["project.godot"], []));

        var en1 = await stage.StageAsync(new RepositoryAnalysisJobMessage { ProjectId = git.ProjectId, IncludeAi = true, OutputLocale = "en-US" }, git, det, CancellationToken.None);
        var vi1 = await stage.StageAsync(new RepositoryAnalysisJobMessage { ProjectId = git.ProjectId, IncludeAi = true, OutputLocale = "vi-VN" }, git, det, CancellationToken.None);
        var vi2 = await stage.StageAsync(new RepositoryAnalysisJobMessage { ProjectId = git.ProjectId, IncludeAi = true, OutputLocale = "vi-VN" }, git, det, CancellationToken.None);

        Assert.Equal(AiStageStatus.Completed, en1.Status);
        Assert.Equal(AiStageStatus.Completed, vi1.Status);
        Assert.Equal(AiStageStatus.Cached, vi2.Status);
        Assert.Equal(2, persistedRuns.Count);
        Assert.Contains(persistedRuns, r => r.OutputLocale == "en-US" && r.Summary == "English summary");
        Assert.Contains(persistedRuns, r => r.OutputLocale == "vi-VN" && r.Summary == "Tóm tắt tiếng Việt");
        provider.Verify(p => p.AnalyzeAsync(It.IsAny<AiAnalysisRequest>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ReportExportWorker_DoesNotMixEnglishAdvisoryIntoVietnameseReport()
    {
        var projectId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var sha = new string('e', 40);
        var job = Job.Create(projectId, null, JobType.GenerateReport, WorkerQueueNames.ReportExport, 0, "{}", "rep-vi", 3, actorId, "corr", _now, _now);
        job.MarkRunning(_now);
        var export = ReportExport.Create(projectId, "project_health", _now, "pdf", null, sha, job.Id, actorId, null, OutputLocales.Vietnamese, includeAiAdvisory: true);

        var jobs = new Mock<IJobRepository>();
        jobs.Setup(j => j.TryClaimAsync(job.Id, _now, It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(job);
        jobs.Setup(j => j.IsCancellationRequestedAsync(job.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var collab = new Mock<ICollaborationStore>();
        collab.Setup(c => c.GetReportExportByIdAsync(projectId, export.Id, It.IsAny<CancellationToken>())).ReturnsAsync(export);

        var org = Organization.Create("Studio", "studio", actorId, _now);
        var project = Project.Create(org.Id, "Emberfall", "emberfall", null, "4.3", ProjectVisibility.Private, actorId, _now);
        var projects = new Mock<IProjectRepository>();
        projects.Setup(p => p.GetByIdAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(project);
        var orgs = new Mock<IOrganizationRepository>();
        orgs.Setup(o => o.GetByIdAsync(org.Id, It.IsAny<CancellationToken>())).ReturnsAsync(org);

        var intelligence = new Mock<IProjectIntelligenceStore>();
        intelligence.Setup(i => i.GetRevisionHealthAsync(projectId, sha, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RevisionHealthDto(Guid.NewGuid(), sha, 98, 100, 100, 90, 100, 100, 0, 0, 0, 0, "1.0.0", "1.0.0", "current-default-v1", "full", _now, []));

        // No Vietnamese advisory exists for this commit; only English would exist.
        var aiRepo = new Mock<IAiAnalysisRepository>();
        aiRepo.Setup(a => a.GetLatestCompletedByCommitAndLocaleAsync(projectId, sha, OutputLocales.Vietnamese, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AiAnalysisRun?)null);

        var auth = new Mock<IAuthorizationService>();
        auth.Setup(a => a.HasPermissionAsync(actorId, projectId, Permissions.ReportsExport, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var storage = new Mock<IObjectStorageService>();
        storage.Setup(s => s.PutObjectAsync(It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoredObjectResult("key", "sha256", 120));

        AiAdvisoryResponseDto? passedAi = null;
        string? passedLocale = null;
        bool passedMissing = false;
        var builder = new Mock<IReportDocumentBuilder>();
        builder.Setup(b => b.BuildReport(
                "pdf", org.Name, project.Name, It.IsAny<string?>(), It.IsAny<RevisionHealthDto>(), null, _now,
                It.IsAny<AiAdvisoryResponseDto?>(), It.IsAny<string>(), It.IsAny<bool>()))
            .Callback<string, string, string, string?, RevisionHealthDto?, RevisionComparisonDto?, DateTimeOffset, AiAdvisoryResponseDto?, string, bool>(
                (_, _, _, _, _, _, _, ai, loc, missing) =>
                {
                    passedAi = ai;
                    passedLocale = loc;
                    passedMissing = missing;
                })
            .Returns((System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"), "application/pdf", "pdf", "{}"));

        var clock = new Mock<IClock>();
        clock.Setup(c => c.UtcNow).Returns(_now);

        var handler = new ReportExportWorkerHandler(
            jobs.Object, collab.Object, intelligence.Object, projects.Object, orgs.Object,
            Mock.Of<IGitRepositoryRepository>(), aiRepo.Object, auth.Object, storage.Object,
            builder.Object, Mock.Of<IActivityWriter>(), Mock.Of<IUnitOfWork>(), clock.Object,
            NullLogger<ReportExportWorkerHandler>.Instance);

        var result = await handler.HandleAsync(new ReportExportJobMessage
        {
            JobId = job.Id,
            ProjectId = projectId,
            ReportExportId = export.Id,
            RequestedByUserId = actorId,
            Format = "pdf",
            HeadCommitSha = sha,
            OutputLocale = OutputLocales.Vietnamese,
            IncludeAiAdvisory = true,
            CorrelationId = "corr"
        }, CancellationToken.None);

        Assert.Equal(JobExecutionDisposition.Completed, result.Disposition);
        Assert.Null(passedAi);
        Assert.Equal(OutputLocales.Vietnamese, passedLocale);
        Assert.True(passedMissing);
    }
}
