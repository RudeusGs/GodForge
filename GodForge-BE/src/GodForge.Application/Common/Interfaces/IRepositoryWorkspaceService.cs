using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Application.Common.Interfaces;

public interface IRepositoryWorkspaceService
{
    Task<WorkspaceSyncResult> SyncAsync(
        Guid repositoryId,
        string remoteUrl,
        string branch,
        CancellationToken cancellationToken = default);

    Task<WorkspaceSyncResult> SyncHostedAsync(
        Guid repositoryId,
        string cloneUrl,
        string branch,
        CancellationToken cancellationToken = default)
        => SyncAsync(repositoryId, cloneUrl, branch, cancellationToken);
    // Implementations must never substitute a moving branch for an explicitly requested revision.
    async Task<WorkspaceSyncResult> SyncRevisionAsync(Guid repositoryId, string remoteUrl, string branch,
        string commitSha, bool hosted, CancellationToken cancellationToken = default)
    {
        var result = hosted
            ? await SyncHostedAsync(repositoryId, remoteUrl, branch, cancellationToken)
            : await SyncAsync(repositoryId, remoteUrl, branch, cancellationToken);
        if (!string.Equals(result.CommitSha, commitSha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Requested revision is unavailable.");
        return result;
    }
}
