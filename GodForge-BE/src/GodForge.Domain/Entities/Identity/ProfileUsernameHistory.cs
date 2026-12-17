using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Identity;

/// <summary>
/// Records previous profile usernames so legacy /u/{oldUsername} links can redirect
/// cleanly to the user's current canonical username without breaking shared links.
/// </summary>
public sealed class ProfileUsernameHistory : BaseEntity
{
    public Guid UserId { get; private set; }
    public string PreviousUsername { get; private set; } = default!;
    public string PreviousUsernameNormalized { get; private set; } = default!;
    public DateTimeOffset ChangedAt { get; private set; }

    private ProfileUsernameHistory() { } // EF Core

    public static ProfileUsernameHistory Create(Guid userId, string previousUsername, DateTimeOffset now)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty.", nameof(userId));
        ArgumentException.ThrowIfNullOrWhiteSpace(previousUsername, nameof(previousUsername));

        var trimmed = previousUsername.Trim();
        return new ProfileUsernameHistory
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            PreviousUsername = trimmed,
            PreviousUsernameNormalized = trimmed.ToLowerInvariant(),
            ChangedAt = now
        };
    }
}
