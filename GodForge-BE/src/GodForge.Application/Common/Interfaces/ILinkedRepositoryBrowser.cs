using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Application.Common.Interfaces;

public interface ILinkedRepositoryBrowser
{
    Task<WorkspaceSyncResult> SynchronizeAsync(Guid repositoryId, string remoteUrl, string defaultBranch, CancellationToken token);
    Task<IReadOnlyList<RepositoryBranchDto>> BranchesAsync(Guid repositoryId, string defaultBranch, int page, int pageSize, CancellationToken token);
    Task<IReadOnlyList<RepositoryCommitDto>> CommitsAsync(Guid repositoryId, string branch, int page, int pageSize, CancellationToken token);
    Task<RepositoryTreeDto> TreeAsync(Guid repositoryId, string sha, string path, CancellationToken token);
    Task<RepositoryBlobDto> BlobAsync(Guid repositoryId, string sha, string path, CancellationToken token);
    Task<RepositoryRawBlobDto> RawBlobAsync(Guid repositoryId, string sha, string path, int maxBytes, CancellationToken token)
        => throw new HostedGitException("MEDIA_PREVIEW_UNSUPPORTED");
    Task<string> RawDiffAsync(Guid repositoryId, string baseSha, string headSha, CancellationToken token)
        => Task.FromResult(string.Empty);
    Task<(int Ahead, int Behind)?> AheadBehindAsync(Guid repositoryId, string baseBranch, string headBranch, CancellationToken token)
        => Task.FromResult<(int Ahead, int Behind)?>(null);
}
