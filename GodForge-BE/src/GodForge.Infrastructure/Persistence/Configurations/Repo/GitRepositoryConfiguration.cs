using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Repo;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Repo;

public sealed class GitRepositoryConfiguration : IEntityTypeConfiguration<GitRepository>
{
    public void Configure(EntityTypeBuilder<GitRepository> builder)
    {
        builder.ToTable("repositories", "repo");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id").HasColumnType("uuid");
        builder.Property(r => r.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.Mode).HasColumnName("mode").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(r => r.Provider).HasColumnName("provider").HasConversion<string>().HasMaxLength(50).IsRequired();
        builder.Property(r => r.RemoteUrl).HasColumnName("remote_url").HasMaxLength(800).IsRequired();
        builder.Property(r => r.CloneUrlSanitized).HasColumnName("clone_url_sanitized").HasMaxLength(800).IsRequired();
        builder.Property(r => r.DefaultBranch).HasColumnName("default_branch").HasMaxLength(150).IsRequired();
        builder.Property(r => r.ExternalRepositoryId).HasColumnName("external_repository_id").HasMaxLength(200);
        builder.Property(r => r.HostedRepositoryId).HasColumnName("hosted_repository_id").HasMaxLength(200);
        builder.Property(r => r.HostedName).HasColumnName("hosted_name").HasMaxLength(60);
        builder.Property(r => r.ProvisionIdentity).HasColumnName("provision_identity").HasMaxLength(32);
        builder.Property(r => r.AccessRequestedAt).HasColumnName("access_requested_at");
        builder.Property(r => r.AccessReconciledAt).HasColumnName("access_reconciled_at");
        builder.Property(r => r.AccessErrorCode).HasColumnName("access_error_code").HasMaxLength(100);
        builder.Property(r => r.AccessGeneration).HasColumnName("access_generation").IsConcurrencyToken();
        builder.Property(r => r.AccessConfirmedGeneration).HasColumnName("access_confirmed_generation");
        builder.Property(r => r.WebhookId).HasColumnName("webhook_id");
        builder.Property(r => r.WebhookConfirmedAt).HasColumnName("webhook_confirmed_at");
        builder.Property(r => r.SyncGeneration).HasColumnName("sync_generation").IsConcurrencyToken();
        builder.Property(r => r.ProvisionGeneration).HasColumnName("provision_generation").HasDefaultValue(1L).IsConcurrencyToken();
        builder.HasIndex(r => new { r.Provider, r.HostedRepositoryId }).IsUnique()
            .HasFilter("hosted_repository_id IS NOT NULL").HasDatabaseName("ux_repositories_hosted_identity");
        builder.Property(r => r.WorkspaceKey).HasColumnName("workspace_key").HasMaxLength(200);
        builder.Property(r => r.GitRepositoryStatus).HasColumnName("status").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(r => r.AutoAnalyzeEnabled).HasColumnName("auto_analyze_enabled").IsRequired();
        builder.Property(r => r.LastSyncedAt).HasColumnName("last_synced_at").HasColumnType("timestamptz");
        builder.Property(r => r.RepoSizeBytes).HasColumnName("repo_size_bytes").HasColumnType("bigint");
        builder.Property(r => r.CurrentCommitHash).HasColumnName("current_commit_hash").HasMaxLength(80);
        builder.Property(r => r.LastErrorCode).HasColumnName("last_error_code").HasMaxLength(100);
        builder.Property(r => r.HistoryBackfillStatus).HasColumnName("history_backfill_status").HasMaxLength(32).HasDefaultValue("pending").IsRequired();
        builder.Property(r => r.HistoryLastBackfilledAt).HasColumnName("history_last_backfilled_at").HasColumnType("timestamptz");
        builder.Property(r => r.HistoryCheckpointBranch).HasColumnName("history_checkpoint_branch").HasMaxLength(150);
        builder.Property(r => r.HistoryCheckpointPage).HasColumnName("history_checkpoint_page").HasDefaultValue(0).IsRequired();
        builder.Property(r => r.HistoryIngestedCommitCount).HasColumnName("history_ingested_commit_count").HasDefaultValue(0).IsRequired();
        builder.Property(r => r.HistoryIsComplete).HasColumnName("history_is_complete").HasDefaultValue(false).IsRequired();
        builder.Property(r => r.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(r => r.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(r => r.DeletedAt).HasColumnName("deleted_at").HasColumnType("timestamptz");

        builder.HasOne<Project>()
            .WithMany()
            .HasForeignKey(r => r.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(r => r.ProjectId)
            .HasDatabaseName("ux_repositories_project")
            .IsUnique()
            .HasFilter("deleted_at IS NULL");

        builder.HasIndex(r => new { r.Provider, r.ExternalRepositoryId })
            .HasDatabaseName("ix_repositories_provider_external_id");

        builder.HasIndex(r => new { r.ProjectId, r.GitRepositoryStatus })
            .HasDatabaseName("ix_repositories_project_status");

        builder.HasQueryFilter(r => r.DeletedAt == null);
    }
}
