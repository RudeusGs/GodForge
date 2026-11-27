using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Identity;

/// <summary>
/// Represents a pinned project or repository on a user's profile (up to 6 pins allowed).
/// </summary>
public sealed class ProfilePin : BaseEntity
{
    public const int MaxPins = 6;

    /// <summary>
    /// User who owns this pin.
    /// </summary>
    public Guid UserId { get; private set; }

    /// <summary>
    /// Pinned project (mutually exclusive with RepositoryId).
    /// </summary>
    public Guid? ProjectId { get; private set; }

    /// <summary>
    /// Pinned repository (mutually exclusive with ProjectId).
    /// </summary>
    public Guid? RepositoryId { get; private set; }

    /// <summary>
    /// Display order for the pin (0-based).
    /// </summary>
    public int PinOrder { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    private ProfilePin() { } // EF Core

    public static ProfilePin CreateForProject(Guid userId, Guid projectId, int order, DateTimeOffset now)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty.", nameof(userId));
        if (projectId == Guid.Empty)
            throw new ArgumentException("ProjectId cannot be empty.", nameof(projectId));
        if (order < 0 || order >= MaxPins)
            throw new ArgumentException($"Pin order must be between 0 and {MaxPins - 1}.", nameof(order));

        return new ProfilePin
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            RepositoryId = null,
            PinOrder = order,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public static ProfilePin CreateForRepository(Guid userId, Guid repositoryId, int order, DateTimeOffset now)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty.", nameof(userId));
        if (repositoryId == Guid.Empty)
            throw new ArgumentException("RepositoryId cannot be empty.", nameof(repositoryId));
        if (order < 0 || order >= MaxPins)
            throw new ArgumentException($"Pin order must be between 0 and {MaxPins - 1}.", nameof(order));

        return new ProfilePin
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = null,
            RepositoryId = repositoryId,
            PinOrder = order,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void UpdateOrder(int newOrder, DateTimeOffset now)
    {
        if (newOrder < 0 || newOrder >= MaxPins)
            throw new ArgumentException($"Pin order must be between 0 and {MaxPins - 1}.", nameof(newOrder));
        PinOrder = newOrder;
        UpdatedAt = now;
    }
}
