using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Identity;

/// <summary>
/// Represents a contribution event by a user (Git commit, finding resolution, etc.).
/// Used to build the contribution calendar and activity timeline on user profiles.
/// </summary>
public sealed class Contribution : BaseEntity
{
    public Guid UserId { get; private set; }
    public Guid? ProjectId { get; private set; }
    public Guid? RepositoryId { get; private set; }

    /// <summary>
    /// Type of contribution: "commit_created", "repository_created", "project_created", etc.
    /// </summary>
    public string ContributionType { get; private set; } = default!;

    /// <summary>
    /// Source system: "git", "forgejo", "godforge", etc.
    /// </summary>
    public string SourceType { get; private set; } = default!;

    /// <summary>
    /// Unique identifier from the source (e.g., commit SHA, finding ID).
    /// </summary>
    public string SourceKey { get; private set; } = default!;

    /// <summary>
    /// When the contribution occurred, stored in UTC.
    /// </summary>
    public DateTimeOffset OccurredAtUtc { get; private set; }

    /// <summary>
    /// How the user was attributed to this contribution:
    /// "forgejo_provider_verified", "email_verified", "git_email_explicit", "unattributed"
    /// </summary>
    public string AttributionSource { get; private set; } = default!;

    /// <summary>
    /// When this contribution record was created in GodForge.
    /// </summary>
    public DateTimeOffset CreatedAt { get; private set; }

    private Contribution() { } // EF Core

    public static Contribution Create(
        Guid userId,
        Guid? projectId,
        Guid? repositoryId,
        string contributionType,
        string sourceType,
        string sourceKey,
        DateTimeOffset occurredAtUtc,
        string attributionSource,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contributionType, nameof(contributionType));
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceType, nameof(sourceType));
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey, nameof(sourceKey));
        ArgumentException.ThrowIfNullOrWhiteSpace(attributionSource, nameof(attributionSource));

        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty.", nameof(userId));

        return new Contribution
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            RepositoryId = repositoryId,
            ContributionType = contributionType.Trim(),
            SourceType = sourceType.Trim(),
            SourceKey = sourceKey.Trim(),
            OccurredAtUtc = occurredAtUtc,
            AttributionSource = attributionSource.Trim(),
            CreatedAt = now
        };
    }
}
