using System.Text.Json;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Worker.Handlers;

/// <summary>
/// Schedules the automatic analysis of a freshly pushed revision.
/// </summary>
/// <remarks>
/// <para>
/// This is the last step of the zero-friction developer workflow. A push
/// produces a signed webhook, the webhook produces a durable repository sync
/// job, and the sync job - after it has resolved the new immutable commit SHA
/// - schedules the analysis of exactly that commit.
/// </para>
/// <para>
/// The schedule is idempotent per commit SHA. A repeated webhook delivery, a
/// redelivered sync job or a concurrent push of the same commit therefore
/// produces exactly one analysis job.
/// </para>
/// <para>
/// The scheduling reuses the existing job, outbox and worker lifecycle. It
/// does not create a competing processing pipeline.
/// </para>
/// </remarks>
public sealed class AutoAnalysisScheduler(
    IJobRepository jobs,
    IOutboxWriter outbox,
    IUnitOfWork unitOfWork,
    IClock clock,
    GodForgeDbContext? db = null)
{
    /// <summary>
    /// The maximum number of attempts of an automatically scheduled analysis.
    /// </summary>
    private const int MaxAttempts = 3;

    /// <summary>
    /// Schedules the analysis of a pushed commit.
    /// </summary>
    /// <param name="repository">The repository the push belongs to.</param>
    /// <param name="branch">The branch that was pushed.</param>
    /// <param name="commitSha">The immutable commit SHA that was pushed.</param>
    /// <param name="correlationId">The correlation id of the originating request.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The id of the scheduled job, or <see langword="null"/> when no analysis was scheduled.</returns>
    public async Task<Guid?> ScheduleAsync(
        GitRepository repository,
        string branch,
        string commitSha,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);

        // Auto-analysis is opt-in per repository. A repository that has not
        // enabled it must never be analyzed behind the user's back.
        if (!repository.AutoAnalyzeEnabled) return null;

        // Support default branch PLUS configured development branch patterns and open PR head branches (Part 25).
        var isEligibleBranch = string.Equals(branch, repository.DefaultBranch, StringComparison.Ordinal);
        if (!isEligibleBranch && db is not null)
        {
            var policy = await db.ProjectDeliveryPolicies.AsNoTracking()
                .FirstOrDefaultAsync(p => p.ProjectId == repository.ProjectId, cancellationToken);
            if (policy is not null)
            {
                try
                {
                    var patterns = JsonSerializer.Deserialize<List<string>>(policy.AutoAnalyzeBranchesJson) ?? [];
                    if (patterns.Any(p => GitWorkItemKeyParser.MatchesBranchPattern(branch, p)))
                        isEligibleBranch = true;
                }
                catch (JsonException) { }

                if (!isEligibleBranch && policy.AutoAnalyzePullRequests)
                {
                    isEligibleBranch = await db.PullRequests.AsNoTracking()
                        .AnyAsync(pr => pr.RepositoryId == repository.Id && pr.State == PullRequestState.Open && pr.SourceBranch == branch, cancellationToken);
                }
            }
        }
        if (!isEligibleBranch) return null;

        if (string.IsNullOrWhiteSpace(commitSha)) return null;

        var now = clock.UtcNow;

        // The idempotency key is bound to the commit SHA. Two pushes of the
        // same commit, a repeated webhook delivery or a redelivered sync job
        // therefore resolve to the same single analysis job.
        var triggerKey = $"auto:{repository.Id:N}:{commitSha}";

        var existing = await jobs.GetByIdempotencyKeyAsync(repository.ProjectId, JobType.AnalyzeProject, triggerKey, cancellationToken);
        if (existing is not null) return existing.Id;

        var payload = JsonSerializer.Serialize(new
        {
            repositoryId = repository.Id,
            branch,
            analysisProfile = "health_overview",
            includeAi = false,
            commitSha,
            trigger = "push"
        });

        var job = Job.Create(
            repository.ProjectId,
            repository.Id,
            JobType.AnalyzeProject,
            WorkerQueueNames.RepositoryPipeline,
            priority: 0,
            payload,
            triggerKey,
            MaxAttempts,
            triggeredBy: null,
            correlationId,
            availableAt: now,
            now);

        await jobs.AddAsync(job, cancellationToken);

        var message = new RepositoryAnalysisJobMessage
        {
            JobId = job.Id,
            ProjectId = repository.ProjectId,
            RepositoryId = repository.Id,
            CorrelationId = correlationId,
            InputHash = triggerKey,
            Branch = branch,
            TargetCommitSha = commitSha,
            AnalysisProfile = "health_overview",
            IncludeAi = false,
            CreatedAt = now
        };

        await outbox.EnqueueAsync(WorkerQueueNames.RepositoryPipeline, message, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return job.Id;
    }
}
