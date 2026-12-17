using GodForge.Domain.Entities.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GodForge.Infrastructure.Persistence.Configurations.Storage;

public sealed class VaultAssetConfiguration : IEntityTypeConfiguration<VaultAsset>
{
    public void Configure(EntityTypeBuilder<VaultAsset> builder)
    {
        builder.ToTable("vault_assets", "storage");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.LogicalPath).HasMaxLength(500).IsRequired();
        builder.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Visibility).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.LicenseSpdx).HasMaxLength(100);
        builder.Property(x => x.Description).HasMaxLength(1000);
        builder.HasOne<GodForge.Domain.Entities.Repo.GitRepository>().WithMany().HasForeignKey(x => x.RepositoryId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasIndex(x => new { x.ProjectId, x.LogicalPath }).IsUnique().HasFilter("deleted_at IS NULL");
        builder.HasIndex(x => new { x.ProjectId, x.Visibility });
    }
}

public sealed class VaultAssetVersionConfiguration : IEntityTypeConfiguration<VaultAssetVersion>
{
    public void Configure(EntityTypeBuilder<VaultAssetVersion> builder)
    {
        builder.ToTable("vault_asset_versions", "storage");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ObjectKey).HasMaxLength(500).IsRequired();
        builder.Property(x => x.Sha256Hash).HasMaxLength(64).IsRequired();
        builder.Property(x => x.MimeType).HasMaxLength(150).IsRequired();
        builder.Property(x => x.QuarantineStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasIndex(x => new { x.VaultAssetId, x.VersionNumber }).IsUnique();
        builder.HasIndex(x => x.Sha256Hash);
    }
}

public sealed class VaultAssetPermissionConfiguration : IEntityTypeConfiguration<VaultAssetPermission>
{
    public void Configure(EntityTypeBuilder<VaultAssetPermission> builder)
    {
        builder.ToTable("vault_asset_permissions", "storage");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.SubjectType).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Permission).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => new { x.VaultAssetId, x.SubjectType, x.SubjectId });
    }
}

public sealed class VaultAssetManifestEntryConfiguration : IEntityTypeConfiguration<VaultAssetManifestEntry>
{
    public void Configure(EntityTypeBuilder<VaultAssetManifestEntry> builder)
    {
        builder.ToTable("vault_asset_manifests", "storage");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.LogicalPath).HasMaxLength(500).IsRequired();
        builder.Property(x => x.Sha256Hash).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => new { x.ProjectId, x.LogicalPath }).IsUnique();
    }
}

public sealed class VaultAssetDownloadAuditConfiguration : IEntityTypeConfiguration<VaultAssetDownloadAudit>
{
    public void Configure(EntityTypeBuilder<VaultAssetDownloadAudit> builder)
    {
        builder.ToTable("vault_asset_download_audits", "storage");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Outcome).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Reason).HasMaxLength(200);
        builder.HasIndex(x => new { x.VaultAssetId, x.CreatedAt });
        builder.HasIndex(x => new { x.ProjectId, x.CreatedAt });
    }
}
