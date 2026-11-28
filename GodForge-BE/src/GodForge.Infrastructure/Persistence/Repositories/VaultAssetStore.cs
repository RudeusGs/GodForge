using GodForge.Application.Features.AssetVault;
using GodForge.Domain.Entities.Storage;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories;

public sealed class VaultAssetStore(GodForgeDbContext context) : IVaultAssetStore
{
    public async Task<IReadOnlyList<VaultAsset>> GetProjectAssetsAsync(Guid projectId, CancellationToken ct = default)
        => await context.VaultAssets.AsNoTracking()
            .Where(a => a.ProjectId == projectId && a.DeletedAt == null)
            .OrderBy(a => a.LogicalPath)
            .ToListAsync(ct);

    public Task<VaultAsset?> GetAssetByIdAsync(Guid projectId, Guid assetId, CancellationToken ct = default)
        => context.VaultAssets.FirstOrDefaultAsync(a => a.ProjectId == projectId && a.Id == assetId && a.DeletedAt == null, ct);

    public Task<VaultAsset?> GetAssetByLogicalPathAsync(Guid projectId, string logicalPath, CancellationToken ct = default)
        => context.VaultAssets.FirstOrDefaultAsync(a => a.ProjectId == projectId && a.LogicalPath == logicalPath && a.DeletedAt == null, ct);

    public async Task<IReadOnlyList<VaultAssetVersion>> GetVersionsAsync(Guid vaultAssetId, CancellationToken ct = default)
        => await context.VaultAssetVersions.AsNoTracking()
            .Where(v => v.VaultAssetId == vaultAssetId)
            .OrderByDescending(v => v.VersionNumber)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<VaultAssetPermission>> GetActivePermissionsAsync(Guid vaultAssetId, DateTimeOffset now, CancellationToken ct = default)
        => await context.VaultAssetPermissions.AsNoTracking()
            .Where(p => p.VaultAssetId == vaultAssetId && p.RevokedAt == null && (p.ExpiresAt == null || p.ExpiresAt > now))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<VaultAssetDownloadAudit>> GetRecentDownloadAuditsAsync(Guid vaultAssetId, int limit, CancellationToken ct = default)
        => await context.VaultAssetDownloadAudits.AsNoTracking()
            .Where(a => a.VaultAssetId == vaultAssetId)
            .OrderByDescending(a => a.CreatedAt)
            .Take(limit)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<VaultAssetManifestEntry>> GetManifestEntriesAsync(Guid projectId, CancellationToken ct = default)
        => await context.VaultAssetManifestEntries.AsNoTracking()
            .Where(e => e.ProjectId == projectId)
            .OrderBy(e => e.LogicalPath)
            .ToListAsync(ct);

    public async Task AddAssetAsync(VaultAsset asset, CancellationToken ct = default)
        => await context.VaultAssets.AddAsync(asset, ct);

    public async Task AddVersionAsync(VaultAssetVersion version, CancellationToken ct = default)
        => await context.VaultAssetVersions.AddAsync(version, ct);

    public async Task ReplacePermissionsAsync(Guid vaultAssetId, IEnumerable<VaultAssetPermission> permissions, DateTimeOffset now, CancellationToken ct = default)
    {
        var active = await context.VaultAssetPermissions.Where(p => p.VaultAssetId == vaultAssetId && p.RevokedAt == null).ToListAsync(ct);
        foreach (var p in active) p.Revoke(now);
        await context.VaultAssetPermissions.AddRangeAsync(permissions, ct);
    }

    public async Task AddDownloadAuditAsync(VaultAssetDownloadAudit audit, CancellationToken ct = default)
        => await context.VaultAssetDownloadAudits.AddAsync(audit, ct);

    public async Task UpsertManifestEntryAsync(Guid projectId, string logicalPath, Guid vaultAssetId, int versionNumber, string sha256Hash, Guid updatedBy, DateTimeOffset now, CancellationToken ct = default)
    {
        var existing = await context.VaultAssetManifestEntries.FirstOrDefaultAsync(e => e.ProjectId == projectId && e.LogicalPath == logicalPath, ct);
        if (existing is null)
            await context.VaultAssetManifestEntries.AddAsync(VaultAssetManifestEntry.Create(projectId, logicalPath, vaultAssetId, versionNumber, sha256Hash, updatedBy, now), ct);
        else
            existing.Update(vaultAssetId, versionNumber, sha256Hash, updatedBy, now);
    }

    public async Task ReplaceManifestAsync(Guid projectId, IEnumerable<VaultAssetManifestEntry> entries, CancellationToken ct = default)
    {
        var existing = await context.VaultAssetManifestEntries.Where(e => e.ProjectId == projectId).ToListAsync(ct);
        context.VaultAssetManifestEntries.RemoveRange(existing);
        await context.VaultAssetManifestEntries.AddRangeAsync(entries, ct);
    }

    public Task<bool> HasExplicitGrantAsync(Guid vaultAssetId, Guid userId, DateTimeOffset now, CancellationToken ct = default)
        => context.VaultAssetPermissions.AsNoTracking().AnyAsync(
            p => p.VaultAssetId == vaultAssetId && p.SubjectType == "user" && p.SubjectId == userId &&
                 p.RevokedAt == null && (p.ExpiresAt == null || p.ExpiresAt > now), ct);

    public async Task<Dictionary<Guid, VaultAssetVersion>> GetLatestVersionsMapAsync(IEnumerable<Guid> assetIds, CancellationToken ct = default)
    {
        var ids = assetIds.Distinct().ToList();
        if (ids.Count == 0) return new();
        var versions = await context.VaultAssetVersions.AsNoTracking()
            .Where(v => ids.Contains(v.VaultAssetId))
            .OrderByDescending(v => v.VersionNumber)
            .ToListAsync(ct);
        return versions.GroupBy(v => v.VaultAssetId).ToDictionary(g => g.Key, g => g.First());
    }
}
