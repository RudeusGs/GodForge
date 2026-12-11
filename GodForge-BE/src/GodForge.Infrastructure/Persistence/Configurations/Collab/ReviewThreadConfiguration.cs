using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Repo;
using GodForge.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Collab;

public sealed class ReviewThreadConfiguration : IEntityTypeConfiguration<ReviewThread>
{
    public void Configure(EntityTypeBuilder<ReviewThread> builder)
    {
        builder.ToTable("review_threads", "collab");

        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(t => t.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(t => t.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid");
        builder.Property(t => t.TargetId).HasColumnName("target_id").HasMaxLength(200).IsRequired();
        builder.Property(t => t.ContextType).HasColumnName("context_type").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(t => t.Title).HasColumnName("title").HasMaxLength(240);
        builder.Property(t => t.BranchName).HasColumnName("branch_name").HasMaxLength(200);
        builder.Property(t => t.CommitSha).HasColumnName("commit_sha").HasMaxLength(64);
        builder.Property(t => t.FilePath).HasColumnName("file_path").HasMaxLength(500);
        builder.Property(t => t.StartLine).HasColumnName("start_line");
        builder.Property(t => t.EndLine).HasColumnName("end_line");
        builder.Property(t => t.StartColumn).HasColumnName("start_column");
        builder.Property(t => t.EndColumn).HasColumnName("end_column");
        builder.Property(t => t.DiffSide).HasColumnName("diff_side").HasMaxLength(16);
        builder.Property(t => t.ContextSnippet).HasColumnName("context_snippet").HasColumnType("text");
        builder.Property(t => t.ContextFingerprint).HasColumnName("context_fingerprint").HasMaxLength(128);
        builder.Property(t => t.PullRequestId).HasColumnName("pull_request_id").HasColumnType("uuid");
        builder.Property(t => t.ReviewRevisionSha).HasColumnName("review_revision_sha").HasMaxLength(64);
        builder.Property(t => t.AnchorStatus).HasColumnName("anchor_status").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(t => t.Status).HasColumnName("status").HasCamelCaseEnumConversion().HasMaxLength(30).IsRequired();
        builder.Property(t => t.CreatedBy).HasColumnName("created_by").HasColumnType("uuid").IsRequired();
        builder.Property(t => t.ResolvedBy).HasColumnName("resolved_by").HasColumnType("uuid");
        builder.Property(t => t.ResolvedAt).HasColumnName("resolved_at").HasColumnType("timestamptz");
        builder.Property(t => t.ReopenedBy).HasColumnName("reopened_by").HasColumnType("uuid");
        builder.Property(t => t.ReopenedAt).HasColumnName("reopened_at").HasColumnType("timestamptz");
        builder.Property(t => t.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1);

        builder.Property(t => t.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(t => t.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(t => t.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GitRepository>().WithMany().HasForeignKey(t => t.RepositoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.CreatedBy).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(t => new { t.RepositoryId, t.TargetId }).HasDatabaseName("ix_review_threads_target");
        builder.HasIndex(t => new { t.ProjectId, t.ContextType, t.Status }).HasDatabaseName("ix_review_threads_project_context");
        builder.HasIndex(t => new { t.ProjectId, t.PullRequestId }).HasDatabaseName("ix_review_threads_project_pr");
        builder.HasIndex(t => new { t.ProjectId, t.CommitSha, t.FilePath }).HasDatabaseName("ix_review_threads_project_commit_file");
    }
}

public sealed class ReviewAnchorMappingConfiguration : IEntityTypeConfiguration<ReviewAnchorMapping>
{
    public void Configure(EntityTypeBuilder<ReviewAnchorMapping> builder)
    {
        builder.ToTable("review_anchor_mappings", "collab");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ThreadId).HasColumnName("thread_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.TargetCommitSha).HasColumnName("target_commit_sha").HasMaxLength(64).IsRequired();
        builder.Property(x => x.MappedFilePath).HasColumnName("mapped_file_path").HasMaxLength(500);
        builder.Property(x => x.MappedStartLine).HasColumnName("mapped_start_line");
        builder.Property(x => x.MappedEndLine).HasColumnName("mapped_end_line");
        builder.Property(x => x.MappingStatus).HasColumnName("mapping_status").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Explanation).HasColumnName("explanation").HasMaxLength(500).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<ReviewThread>().WithMany().HasForeignKey(x => x.ThreadId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ThreadId, x.TargetCommitSha }).IsUnique().HasDatabaseName("ux_review_anchor_mappings_thread_commit");
    }
}
