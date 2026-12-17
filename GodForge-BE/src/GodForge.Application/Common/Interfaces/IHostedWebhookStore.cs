using GodForge.Application.Common.Models;
using GodForge.Domain.Entities.Repo;

namespace GodForge.Application.Common.Interfaces;

public interface IHostedWebhookStore
{
    Task<(GitRepository Repository, Guid OrganizationId)?> ResolveAsync(string providerId, CancellationToken cancellationToken);
    Task<bool> DeliveryExistsAsync(string deliveryId, CancellationToken cancellationToken);
    Task RecordAsync(WebhookEvent webhook, CancellationToken cancellationToken);
    Task DeleteReferenceAsync(Guid repositoryId, string branch, CancellationToken cancellationToken);
    Task RecordSyncRunAsync(Guid repositoryId, DateTimeOffset started, DateTimeOffset completed, string? errorCode, CancellationToken token);
    Task SaveRevisionAsync(Guid repositoryId, string branch, RepositoryCommitDto commit, DateTimeOffset now, CancellationToken cancellationToken);
    Task<HistoricalCommitSaveResult> SaveHistoricalCommitsAsync(Guid repositoryId, Guid projectId, IReadOnlyList<RepositoryCommitDto> commits, bool isDefaultBranch, DateTimeOffset now, CancellationToken cancellationToken);
    Task<HistoricalCommitSaveResult> CommitBackfillPageAsync(Guid repositoryId, Guid projectId, string branch, bool isDefaultBranch, int completedPage, IReadOnlyList<RepositoryCommitDto> commits, DateTimeOffset now, CancellationToken cancellationToken);
    Task<int> CountPersistedCommitsAsync(Guid repositoryId, CancellationToken cancellationToken);
}

public sealed record HistoricalCommitSaveResult(int NewlyPersistedCommits, int NewlyAttributedContributions, bool AllCommitsAlreadyPersisted);
public interface IForgejoWebhookSignature
{
    bool Verify(byte[] body, string signature);
}
