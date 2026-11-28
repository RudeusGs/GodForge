using GodForge.Domain.Entities.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Identity;

public sealed class UserFollowerConfiguration : IEntityTypeConfiguration<UserFollower>
{
    public void Configure(EntityTypeBuilder<UserFollower> builder)
    {
        builder.ToTable("user_followers", "identity");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(x => x.FollowerId).HasColumnName("follower_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.FollowingId).HasColumnName("following_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        // Constraints
        builder.HasIndex(x => new { x.FollowerId, x.FollowingId })
            .HasDatabaseName("ux_user_followers_relationship")
            .IsUnique();

        builder.HasIndex(x => x.FollowingId)
            .HasDatabaseName("ix_user_followers_following");

        // Check constraint: cannot follow self
        builder.ToTable(t => t.HasCheckConstraint("ck_user_followers_no_self_follow", "follower_id != following_id"));

        // Foreign keys
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.FollowerId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.FollowingId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
