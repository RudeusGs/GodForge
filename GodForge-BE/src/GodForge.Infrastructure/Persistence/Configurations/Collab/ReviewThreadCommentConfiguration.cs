using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Collab;

public sealed class ReviewThreadCommentConfiguration : IEntityTypeConfiguration<ReviewThreadComment>
{
    public void Configure(EntityTypeBuilder<ReviewThreadComment> builder)
    {
        builder.ToTable("review_thread_comments", "collab");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(c => c.ThreadId).HasColumnName("thread_id").HasColumnType("uuid").IsRequired();
        builder.Property(c => c.AuthorId).HasColumnName("author_id").HasColumnType("uuid").IsRequired();
        builder.Property(c => c.ParentCommentId).HasColumnName("parent_comment_id").HasColumnType("uuid");
        builder.Property(c => c.Content).HasColumnName("content").HasColumnType("text").IsRequired();
        builder.Property(c => c.EditedAt).HasColumnName("edited_at").HasColumnType("timestamptz");
        builder.Property(c => c.EditedBy).HasColumnName("edited_by").HasColumnType("uuid");
        builder.Property(c => c.EditCount).HasColumnName("edit_count").HasDefaultValue(0);
        builder.Property(c => c.IsDeleted).HasColumnName("is_deleted").HasDefaultValue(false);
        builder.Property(c => c.DeletedAt).HasColumnName("deleted_at").HasColumnType("timestamptz");
        builder.Property(c => c.DeletedBy).HasColumnName("deleted_by").HasColumnType("uuid");
        builder.Property(c => c.ModerationReason).HasColumnName("moderation_reason").HasMaxLength(500);
        builder.Property(c => c.MentionedUserIdsJson).HasColumnName("mentioned_user_ids_json").HasColumnType("jsonb");
        builder.Property(c => c.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1);

        builder.Property(c => c.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(c => c.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<ReviewThread>().WithMany().HasForeignKey(c => c.ThreadId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.AuthorId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(c => new { c.ThreadId, c.CreatedAt }).HasDatabaseName("ix_review_thread_comments_thread_time").IsDescending(false, true);
    }
}

public sealed class ReviewCommentEditHistoryConfiguration : IEntityTypeConfiguration<ReviewCommentEditHistory>
{
    public void Configure(EntityTypeBuilder<ReviewCommentEditHistory> builder)
    {
        builder.ToTable("review_comment_edit_history", "collab");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.CommentId).HasColumnName("comment_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.PreviousContent).HasColumnName("previous_content").HasColumnType("text").IsRequired();
        builder.Property(x => x.EditedBy).HasColumnName("edited_by").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.EditedAt).HasColumnName("edited_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<ReviewThreadComment>().WithMany().HasForeignKey(x => x.CommentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.CommentId, x.EditedAt }).HasDatabaseName("ix_review_comment_edit_history_comment_time");
    }
}
