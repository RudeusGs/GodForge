using System.Text.RegularExpressions;
using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Identity;

/// <summary>
/// Stores a user's unique profile username for public profile URLs (/users/{username}).
/// Usernames are immutable after creation and case-insensitive unique.
/// </summary>
public sealed class ProfileUsername : BaseEntity
{
    public const int MinLength = 1;
    public const int MaxLength = 39;

    // Reserved usernames that cannot be used as profiles
    private static readonly HashSet<string> ReservedUsernames = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin", "root", "system", "api", "users", "organizations", "projects",
        "repositories", "settings", "help", "about", "terms", "privacy", "contact",
        "search", "discover", "trending", "new", "home", "dashboard", "workspace",
        "profile", "account", "sessions", "notifications", "preferences", "security",
        "oauth", "login", "register", "logout", "reset-password", "verify-email",
        "not-found", "error", "serverError", "forbidden", "unauthorized"
    };

    /// <summary>
    /// User who owns this username.
    /// </summary>
    public Guid UserId { get; private set; }

    /// <summary>
    /// The username as entered by user (preserves case for display).
    /// </summary>
    public string Username { get; private set; } = default!;

    /// <summary>
    /// Normalized lowercase username for case-insensitive lookups and uniqueness.
    /// </summary>
    public string UsernameNormalized { get; private set; } = default!;

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    private ProfileUsername() { } // EF Core

    public static ProfileUsername Create(Guid userId, string username, DateTimeOffset now)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty.", nameof(userId));

        var validatedUsername = ValidateUsername(username);

        return new ProfileUsername
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Username = validatedUsername,
            UsernameNormalized = validatedUsername.ToLowerInvariant(),
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public string UpdateUsername(string newUsername, DateTimeOffset now)
    {
        var validated = ValidateUsername(newUsername);
        var previous = Username;
        Username = validated;
        UsernameNormalized = validated.ToLowerInvariant();
        UpdatedAt = now;
        return previous;
    }

    /// <summary>
    /// Derives a safe public username base from display name (never from private email).
    /// </summary>
    public static string BuildAutoCandidateBase(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return "creator";

        var normalized = displayName.Trim().ToLowerInvariant();
        var chars = new List<char>(32);
        var lastHyphen = false;
        foreach (var ch in normalized)
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                chars.Add(ch);
                lastHyphen = false;
            }
            else if (!lastHyphen && chars.Count > 0)
            {
                chars.Add('-');
                lastHyphen = true;
            }
            if (chars.Count >= 24)
                break;
        }

        var slug = new string(chars.ToArray()).Trim('-');
        if (string.IsNullOrEmpty(slug) || IsReserved(slug))
            return "creator";
        return slug;
    }

    public static string ValidateUsername(string username)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username, nameof(username));

        var trimmed = username.Trim();

        if (trimmed.Length < MinLength || trimmed.Length > MaxLength)
            throw new ArgumentException(
                $"Username must be between {MinLength} and {MaxLength} characters.",
                nameof(username));

        // Format: lowercase letters, numbers, hyphens; must start/end with alphanumeric
        if (!Regex.IsMatch(trimmed, @"^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?$", RegexOptions.IgnoreCase))
            throw new ArgumentException(
                "Username can only contain letters, numbers, and hyphens, and must start and end with an alphanumeric character.",
                nameof(username));

        // Check reserved names
        if (ReservedUsernames.Contains(trimmed))
            throw new ArgumentException($"Username '{trimmed}' is reserved and cannot be used.", nameof(username));

        return trimmed;
    }

    public static bool IsReserved(string username)
    {
        return ReservedUsernames.Contains(username);
    }
}
