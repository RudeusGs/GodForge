using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Collab;

public sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("notifications", "collab");

        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(n => n.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(n => n.ProjectId).HasColumnName("project_id").HasColumnType("uuid");
        builder.Property(n => n.Type).HasColumnName("type").HasConversion<string>().HasMaxLength(80).IsRequired();
        builder.Property(n => n.Category).HasColumnName("category").HasMaxLength(32).HasDefaultValue("system").IsRequired();
        builder.Property(n => n.Severity).HasColumnName("severity").HasMaxLength(16).HasDefaultValue("info").IsRequired();
        builder.Property(n => n.Title).HasColumnName("title").HasMaxLength(255).IsRequired();
        builder.Property(n => n.Message).HasColumnName("message").HasColumnType("text").IsRequired();
        builder.Property(n => n.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb").HasDefaultValue("{}").IsRequired();
        builder.Property(n => n.Link).HasColumnName("link").HasMaxLength(500);
        builder.Property(n => n.DedupeKey).HasColumnName("dedupe_key").HasMaxLength(160);
        builder.Property(n => n.ActorUserId).HasColumnName("actor_user_id").HasColumnType("uuid");
        builder.Property(n => n.IsRead).HasColumnName("is_read").IsRequired();
        builder.Property(n => n.IsArchived).HasColumnName("is_archived").HasDefaultValue(false).IsRequired();
        builder.Property(n => n.ReadAt).HasColumnName("read_at").HasColumnType("timestamptz");
        builder.Property(n => n.SupersededAt).HasColumnName("superseded_at").HasColumnType("timestamptz");

        builder.Property(n => n.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<User>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Project>().WithMany().HasForeignKey(n => n.ProjectId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(n => new { n.UserId, n.CreatedAt }).HasDatabaseName("ix_notifications_user_time").IsDescending(false, true);
        builder.HasIndex(n => new { n.UserId, n.IsRead }).HasDatabaseName("ix_notifications_user_read");
        builder.HasIndex(n => new { n.UserId, n.IsArchived, n.Category, n.CreatedAt })
            .HasDatabaseName("ix_notifications_user_cat_archived")
            .IsDescending(false, false, false, true);
        builder.HasIndex(n => new { n.UserId, n.DedupeKey })
            .HasDatabaseName("ux_notifications_user_dedupe")
            .IsUnique()
            .HasFilter("dedupe_key IS NOT NULL");
    }
}
