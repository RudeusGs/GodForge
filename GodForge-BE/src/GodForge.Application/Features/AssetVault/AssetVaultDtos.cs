using GodForge.Application.Common.Models;
using GodForge.Domain.Entities.Storage;

namespace GodForge.Application.Features.AssetVault;

public sealed record VaultAssetVersionDto(
    Guid Id,
    int VersionNumber,
    string Sha256Hash,
    string MimeType,
    long SizeBytes,
    string QuarantineStatus,
    Guid UploadedBy,
    DateTimeOffset CreatedAt);

public sealed record VaultAssetGrantDto(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    string Permission,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt);

public sealed record VaultAssetDto(
    Guid Id,
    Guid ProjectId,
    string LogicalPath,
    string DisplayName,
    string Visibility,
    Guid OwnerUserId,
    int CurrentVersionNumber,
    string Status,
    string? LicenseSpdx,
    string? Description,
    string? LatestSha256,
    string? LatestMimeType,
    long LatestSizeBytes,
    // The quarantine state of the CURRENT version. The client must not guess this:
    // a quarantined version may not be previewed or downloaded, so it has to travel
    // with the asset instead of being re-derived from a field the API never sent.
    string? LatestQuarantineStatus,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record VaultAssetDetailDto(
    VaultAssetDto Asset,
    IReadOnlyList<VaultAssetVersionDto> Versions,
    IReadOnlyList<VaultAssetGrantDto> Grants,
    IReadOnlyList<VaultAssetDownloadAuditDto> RecentDownloads);

public sealed record VaultAssetDownloadAuditDto(
    Guid Id,
    Guid ActorUserId,
    string Outcome,
    string? Reason,
    DateTimeOffset CreatedAt);

public sealed record VaultDownloadUrlDto(
    Guid AssetId,
    int VersionNumber,
    string Sha256Hash,
    string DownloadUrl,
    DateTimeOffset ExpiresAt,
    bool IsExternalSignedUrl);

public sealed record AssetManifestEntryDto(
    string LogicalPath,
    Guid VaultAssetId,
    int VersionNumber,
    string Sha256Hash,
    DateTimeOffset UpdatedAt);

public sealed record AssetManifestValidationDto(
    bool IsValid,
    int TotalEntries,
    IReadOnlyList<string> Errors);

public interface IVaultAssetStore
{
    Task<(IReadOnlyList<VaultAsset> Items, int Total)> GetReadablePageAsync(Guid projectId, Guid actorId, bool hasProjectRole,
        DateTimeOffset now, string? visibility, string? search, int page, int pageSize, CancellationToken ct);
    Task<IReadOnlyList<VaultAsset>> GetProjectAssetsAsync(Guid projectId, CancellationToken ct = default);
    Task<VaultAsset?> GetAssetByIdAsync(Guid projectId, Guid assetId, CancellationToken ct = default);
    Task<VaultAsset?> GetAssetByLogicalPathAsync(Guid projectId, string logicalPath, CancellationToken ct = default);
    Task<IReadOnlyList<VaultAssetVersion>> GetVersionsAsync(Guid vaultAssetId, CancellationToken ct = default);
    Task<IReadOnlyList<VaultAssetPermission>> GetActivePermissionsAsync(Guid vaultAssetId, DateTimeOffset now, CancellationToken ct = default);
    Task<IReadOnlyList<VaultAssetDownloadAudit>> GetRecentDownloadAuditsAsync(Guid vaultAssetId, int limit, CancellationToken ct = default);
    Task<IReadOnlyList<VaultAssetManifestEntry>> GetManifestEntriesAsync(Guid projectId, CancellationToken ct = default);
    Task AddAssetAsync(VaultAsset asset, CancellationToken ct = default);
    Task AddVersionAsync(VaultAssetVersion version, CancellationToken ct = default);
    Task ReplacePermissionsAsync(Guid vaultAssetId, IEnumerable<VaultAssetPermission> permissions, DateTimeOffset now, CancellationToken ct = default);
    Task AddDownloadAuditAsync(VaultAssetDownloadAudit audit, CancellationToken ct = default);
    Task UpsertManifestEntryAsync(Guid projectId, string logicalPath, Guid vaultAssetId, int versionNumber, string sha256Hash, Guid updatedBy, DateTimeOffset now, CancellationToken ct = default);
    Task ReplaceManifestAsync(Guid projectId, IEnumerable<VaultAssetManifestEntry> entries, CancellationToken ct = default);
    Task<bool> HasExplicitGrantAsync(Guid vaultAssetId, Guid userId, DateTimeOffset now, CancellationToken ct = default);
    Task<Dictionary<Guid, VaultAssetVersion>> GetLatestVersionsMapAsync(IEnumerable<Guid> assetIds, CancellationToken ct = default);
}
