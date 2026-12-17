using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Repo;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Identity;

public sealed class ProfilePinConfiguration : IEntityTypeConfiguration<ProfilePin>
{
    public void Configure(EntityTypeBuilder<ProfilePin> builder)
    {
        builder.ToTable("profile_pins", "identity");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid");
        builder.Property(x => x.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid");
        builder.Property(x => x.PinOrder).HasColumnName("pin_order").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        // Constraints - either ProjectId or RepositoryId, not both; pin_order bounded [0..5]
        builder.ToTable(t =>
        {
            t.HasCheckConstraint(
                "ck_profile_pins_xor_project_repo",
                "(project_id IS NOT NULL AND repository_id IS NULL) OR \n              (project_id IS NULL AND repository_id IS NOT NULL)");
            t.HasCheckConstraint(
                "ck_profile_pins_order_range",
                "pin_order >= 0 AND pin_order < 6");
        });

        // Unique on user + order
        builder.HasIndex(x => new { x.UserId, x.PinOrder })
            .HasDatabaseName("ux_profile_pins_user_order")
            .IsUnique();

        // Prevent pinning the same project or repository twice in different slots
        builder.HasIndex(x => new { x.UserId, x.ProjectId })
            .HasDatabaseName("ux_profile_pins_user_project")
            .IsUnique()
            .HasFilter("project_id IS NOT NULL");

        builder.HasIndex(x => new { x.UserId, x.RepositoryId })
            .HasDatabaseName("ux_profile_pins_user_repo")
            .IsUnique()
            .HasFilter("repository_id IS NOT NULL");

        // Foreign keys
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Project>()
            .WithMany()
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<GitRepository>()
            .WithMany()
            .HasForeignKey(x => x.RepositoryId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
