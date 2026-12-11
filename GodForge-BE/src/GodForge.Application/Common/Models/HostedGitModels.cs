namespace GodForge.Application.Common.Models;

public sealed class HostedGitException(string code, bool retryable = false) : Exception(code)
{
    public string Code { get; } = code;
    public bool Retryable { get; } = retryable;
}

public sealed record RepositoryBranchDto(
    string Name,
    string CommitSha,
    bool IsDefault,
    bool IsProtected,
    DateTimeOffset? LastSyncedAt = null,
    string? LatestAnalyzedCommitSha = null,
    string AnalysisFreshness = "not_analyzed",
    int? AheadBy = null,
    int? BehindBy = null,
    int OpenPullRequestCount = 0,
    int UnresolvedThreadCount = 0);

public sealed record RepositoryCommitDto(
    string Sha,
    string ShortSha,
    string Message,
    string Author,
    DateTimeOffset Timestamp,
    IReadOnlyList<string> Parents,
    string TreeSha = "",
    string AuthorEmail = "",
    long? ProviderAuthorId = null,
    string? ProviderAuthorLogin = null,
    string? AuthorUsername = null);

public sealed record RepositoryTreeEntryDto(string Name, string Path, string Type, long Size, string Sha);
public sealed record RepositoryTreeDto(string CommitSha, IReadOnlyList<RepositoryTreeEntryDto> Entries);
public sealed record RepositoryBlobDto(string CommitSha, string Path, string Content, long Size);
public sealed record RepositoryRawBlobDto(string CommitSha, string Path, string BlobSha, long Size, byte[] Bytes);
public sealed record ForgejoUserDto(long Id, string Login);
public sealed record ForgejoCollaboratorDto(long Id, string Login, string Permission);

// --- Pull Requests, Branch Compare & Diff Models ---

public sealed record ProviderPullRequestDto(
    long Number,
    long Id,
    string Title,
    string Body,
    string State,
    bool IsDraft,
    bool Merged,
    string SourceBranch,
    string TargetBranch,
    string HeadCommitSha,
    string BaseCommitSha,
    string? MergeCommitSha,
    long? AuthorProviderId,
    string? AuthorLogin,
    string? HtmlUrl,
    bool? Mergeable,
    DateTimeOffset? UpdatedAt,
    DateTimeOffset? MergedAt,
    DateTimeOffset? ClosedAt);

public sealed record ProviderCreatePullRequestRequest(
    string Title,
    string? Body,
    string HeadBranch,
    string BaseBranch,
    bool IsDraft);

public sealed record ProviderMergePullRequestRequest(
    string MergeMethod,
    string? MergeTitle,
    string? MergeMessage,
    bool DeleteBranchAfterMerge,
    string? ExpectedHeadCommitSha = null);

public sealed record ProviderMergePullRequestResult(
    bool Merged,
    string? MergeCommitSha,
    string? Message);

public sealed record ProviderBranchProtectionPolicy(
    int RequiredApprovals,
    bool DismissStaleApprovals,
    bool BlockOnRejectedReviews,
    bool BlockDirectPush = true,
    bool RestrictMergeToServiceAccount = true);

public sealed record ProviderBranchProtectionStatus(
    bool Verified,
    bool DirectPushBlocked,
    bool ForcePushBlocked,
    int RequiredApprovals,
    bool DismissStaleApprovals,
    bool BlockOnRejectedReviews,
    bool MergeWhitelistEnforced,
    string Detail,
    IReadOnlyList<string>? MergeWhitelistUsernames = null,
    bool ApplyToAdmins = false,
    string? AdminExceptionNote = null);

public sealed record ProviderSubmitReviewRequest(
    string EventType,
    string? Body,
    string CommitSha);

public sealed record ProviderPullRequestFileDto(
    string FilePath,
    string? PreviousFilePath,
    string Status,
    int Additions,
    int Deletions,
    int Changes);

public sealed record ProviderCompareResultDto(
    int AheadBy,
    int BehindBy,
    int TotalCommits,
    IReadOnlyList<ProviderPullRequestFileDto> Files);

public sealed record DiffLineDto(
    string Kind,
    int? OldLineNumber,
    int? NewLineNumber,
    string Content);

public sealed record DiffHunkDto(
    string Header,
    int OldStart,
    int OldCount,
    int NewStart,
    int NewCount,
    IReadOnlyList<DiffLineDto> Lines);

public sealed record DiffFileDto(
    string FilePath,
    string? PreviousFilePath,
    string Status,
    bool IsBinary,
    int Additions,
    int Deletions,
    IReadOnlyList<DiffHunkDto> Hunks);

public sealed record ParsedUnifiedDiffDto(
    string BaseCommitSha,
    string HeadCommitSha,
    bool Truncated,
    IReadOnlyList<DiffFileDto> Files);
