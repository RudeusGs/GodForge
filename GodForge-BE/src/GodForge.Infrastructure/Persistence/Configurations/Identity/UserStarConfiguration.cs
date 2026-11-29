using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Repo;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Identity;

public sealed class UserStarConfiguration : IEntityTypeConfiguration<UserStar>
{
    public void Configure(EntityTypeBuilder<UserStar> builder)
    {
        builder.ToTable("user_stars", "identity");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid");
        builder.Property(x => x.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        // Constraints - either ProjectId or RepositoryId, not both
        builder.ToTable(t => t.HasCheckConstraint(
            "ck_user_stars_xor_project_repo",
            "(project_id IS NOT NULL AND repository_id IS NULL) OR \n              (project_id IS NULL AND repository_id IS NOT NULL)"));

        // Partial unique indexes so PostgreSQL enforces uniqueness even though the opposite FK is NULL
        builder.HasIndex(x => new { x.UserId, x.ProjectId })
            .HasDatabaseName("ux_user_stars_user_project")
            .IsUnique()
            .HasFilter("project_id IS NOT NULL");

        builder.HasIndex(x => new { x.UserId, x.RepositoryId })
            .HasDatabaseName("ux_user_stars_user_repo")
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
