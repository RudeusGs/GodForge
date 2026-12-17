using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Identity;

/// <summary>
/// Represents a follow relationship between two users on the GodForge platform.
/// </summary>
public sealed class UserFollower : BaseEntity
{
    /// <summary>
    /// User who is following (the follower).
    /// </summary>
    public Guid FollowerId { get; private set; }

    /// <summary>
    /// User being followed (the followee).
    /// </summary>
    public Guid FollowingId { get; private set; }

    /// <summary>
    /// When this follow relationship was created.
    /// </summary>
    public DateTimeOffset CreatedAt { get; private set; }

    private UserFollower() { } // EF Core

    public static UserFollower Create(Guid followerId, Guid followingId, DateTimeOffset now)
    {
        if (followerId == Guid.Empty)
            throw new ArgumentException("FollowerId cannot be empty.", nameof(followerId));
        if (followingId == Guid.Empty)
            throw new ArgumentException("FollowingId cannot be empty.", nameof(followingId));
        if (followerId == followingId)
            throw new InvalidOperationException("A user cannot follow themselves.");

        return new UserFollower
        {
            Id = Guid.NewGuid(),
            FollowerId = followerId,
            FollowingId = followingId,
            CreatedAt = now
        };
    }
}
