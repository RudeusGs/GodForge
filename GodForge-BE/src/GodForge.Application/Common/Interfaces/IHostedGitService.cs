using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Application.Common.Interfaces;

public interface IHostedGitService
{
    bool IsConfigured { get; }
    Task<long> EnsureWebhookAsync(string providerId, long? managedHookId, CancellationToken cancellationToken);
    Task<ForgejoUserDto> VerifyIdentityAsync(string personalToken, CancellationToken cancellationToken);
    Task<IReadOnlyList<ForgejoCollaboratorDto>> CollaboratorsAsync(string providerId, CancellationToken cancellationToken);
    Task SetCollaboratorAsync(string providerId, long userId, string login, string? permission, CancellationToken cancellationToken);
    Task<bool> ProtectionAsync(string providerId, string branch, bool? enabled, CancellationToken cancellationToken);
    Task<ProviderBranchProtectionStatus> SyncBranchProtectionPolicyAsync(
        string providerId,
        string branch,
        ProviderBranchProtectionPolicy policy,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new ProviderBranchProtectionStatus(
            Verified: false,
            DirectPushBlocked: false,
            ForcePushBlocked: false,
            RequiredApprovals: 0,
            DismissStaleApprovals: false,
            BlockOnRejectedReviews: false,
            MergeWhitelistEnforced: false,
            Detail: "Provider branch protection synchronization is not supported by this provider implementation."));
    Task<HostedRepositoryProvisionResult> ProvisionAsync(
        HostedRepositoryProvisionRequest request,
        CancellationToken cancellationToken = default);
    Task<HostedRepositoryProvisionResult?> FindOwnedRepositoryAsync(
        string provisionIdentity,
        CancellationToken cancellationToken = default)
        => Task.FromResult<HostedRepositoryProvisionResult?>(null);
    string? BuildSshCloneUrl(string cloneUrl) => null;
    Task<IReadOnlyList<RepositoryBranchDto>> BranchesAsync(string providerId, int page, int pageSize, CancellationToken cancellationToken);
    Task<IReadOnlyList<RepositoryCommitDto>> CommitsAsync(string providerId, string branch, int page, int pageSize, CancellationToken cancellationToken);
    Task<RepositoryTreeDto> TreeAsync(string providerId, string commitSha, string path, CancellationToken cancellationToken);
    Task<RepositoryBlobDto> BlobAsync(string providerId, string commitSha, string path, CancellationToken cancellationToken);
    Task<RepositoryRawBlobDto> RawBlobAsync(string providerId, string commitSha, string path, int maxBytes, CancellationToken cancellationToken)
        => throw new HostedGitException("MEDIA_PREVIEW_UNSUPPORTED");

    /// <summary>
    /// Resolves the provider-side owner login and repository name for a hosted repository.
    /// Used to provision the server-side protected-asset guard at the correct on-disk path.
    /// </summary>
    Task<(string OwnerName, string RepositoryName)> ResolveIdentityAsync(
        string providerId,
        CancellationToken cancellationToken = default)
        => Task.FromResult((string.Empty, string.Empty));

    // --- Real Branch, Compare, Diff & Pull Request Operations ---

    Task<RepositoryBranchDto> CreateBranchAsync(
        string providerId,
        string newBranchName,
        string baseRefOrSha,
        CancellationToken cancellationToken = default)
        => throw new HostedGitException("HOSTED_WRITE_UNSUPPORTED");

    Task DeleteBranchAsync(
        string providerId,
        string branchName,
        CancellationToken cancellationToken = default)
        => throw new HostedGitException("HOSTED_WRITE_UNSUPPORTED");

    Task<ProviderCompareResultDto?> CompareRefsAsync(
        string providerId,
        string baseRef,
        string headRef,
        CancellationToken cancellationToken = default)
        => Task.FromResult<ProviderCompareResultDto?>(null);

    Task<string?> GetRawCompareDiffAsync(
        string providerId,
        string baseRef,
        string headRef,
        CancellationToken cancellationToken = default)
        => Task.FromResult<string?>(null);

    Task<IReadOnlyList<ProviderPullRequestDto>> ListPullRequestsAsync(
        string providerId,
        string state,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ProviderPullRequestDto>>([]);

    Task<ProviderPullRequestDto?> GetPullRequestAsync(
        string providerId,
        long pullRequestNumber,
        CancellationToken cancellationToken = default)
        => Task.FromResult<ProviderPullRequestDto?>(null);

    Task<ProviderPullRequestDto> CreatePullRequestAsync(
        string providerId,
        ProviderCreatePullRequestRequest request,
        CancellationToken cancellationToken = default)
        => throw new HostedGitException("HOSTED_WRITE_UNSUPPORTED");

    Task<IReadOnlyList<ProviderPullRequestFileDto>> GetPullRequestFilesAsync(
        string providerId,
        long pullRequestNumber,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ProviderPullRequestFileDto>>([]);

    Task<IReadOnlyList<RepositoryCommitDto>> GetPullRequestCommitsAsync(
        string providerId,
        long pullRequestNumber,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<RepositoryCommitDto>>([]);

    Task<string> GetPullRequestRawDiffAsync(
        string providerId,
        long pullRequestNumber,
        CancellationToken cancellationToken = default)
        => Task.FromResult(string.Empty);

    Task<long?> SubmitPullRequestReviewAsync(
        string providerId,
        long pullRequestNumber,
        ProviderSubmitReviewRequest request,
        CancellationToken cancellationToken = default)
        => Task.FromResult<long?>(null);

    Task<ProviderMergePullRequestResult> MergePullRequestAsync(
        string providerId,
        long pullRequestNumber,
        ProviderMergePullRequestRequest request,
        CancellationToken cancellationToken = default)
        => throw new HostedGitException("HOSTED_WRITE_UNSUPPORTED");
}
