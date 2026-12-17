using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Repo;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Identity;

public sealed class ContributionConfiguration : IEntityTypeConfiguration<Contribution>
{
    public void Configure(EntityTypeBuilder<Contribution> builder)
    {
        builder.ToTable("contributions", "identity");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(x => x.UserId).HasColumnName("user_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid");
        builder.Property(x => x.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid");
        builder.Property(x => x.Category).HasColumnName("category").HasMaxLength(32).HasDefaultValue("git").IsRequired();
        builder.Property(x => x.ContributionType).HasColumnName("contribution_type").HasMaxLength(50).IsRequired();
        builder.Property(x => x.SourceType).HasColumnName("source_type").HasMaxLength(50).IsRequired();
        builder.Property(x => x.SourceKey).HasColumnName("source_key").HasMaxLength(255).IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.AttributionSource).HasColumnName("attribution_source").HasMaxLength(50).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        // Indexes for high-volume queries & database-level deduplication
        builder.HasIndex(x => new { x.UserId, x.OccurredAtUtc })
            .HasDatabaseName("ix_contributions_user_time")
            .IsDescending(false, true);

        builder.HasIndex(x => new { x.UserId, x.Category, x.OccurredAtUtc })
            .HasDatabaseName("ix_contributions_user_cat_time")
            .IsDescending(false, false, true);

        builder.HasIndex(x => new { x.UserId, x.ProjectId })
            .HasDatabaseName("ix_contributions_user_project");

        builder.HasIndex(x => new { x.SourceType, x.SourceKey })
            .HasDatabaseName("ix_contributions_source");

        builder.HasIndex(x => new { x.UserId, x.SourceType, x.SourceKey, x.ContributionType })
            .HasDatabaseName("ux_contributions_user_source_key")
            .IsUnique();

        // Foreign keys
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<Project>()
            .WithMany()
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne<GitRepository>()
            .WithMany()
            .HasForeignKey(x => x.RepositoryId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
