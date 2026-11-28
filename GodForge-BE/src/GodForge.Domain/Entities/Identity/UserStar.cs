using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Identity;

/// <summary>
/// Represents a star/bookmark relationship where a user stars a project or repository.
/// </summary>
public sealed class UserStar : BaseEntity
{
    /// <summary>
    /// User who starred the resource.
    /// </summary>
    public Guid UserId { get; private set; }

    /// <summary>
    /// Starred project (mutually exclusive with RepositoryId).
    /// </summary>
    public Guid? ProjectId { get; private set; }

    /// <summary>
    /// Starred repository (mutually exclusive with ProjectId).
    /// </summary>
    public Guid? RepositoryId { get; private set; }

    /// <summary>
    /// When this star was created.
    /// </summary>
    public DateTimeOffset CreatedAt { get; private set; }

    private UserStar() { } // EF Core

    public static UserStar CreateForProject(Guid userId, Guid projectId, DateTimeOffset now)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty.", nameof(userId));
        if (projectId == Guid.Empty)
            throw new ArgumentException("ProjectId cannot be empty.", nameof(projectId));

        return new UserStar
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            RepositoryId = null,
            CreatedAt = now
        };
    }

    public static UserStar CreateForRepository(Guid userId, Guid repositoryId, DateTimeOffset now)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty.", nameof(userId));
        if (repositoryId == Guid.Empty)
            throw new ArgumentException("RepositoryId cannot be empty.", nameof(repositoryId));

        return new UserStar
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = null,
            RepositoryId = repositoryId,
            CreatedAt = now
        };
    }
}
