using GodForge.Application.Features.AssetVault;
using GodForge.Domain.Entities.Storage;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories;

public sealed class VaultAssetStore(GodForgeDbContext context) : IVaultAssetStore, IRevisionAssetStore
{
    private IQueryable<VaultAsset> ReadableAssets(Guid projectId, Guid actorId, bool hasProjectRole, DateTimeOffset now)
        => context.VaultAssets.AsNoTracking().Where(asset => asset.ProjectId == projectId && asset.DeletedAt == null &&
            (asset.Visibility == "public" || asset.Visibility == "organization" ||
             hasProjectRole && (asset.OwnerUserId == actorId || asset.Visibility == "project" ||
             asset.Visibility == "selected" && context.VaultAssetPermissions.Any(grant => grant.VaultAssetId == asset.Id &&
                 grant.SubjectType == "user" && grant.Permission == "download" && grant.SubjectId == actorId && grant.RevokedAt == null &&
                 (grant.ExpiresAt == null || grant.ExpiresAt > now)))));

    public async Task<IReadOnlyList<AssetManifestEntryDto>> ResolveAsync(Guid projectId, Guid repositoryId, Guid actorId,
        IReadOnlyList<RevisionAssetReference> references, DateTimeOffset now, CancellationToken ct)
    {
        if (references.Count == 0) return [];
        var ids = references.Select(r => r.AssetId).ToArray();
        var numbers = references.Select(r => r.VersionNumber).ToArray();
        var requestedVersions = context.VaultAssetVersions.FromSqlInterpolated($"""
            SELECT v.* FROM storage.vault_asset_versions AS v
            WHERE (v.vault_asset_id, v.version_number) IN (SELECT * FROM unnest({ids}::uuid[], {numbers}::integer[]))
            """).AsNoTracking();

        var versions = await (from asset in ReadableAssets(projectId, actorId, true, now)
                              join version in requestedVersions on asset.Id equals version.VaultAssetId
                              where asset.RepositoryId == repositoryId && version.QuarantineStatus == GodForge.Domain.Enums.VaultAssetQuarantineStatus.Clean
                              select new { asset.Id, version.VersionNumber, version.Sha256Hash, version.CreatedAt })
            .ToDictionaryAsync(v => (v.Id, v.VersionNumber), ct);
        var visible = new List<AssetManifestEntryDto>();
        foreach (var reference in references)
            if (versions.TryGetValue((reference.AssetId, reference.VersionNumber), out var v))
                visible.Add(new("res://" + reference.Path, v.Id, v.VersionNumber, v.Sha256Hash, v.CreatedAt));
        return visible;
    }

    public async Task<(IReadOnlyList<VaultAsset> Items, int Total)> GetReadablePageAsync(Guid projectId, Guid actorId, bool hasProjectRole,
        DateTimeOffset now, string? visibility, string? search, int page, int pageSize, CancellationToken ct)
    {
        var query = ReadableAssets(projectId, actorId, hasProjectRole, now);
        if (!string.IsNullOrWhiteSpace(visibility)) query = query.Where(a => a.Visibility == visibility.Trim().ToLower());
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = PostgresSearch.ContainsPattern(search.Trim());
            query = query.Where(a => EF.Functions.ILike(a.LogicalPath, term, PostgresSearch.LikeEscapeCharacter) ||
                EF.Functions.ILike(a.DisplayName, term, PostgresSearch.LikeEscapeCharacter));
        }
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(a => a.LogicalPath).ThenBy(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return (rows, total);
    }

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
        return await (from asset in context.VaultAssets.AsNoTracking()
                      join version in context.VaultAssetVersions.AsNoTracking()
                          on new { Id = asset.Id, Number = asset.CurrentVersionNumber } equals new { Id = version.VaultAssetId, Number = version.VersionNumber }
                      where ids.Contains(asset.Id)
                      select version).ToDictionaryAsync(v => v.VaultAssetId, ct);
    }
}
