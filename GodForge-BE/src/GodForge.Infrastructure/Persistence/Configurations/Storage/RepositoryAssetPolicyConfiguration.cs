using GodForge.Domain.Entities.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Storage;

public sealed class RepositoryAssetPolicyConfiguration : IEntityTypeConfiguration<RepositoryAssetPolicy>
{
    public void Configure(EntityTypeBuilder<RepositoryAssetPolicy> builder)
    {
        builder.ToTable("repository_asset_policies", "storage");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProjectId).HasColumnName("project_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid").IsRequired();
        builder.Property(x => x.Enabled).HasColumnName("enabled").IsRequired();
        builder.Property(x => x.DefaultVisibility).HasColumnName("default_visibility").HasMaxLength(32).IsRequired();
        builder.Property(x => x.ProtectedPatterns).HasColumnName("protected_patterns").HasMaxLength(8000).IsRequired();
        builder.Property(x => x.ProtectedExtensions).HasColumnName("protected_extensions").HasMaxLength(4000).IsRequired();
        builder.Property(x => x.ExcludedPatterns).HasColumnName("excluded_patterns").HasMaxLength(8000).IsRequired();
        builder.Property(x => x.ServerEnforcementEnabled).HasColumnName("server_enforcement_enabled").IsRequired();
        builder.Property(x => x.EnforcementVerifiedAt).HasColumnName("enforcement_verified_at").HasColumnType("timestamptz");
        builder.Property(x => x.EnforcementErrorCode).HasColumnName("enforcement_error_code").HasMaxLength(100);
        builder.Property(x => x.EnforcementGeneration).HasColumnName("enforcement_generation").HasDefaultValue(1L).IsConcurrencyToken();
        builder.Property(x => x.EnforcementConfirmedGeneration).HasColumnName("enforcement_confirmed_generation");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamptz").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamptz").IsRequired();

        builder.HasOne<GodForge.Domain.Entities.Repo.GitRepository>()
            .WithMany()
            .HasForeignKey(x => x.RepositoryId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.RepositoryId).IsUnique().HasDatabaseName("ux_repository_asset_policies_repository");
        builder.HasIndex(x => x.ProjectId).HasDatabaseName("ix_repository_asset_policies_project");
    }
}
