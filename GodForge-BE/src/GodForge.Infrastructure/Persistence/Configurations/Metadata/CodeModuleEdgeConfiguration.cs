using GodForge.Domain.Entities.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Metadata;

public sealed class CodeModuleEdgeConfiguration : IEntityTypeConfiguration<CodeModuleEdge>
{
    public void Configure(EntityTypeBuilder<CodeModuleEdge> builder)
    {
        builder.ToTable("code_module_edges", "metadata");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(e => e.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid").IsRequired();
        builder.Property(e => e.SnapshotId).HasColumnName("snapshot_id").HasColumnType("uuid").IsRequired();
        builder.Property(e => e.MetadataRunId).HasColumnName("metadata_run_id").HasColumnType("uuid").IsRequired();

        builder.Property(e => e.SourceModuleKey).HasColumnName("source_module_key").HasMaxLength(400).IsRequired();
        builder.Property(e => e.TargetModuleKey).HasColumnName("target_module_key").HasMaxLength(400).IsRequired();
        builder.Property(e => e.RelationKind).HasColumnName("relation_kind").HasMaxLength(60).IsRequired();
        builder.Property(e => e.ReferenceCount).HasColumnName("reference_count").IsRequired();
        builder.Property(e => e.FileEdgeCount).HasColumnName("file_edge_count").IsRequired();

        builder.HasIndex(e => new { e.SnapshotId, e.SourceModuleKey, e.TargetModuleKey, e.RelationKind })
            .HasDatabaseName("ux_code_module_edges_snapshot_edge").IsUnique();
        builder.HasIndex(e => new { e.SnapshotId, e.SourceModuleKey }).HasDatabaseName("ix_code_module_edges_snapshot_source");
        builder.HasIndex(e => new { e.SnapshotId, e.TargetModuleKey }).HasDatabaseName("ix_code_module_edges_snapshot_target");
    }
}
