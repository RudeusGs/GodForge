using GodForge.Domain.Entities.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Metadata;

public sealed class CodeReferenceConfiguration : IEntityTypeConfiguration<CodeReference>
{
    public void Configure(EntityTypeBuilder<CodeReference> builder)
    {
        builder.ToTable("code_references", "metadata");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(r => r.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.SnapshotId).HasColumnName("snapshot_id").HasColumnType("uuid").IsRequired();
        builder.Property(r => r.MetadataRunId).HasColumnName("metadata_run_id").HasColumnType("uuid").IsRequired();

        builder.Property(r => r.ReferenceId).HasColumnName("reference_id").HasMaxLength(600).IsRequired();
        builder.Property(r => r.SourceFilePath).HasColumnName("source_file_path").HasMaxLength(800).IsRequired();
        builder.Property(r => r.SourceSymbolId).HasColumnName("source_symbol_id").HasMaxLength(255);
        builder.Property(r => r.TargetSymbolId).HasColumnName("target_symbol_id").HasMaxLength(255);
        builder.Property(r => r.TargetFilePath).HasColumnName("target_file_path").HasMaxLength(800);
        builder.Property(r => r.TargetName).HasColumnName("target_name").HasMaxLength(600);
        builder.Property(r => r.ReferenceKind).HasColumnName("reference_kind").HasMaxLength(40).IsRequired();
        builder.Property(r => r.ResolutionStatus).HasColumnName("resolution_status").HasMaxLength(40).IsRequired();
        builder.Property(r => r.EvidenceJson).HasColumnName("evidence").HasColumnType("jsonb");
        builder.Property(r => r.CandidateCount).HasColumnName("candidate_count").IsRequired();

        builder.Property(r => r.RangeStartLine).HasColumnName("range_start_line").IsRequired();
        builder.Property(r => r.RangeStartColumn).HasColumnName("range_start_column").IsRequired();
        builder.Property(r => r.RangeEndLine).HasColumnName("range_end_line").IsRequired();
        builder.Property(r => r.RangeEndColumn).HasColumnName("range_end_column").IsRequired();
        builder.Property(r => r.IdentifierStartLine).HasColumnName("identifier_start_line").IsRequired();
        builder.Property(r => r.IdentifierStartColumn).HasColumnName("identifier_start_column").IsRequired();
        builder.Property(r => r.IdentifierEndLine).HasColumnName("identifier_end_line").IsRequired();
        builder.Property(r => r.IdentifierEndColumn).HasColumnName("identifier_end_column").IsRequired();

        builder.Property(r => r.ModuleKey).HasColumnName("module_key").HasMaxLength(400);
        builder.Property(r => r.ResolverVersion).HasColumnName("resolver_version").HasMaxLength(40);

        builder.HasIndex(r => new { r.SnapshotId, r.ReferenceId }).HasDatabaseName("ux_code_references_snapshot_reference_id").IsUnique();
        builder.HasIndex(r => new { r.SnapshotId, r.SourceFilePath }).HasDatabaseName("ix_code_references_snapshot_source_file");
        builder.HasIndex(r => new { r.SnapshotId, r.TargetSymbolId }).HasDatabaseName("ix_code_references_snapshot_target_symbol");
        builder.HasIndex(r => new { r.SnapshotId, r.SourceSymbolId }).HasDatabaseName("ix_code_references_snapshot_source_symbol");
        builder.HasIndex(r => new { r.SnapshotId, r.ReferenceKind }).HasDatabaseName("ix_code_references_snapshot_kind");
        builder.HasIndex(r => new { r.SnapshotId, r.ResolutionStatus }).HasDatabaseName("ix_code_references_snapshot_status");
        builder.HasIndex(r => new { r.SnapshotId, r.ModuleKey }).HasDatabaseName("ix_code_references_snapshot_module");
        builder.HasIndex(r => new { r.SnapshotId, r.TargetName }).HasDatabaseName("ix_code_references_snapshot_target_name");
    }
}
