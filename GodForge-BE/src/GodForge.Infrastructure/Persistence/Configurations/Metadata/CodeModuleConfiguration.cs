using GodForge.Domain.Entities.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Metadata;

public sealed class CodeModuleConfiguration : IEntityTypeConfiguration<CodeModule>
{
    public void Configure(EntityTypeBuilder<CodeModule> builder)
    {
        builder.ToTable("code_modules", "metadata");

        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(m => m.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid").IsRequired();
        builder.Property(m => m.SnapshotId).HasColumnName("snapshot_id").HasColumnType("uuid").IsRequired();
        builder.Property(m => m.MetadataRunId).HasColumnName("metadata_run_id").HasColumnType("uuid").IsRequired();

        builder.Property(m => m.ModuleKey).HasColumnName("module_key").HasMaxLength(400).IsRequired();
        builder.Property(m => m.Label).HasColumnName("label").HasMaxLength(255).IsRequired();
        builder.Property(m => m.DetectionBasis).HasColumnName("detection_basis").HasMaxLength(80).IsRequired();
        builder.Property(m => m.FileCount).HasColumnName("file_count").IsRequired();
        builder.Property(m => m.SceneCount).HasColumnName("scene_count").IsRequired();
        builder.Property(m => m.ScriptCount).HasColumnName("script_count").IsRequired();
        builder.Property(m => m.ResourceCount).HasColumnName("resource_count").IsRequired();
        builder.Property(m => m.AssetCount).HasColumnName("asset_count").IsRequired();
        builder.Property(m => m.SymbolCount).HasColumnName("symbol_count").IsRequired();
        builder.Property(m => m.ReferenceCount).HasColumnName("reference_count").IsRequired();
        builder.Property(m => m.ProjectRootPath).HasColumnName("project_root_path").HasMaxLength(800);

        builder.HasIndex(m => new { m.SnapshotId, m.ModuleKey }).HasDatabaseName("ux_code_modules_snapshot_module_key").IsUnique();
        builder.HasIndex(m => new { m.SnapshotId, m.Label }).HasDatabaseName("ix_code_modules_snapshot_label");
    }
}
