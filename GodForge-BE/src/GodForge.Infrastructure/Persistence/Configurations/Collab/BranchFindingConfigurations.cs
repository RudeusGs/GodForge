using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Repo;
using GodForge.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Collab;

public sealed class FindingOccurrenceConfiguration : IEntityTypeConfiguration<FindingOccurrence>
{
    public void Configure(EntityTypeBuilder<FindingOccurrence> builder)
    {
        builder.ToTable("finding_occurrences", "collab");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.SnapshotId).HasColumnName("snapshot_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.AnalysisRunId).HasColumnName("analysis_run_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.CommitSha).HasColumnName("commit_sha").HasMaxLength(64).IsRequired();
        builder.Property(x => x.BranchName).HasColumnName("branch_name").HasMaxLength(200);
        builder.Property(x => x.StableFindingKey).HasColumnName("stable_finding_key").HasMaxLength(128).IsRequired();
        builder.Property(x => x.RuleCode).HasColumnName("rule_code").HasMaxLength(100).IsRequired();
        builder.Property(x => x.RuleVersion).HasColumnName("rule_version").HasMaxLength(40).IsRequired();
        builder.Property(x => x.RuleSetVersion).HasColumnName("rule_set_version").HasMaxLength(40).IsRequired();
        builder.Property(x => x.Severity).HasColumnName("severity").HasMaxLength(32).IsRequired();
        builder.Property(x => x.Category).HasColumnName("category").HasMaxLength(64).IsRequired();
        builder.Property(x => x.FilePath).HasColumnName("file_path").HasMaxLength(500);
        builder.Property(x => x.NodePath).HasColumnName("node_path").HasMaxLength(500);
        builder.Property(x => x.LineNumber).HasColumnName("line_number");
        builder.Property(x => x.Message).HasColumnName("message").HasColumnType("text").IsRequired();
        builder.Property(x => x.EvidenceJson).HasColumnName("evidence_json").HasColumnType("jsonb");
        builder.Property(x => x.IsSuppressed).HasColumnName("is_suppressed");
        builder.Property(x => x.ObservedAt).HasColumnName("observed_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GitRepository>().WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.AnalysisRunId, x.StableFindingKey }).IsUnique().HasDatabaseName("ux_finding_occurrences_run_key");
        builder.HasIndex(x => new { x.ProjectId, x.StableFindingKey, x.ObservedAt }).HasDatabaseName("ix_finding_occurrences_project_key_time");
        builder.HasIndex(x => new { x.ProjectId, x.CommitSha }).HasDatabaseName("ix_finding_occurrences_project_commit");
    }
}

public sealed class BranchFindingStateConfiguration : IEntityTypeConfiguration<BranchFindingState>
{
    public void Configure(EntityTypeBuilder<BranchFindingState> builder)
    {
        builder.ToTable("branch_finding_states", "collab");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.BranchName).HasColumnName("branch_name").HasMaxLength(200).IsRequired();
        builder.Property(x => x.StableFindingKey).HasColumnName("stable_finding_key").HasMaxLength(128).IsRequired();
        builder.Property(x => x.FindingStateId).HasColumnName("finding_state_id").HasColumnType("uuid");
        builder.Property(x => x.Status).HasColumnName("status").HasCamelCaseEnumConversion().HasMaxLength(32).IsRequired();
        builder.Property(x => x.FirstObservedCommitSha).HasColumnName("first_observed_commit_sha").HasMaxLength(64).IsRequired();
        builder.Property(x => x.LastObservedCommitSha).HasColumnName("last_observed_commit_sha").HasMaxLength(64).IsRequired();
        builder.Property(x => x.LastEvaluatedCommitSha).HasColumnName("last_evaluated_commit_sha").HasMaxLength(64).IsRequired();
        builder.Property(x => x.VerifiedFixedCommitSha).HasColumnName("verified_fixed_commit_sha").HasMaxLength(64);
        builder.Property(x => x.VerifiedRuleSetVersion).HasColumnName("verified_rule_set_version").HasMaxLength(40);
        builder.Property(x => x.FixCommitSha).HasColumnName("fix_commit_sha").HasMaxLength(64);
        builder.Property(x => x.LinkedPullRequestId).HasColumnName("linked_pull_request_id").HasColumnType("uuid");
        builder.Property(x => x.SuppressionScope).HasColumnName("suppression_scope").HasMaxLength(64);
        builder.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(1000);
        builder.Property(x => x.ReappearanceCount).HasColumnName("reappearance_count").HasDefaultValue(0);
        builder.Property(x => x.LastEvaluatedAt).HasColumnName("last_evaluated_at").HasColumnType("timestamptz");
        builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GitRepository>().WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.ProjectId, x.BranchName, x.StableFindingKey }).IsUnique().HasDatabaseName("ux_branch_finding_states_project_branch_key");
        builder.HasIndex(x => new { x.ProjectId, x.BranchName, x.Status }).HasDatabaseName("ix_branch_finding_states_project_branch_status");
    }
}
