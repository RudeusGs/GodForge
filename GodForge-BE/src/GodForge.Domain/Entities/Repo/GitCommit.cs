using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Repo;

public sealed class GitCommit : BaseEntity
{
    public Guid RepositoryId { get; private set; }
    public string Hash { get; private set; } = default!;
    public string TreeHash { get; private set; } = default!;
    public string AuthorName { get; private set; } = default!;
    public string AuthorEmail { get; private set; } = default!;
    public string AuthorEmailNormalized { get; private set; } = default!;
    public long? ProviderAuthorId { get; private set; }
    public string? ProviderAuthorLogin { get; private set; }
    public int ParentCount { get; private set; }
    public bool IsDefaultBranch { get; private set; }
    public string Message { get; private set; } = default!;
    public DateTimeOffset AuthoredAt { get; private set; }
    public DateTimeOffset CommittedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private GitCommit() { } // EF Core

    public static string NormalizeAuthorEmail(string? authorEmail)
        => string.IsNullOrWhiteSpace(authorEmail) ? string.Empty : authorEmail.Trim().ToUpperInvariant();

    public static GitCommit Create(
        Guid repositoryId,
        string hash,
        string treeHash,
        string authorName,
        string authorEmail,
        string message,
        DateTimeOffset authoredAt,
        DateTimeOffset committedAt,
        DateTimeOffset now,
        long? providerAuthorId = null,
        string? providerAuthorLogin = null,
        int parentCount = 0,
        bool isDefaultBranch = false)
    {
        var safeEmail = (authorEmail ?? string.Empty).Trim();
        return new GitCommit
        {
            Id = Guid.NewGuid(),
            RepositoryId = repositoryId,
            Hash = hash,
            TreeHash = treeHash,
            AuthorName = authorName,
            AuthorEmail = safeEmail,
            AuthorEmailNormalized = NormalizeAuthorEmail(safeEmail),
            ProviderAuthorId = providerAuthorId is > 0 ? providerAuthorId : null,
            ProviderAuthorLogin = string.IsNullOrWhiteSpace(providerAuthorLogin) ? null : providerAuthorLogin.Trim(),
            ParentCount = Math.Max(0, parentCount),
            IsDefaultBranch = isDefaultBranch,
            Message = message,
            AuthoredAt = authoredAt,
            CommittedAt = committedAt,
            CreatedAt = now
        };
    }

    public void EnrichAttributionMetadata(long? providerAuthorId, string? providerAuthorLogin, int parentCount, bool isDefaultBranch)
    {
        if (ProviderAuthorId is null && providerAuthorId is > 0)
            ProviderAuthorId = providerAuthorId;
        if (string.IsNullOrWhiteSpace(ProviderAuthorLogin) && !string.IsNullOrWhiteSpace(providerAuthorLogin))
            ProviderAuthorLogin = providerAuthorLogin.Trim();
        if (ParentCount == 0 && parentCount > 0)
            ParentCount = parentCount;
        if (isDefaultBranch)
            IsDefaultBranch = true;
    }
}
