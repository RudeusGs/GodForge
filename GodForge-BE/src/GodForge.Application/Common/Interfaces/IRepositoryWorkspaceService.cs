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
}
