using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Collab;

public sealed class ReviewThreadComment : BaseAuditableEntity
{
    public Guid ThreadId { get; private set; }
    public Guid AuthorId { get; private set; }
    public Guid? ParentCommentId { get; private set; }
    public string Content { get; private set; } = default!;
    public DateTimeOffset? EditedAt { get; private set; }
    public Guid? EditedBy { get; private set; }
    public int EditCount { get; private set; }
    public bool IsDeleted { get; private set; }
    public DateTimeOffset? DeletedAt { get; private set; }
    public Guid? DeletedBy { get; private set; }
    public string? ModerationReason { get; private set; }
    public string? MentionedUserIdsJson { get; private set; }
    public int Version { get; private set; } = 1;

    private ReviewThreadComment() { } // EF Core

    public static ReviewThreadComment Create(
        Guid threadId,
        Guid authorId,
        string content,
        DateTimeOffset now,
        Guid? parentCommentId = null,
        string? mentionedUserIdsJson = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        return new ReviewThreadComment
        {
            Id = Guid.NewGuid(),
            ThreadId = threadId,
            AuthorId = authorId,
            ParentCommentId = parentCommentId,
            Content = content.Trim(),
            MentionedUserIdsJson = mentionedUserIdsJson,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public ReviewCommentEditHistory UpdateContent(string content, DateTimeOffset now, Guid? editedBy = null, string? mentionedUserIdsJson = null)
    {
        if (IsDeleted)
            throw new InvalidOperationException("Cannot edit a deleted comment.");
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        var history = ReviewCommentEditHistory.Create(Id, Content, editedBy ?? AuthorId, now);
        Content = content.Trim();
        EditedAt = now;
        EditedBy = editedBy ?? AuthorId;
        EditCount++;
        if (mentionedUserIdsJson is not null)
            MentionedUserIdsJson = mentionedUserIdsJson;
        Version++;
        UpdatedAt = now;
        return history;
    }

    public void SoftDelete(Guid deletedBy, string? moderationReason, DateTimeOffset now)
    {
        if (IsDeleted) return;
        IsDeleted = true;
        DeletedAt = now;
        DeletedBy = deletedBy;
        ModerationReason = string.IsNullOrWhiteSpace(moderationReason) ? null : moderationReason.Trim();
        Content = "[Comment removed]";
        Version++;
        UpdatedAt = now;
    }
}

public sealed class ReviewCommentEditHistory : BaseEntity
{
    public Guid CommentId { get; private set; }
    public string PreviousContent { get; private set; } = default!;
    public Guid EditedBy { get; private set; }
    public DateTimeOffset EditedAt { get; private set; }

    private ReviewCommentEditHistory() { }

    public static ReviewCommentEditHistory Create(Guid commentId, string previousContent, Guid editedBy, DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(),
            CommentId = commentId,
            PreviousContent = previousContent,
            EditedBy = editedBy,
            EditedAt = now
        };
}
