using GodForge.Domain.Entities.Repo;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Repo;

public sealed class GitCommitConfiguration : IEntityTypeConfiguration<GitCommit>
{
    public void Configure(EntityTypeBuilder<GitCommit> builder)
    {
        builder.ToTable("git_commits", "repo");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(c => c.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid").IsRequired();
        builder.Property(c => c.Hash).HasColumnName("hash").HasMaxLength(40).IsRequired();
        builder.Property(c => c.TreeHash).HasColumnName("tree_hash").HasMaxLength(40).IsRequired();
        builder.Property(c => c.AuthorName).HasColumnName("author_name").HasMaxLength(255).IsRequired();
        builder.Property(c => c.AuthorEmail).HasColumnName("author_email").HasMaxLength(255).IsRequired();
        builder.Property(c => c.AuthorEmailNormalized).HasColumnName("author_email_normalized").HasMaxLength(255).HasDefaultValue("").IsRequired();
        builder.Property(c => c.ProviderAuthorId).HasColumnName("provider_author_id");
        builder.Property(c => c.ProviderAuthorLogin).HasColumnName("provider_author_login").HasMaxLength(100);
        builder.Property(c => c.ParentCount).HasColumnName("parent_count").HasDefaultValue(0).IsRequired();
        builder.Property(c => c.IsDefaultBranch).HasColumnName("is_default_branch").HasDefaultValue(false).IsRequired();
        builder.Property(c => c.Message).HasColumnName("message").HasColumnType("text").IsRequired();
        builder.Property(c => c.AuthoredAt).HasColumnName("authored_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(c => c.CommittedAt).HasColumnName("committed_at").HasColumnType("timestamptz").IsRequired();

        builder.Property(c => c.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<GitRepository>().WithMany().HasForeignKey(c => c.RepositoryId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(c => new { c.RepositoryId, c.Hash }).HasDatabaseName("ux_git_commits_repo_hash").IsUnique();
        builder.HasIndex(c => new { c.RepositoryId, c.CommittedAt }).HasDatabaseName("ix_git_commits_repo_time").IsDescending(false, true);
        builder.HasIndex(c => new { c.AuthorEmailNormalized, c.AuthoredAt }).HasDatabaseName("ix_git_commits_author_email_norm_time").IsDescending(false, true);
        builder.HasIndex(c => c.ProviderAuthorId).HasDatabaseName("ix_git_commits_provider_author").HasFilter("provider_author_id IS NOT NULL");
    }
}
