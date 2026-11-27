using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Identity;

/// <summary>
/// Stores the Markdown README content displayed on a user's profile overview.
/// </summary>
public sealed class ProfileReadme : BaseEntity
{
    public const int MaxMarkdownLength = 65536; // 64 KB

    public Guid UserId { get; private set; }
    public string MarkdownContent { get; private set; } = default!;
    public long Version { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    private ProfileReadme() { } // EF Core

    public static ProfileReadme Create(Guid userId, string markdownContent, DateTimeOffset now)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty.", nameof(userId));
        ArgumentException.ThrowIfNullOrWhiteSpace(markdownContent, nameof(markdownContent));
        
        if (markdownContent.Length > MaxMarkdownLength)
            throw new ArgumentException(
                $"Markdown content exceeds maximum length of {MaxMarkdownLength} characters.",
                nameof(markdownContent));

        return new ProfileReadme
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            MarkdownContent = markdownContent.Trim(),
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void Update(string markdownContent, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(markdownContent, nameof(markdownContent));
        
        if (markdownContent.Length > MaxMarkdownLength)
            throw new ArgumentException(
                $"Markdown content exceeds maximum length of {MaxMarkdownLength} characters.",
                nameof(markdownContent));

        MarkdownContent = markdownContent.Trim();
        Version = checked(Version + 1);
        UpdatedAt = now;
    }
}
