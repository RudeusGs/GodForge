using GodForge.Domain.Entities.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Identity;

public sealed class ProfileUsernameConfiguration : IEntityTypeConfiguration<ProfileUsername>
{
    public void Configure(EntityTypeBuilder<ProfileUsername> builder)
    {
        builder.ToTable("profile_usernames", "identity");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Username).HasColumnName("username").HasMaxLength(ProfileUsername.MaxLength).IsRequired();
        builder.Property(x => x.UsernameNormalized).HasColumnName("username_normalized").HasMaxLength(ProfileUsername.MaxLength).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        // Constraints
        builder.HasIndex(x => x.UserId).HasDatabaseName("ux_profile_usernames_user_id").IsUnique();
        builder.HasIndex(x => x.UsernameNormalized).HasDatabaseName("ux_profile_usernames_normalized").IsUnique();

        // Foreign key
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
