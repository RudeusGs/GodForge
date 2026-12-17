using GodForge.Domain.Entities.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Metadata;

public sealed class CodeSymbolConfiguration : IEntityTypeConfiguration<CodeSymbol>
{
    public void Configure(EntityTypeBuilder<CodeSymbol> builder)
    {
        builder.ToTable("code_symbols", "metadata");

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasColumnName("id").HasColumnType("uuid");

        builder.Property(s => s.RepositoryId).HasColumnName("repository_id").HasColumnType("uuid").IsRequired();
        builder.Property(s => s.SnapshotId).HasColumnName("snapshot_id").HasColumnType("uuid").IsRequired();
        builder.Property(s => s.MetadataRunId).HasColumnName("metadata_run_id").HasColumnType("uuid").IsRequired();

        builder.Property(s => s.StableSymbolId).HasColumnName("stable_symbol_id").HasMaxLength(255).IsRequired();
        builder.Property(s => s.FilePath).HasColumnName("file_path").HasMaxLength(800).IsRequired();
        builder.Property(s => s.ProjectRootPath).HasColumnName("project_root_path").HasMaxLength(800);
        builder.Property(s => s.SymbolKind).HasColumnName("symbol_kind").HasMaxLength(40).IsRequired();
        builder.Property(s => s.Name).HasColumnName("name").HasMaxLength(255).IsRequired();
        builder.Property(s => s.QualifiedName).HasColumnName("qualified_name").HasMaxLength(600).IsRequired();
        builder.Property(s => s.ParentSymbolId).HasColumnName("parent_symbol_id").HasMaxLength(255);
        builder.Property(s => s.ScopePath).HasColumnName("scope_path").HasMaxLength(600).IsRequired();
        builder.Property(s => s.DeclaredType).HasColumnName("declared_type").HasMaxLength(255);
        builder.Property(s => s.Signature).HasColumnName("signature").HasColumnType("text");

        builder.Property(s => s.DeclarationStartLine).HasColumnName("declaration_start_line").IsRequired();
        builder.Property(s => s.DeclarationStartColumn).HasColumnName("declaration_start_column").IsRequired();
        builder.Property(s => s.DeclarationEndLine).HasColumnName("declaration_end_line").IsRequired();
        builder.Property(s => s.DeclarationEndColumn).HasColumnName("declaration_end_column").IsRequired();
        builder.Property(s => s.IdentifierStartLine).HasColumnName("identifier_start_line").IsRequired();
        builder.Property(s => s.IdentifierStartColumn).HasColumnName("identifier_start_column").IsRequired();
        builder.Property(s => s.IdentifierEndLine).HasColumnName("identifier_end_line").IsRequired();
        builder.Property(s => s.IdentifierEndColumn).HasColumnName("identifier_end_column").IsRequired();

        builder.Property(s => s.IsDefinition).HasColumnName("is_definition").IsRequired();
        builder.Property(s => s.ContainerHash).HasColumnName("container_hash").HasMaxLength(128);
        builder.Property(s => s.ModuleKey).HasColumnName("module_key").HasMaxLength(400);
        builder.Property(s => s.ParserVersion).HasColumnName("parser_version").HasMaxLength(40);

        builder.HasIndex(s => new { s.SnapshotId, s.StableSymbolId }).HasDatabaseName("ux_code_symbols_snapshot_stable_id").IsUnique();
        builder.HasIndex(s => new { s.SnapshotId, s.FilePath }).HasDatabaseName("ix_code_symbols_snapshot_file");
        builder.HasIndex(s => new { s.SnapshotId, s.Name }).HasDatabaseName("ix_code_symbols_snapshot_name");
        builder.HasIndex(s => new { s.SnapshotId, s.QualifiedName }).HasDatabaseName("ix_code_symbols_snapshot_qualified_name");
        builder.HasIndex(s => new { s.SnapshotId, s.SymbolKind }).HasDatabaseName("ix_code_symbols_snapshot_kind");
        builder.HasIndex(s => new { s.SnapshotId, s.ModuleKey }).HasDatabaseName("ix_code_symbols_snapshot_module");
        builder.HasIndex(s => new { s.SnapshotId, s.ParentSymbolId }).HasDatabaseName("ix_code_symbols_snapshot_parent");
    }
}
