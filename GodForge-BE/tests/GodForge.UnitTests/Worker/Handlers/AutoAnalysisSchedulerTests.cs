using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Messages;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Worker.Handlers;
using Moq;

namespace GodForge.UnitTests.Worker.Handlers;

/// <summary>
/// Covers the zero-friction workflow: a push schedules exactly one analysis
/// of the pushed commit, and the schedule is idempotent per commit.
/// </summary>
public sealed class AutoAnalysisSchedulerTests
{
    private readonly Mock<IJobRepository> _jobs = new();
    private readonly Mock<IOutboxWriter> _outbox = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<IClock> _clock = new();

    private readonly DateTimeOffset _now = new(2026, 11, 29, 7, 0, 0, TimeSpan.Zero);
    private const string CommitSha = "0123456789abcdef0123456789abcdef01234567";

    public AutoAnalysisSchedulerTests() => _clock.Setup(c => c.UtcNow).Returns(_now);

    private AutoAnalysisScheduler CreateScheduler() => new(_jobs.Object, _outbox.Object, _unitOfWork.Object, _clock.Object);

    private static GitRepository CreateRepository(bool autoAnalyze = true, string defaultBranch = "main")
        => GitRepository.CreateLinked(
            Guid.NewGuid(),
            "https://example.test/team/game.git",
            GitProvider.Forgejo,
            defaultBranch,
            null,
            autoAnalyze,
            _nowStatic);

    private static readonly DateTimeOffset _nowStatic = new(2026, 11, 29, 7, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ScheduleAsync_AutoAnalyzeEnabled_CreatesOneAnalysisJobForTheCommit()
    {
        var repository = CreateRepository();
        var added = new List<Job>();
        _jobs.Setup(j => j.GetByIdempotencyKeyAsync(It.IsAny<Guid>(), JobType.AnalyzeProject, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Job?)null);
        _jobs.Setup(j => j.AddAsync(It.IsAny<Job>(), It.IsAny<CancellationToken>()))
            .Callback<Job, CancellationToken>((job, _) => added.Add(job));

        var jobId = await CreateScheduler().ScheduleAsync(repository, "main", CommitSha, "corr-1");

        Assert.NotNull(jobId);
        var job = Assert.Single(added);
        Assert.Equal(JobType.AnalyzeProject, job.Type);
        Assert.Equal(repository.Id, job.RepositoryId);
        Assert.Equal(repository.ProjectId, job.ProjectId);

        _outbox.Verify(o => o.EnqueueAsync(
            It.IsAny<string>(),
            It.Is<RepositoryAnalysisJobMessage>(m => m.JobId == job.Id && m.Branch == "main" && m.TargetCommitSha == CommitSha),
            It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task ScheduleAsync_AutoAnalyzeDisabled_DoesNotScheduleAnything()
    {
        var repository = CreateRepository(autoAnalyze: false);

        var jobId = await CreateScheduler().ScheduleAsync(repository, "main", CommitSha, "corr-1");

        Assert.Null(jobId);
        _jobs.Verify(j => j.AddAsync(It.IsAny<Job>(), It.IsAny<CancellationToken>()), Times.Never());
        _outbox.Verify(o => o.EnqueueAsync(It.IsAny<string>(), It.IsAny<WorkerMessage>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task ScheduleAsync_NonDefaultBranch_DoesNotScheduleAnything()
    {
        var repository = CreateRepository(defaultBranch: "main");

        var jobId = await CreateScheduler().ScheduleAsync(repository, "feature/thing", CommitSha, "corr-1");

        Assert.Null(jobId);
        _jobs.Verify(j => j.AddAsync(It.IsAny<Job>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task ScheduleAsync_SameCommitTwice_ReusesTheExistingJob()
    {
        var repository = CreateRepository();
        var existing = Job.Create(
            repository.ProjectId, repository.Id, JobType.AnalyzeProject,
            "repository.pipeline", 0, "{}", $"auto:{repository.Id:N}:{CommitSha}", 3, null, "corr-1", _now, _now);

        _jobs.Setup(j => j.GetByIdempotencyKeyAsync(It.IsAny<Guid>(), JobType.AnalyzeProject, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);

        var jobId = await CreateScheduler().ScheduleAsync(repository, "main", CommitSha, "corr-1");

        Assert.Equal(existing.Id, jobId);
        _jobs.Verify(j => j.AddAsync(It.IsAny<Job>(), It.IsAny<CancellationToken>()), Times.Never());
        _outbox.Verify(o => o.EnqueueAsync(It.IsAny<string>(), It.IsAny<WorkerMessage>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task ScheduleAsync_DifferentCommits_CreatesDistinctJobs()
    {
        var repository = CreateRepository();
        var added = new List<Job>();
        _jobs.Setup(j => j.GetByIdempotencyKeyAsync(It.IsAny<Guid>(), JobType.AnalyzeProject, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Job?)null);
        _jobs.Setup(j => j.AddAsync(It.IsAny<Job>(), It.IsAny<CancellationToken>()))
            .Callback<Job, CancellationToken>((job, _) => added.Add(job));

        var scheduler = CreateScheduler();
        await scheduler.ScheduleAsync(repository, "main", CommitSha, "corr-1");
        await scheduler.ScheduleAsync(repository, "main", "fedcba9876543210fedcba9876543210fedcba98", "corr-2");

        Assert.Equal(2, added.Count);
        Assert.NotEqual(added[0].IdempotencyKey, added[1].IdempotencyKey);
    }
}
