using GodForge.Domain.Entities.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Identity;

public sealed class ProfileUsernameHistoryConfiguration : IEntityTypeConfiguration<ProfileUsernameHistory>
{
    public void Configure(EntityTypeBuilder<ProfileUsernameHistory> builder)
    {
        builder.ToTable("profile_username_history", "identity");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.PreviousUsername).HasColumnName("previous_username").HasMaxLength(ProfileUsername.MaxLength).IsRequired();
        builder.Property(x => x.PreviousUsernameNormalized).HasColumnName("previous_username_normalized").HasMaxLength(ProfileUsername.MaxLength).IsRequired();
        builder.Property(x => x.ChangedAt).HasColumnName("changed_at").HasColumnType("timestamptz").IsRequired();

        builder.HasIndex(x => new { x.PreviousUsernameNormalized, x.ChangedAt })
            .HasDatabaseName("ix_profile_username_history_prev_time")
            .IsDescending(false, true);

        builder.HasIndex(x => x.UserId)
            .HasDatabaseName("ix_profile_username_history_user");

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
