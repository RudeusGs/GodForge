using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using MediatR;

namespace GodForge.Application.Features.AssetVault;

public static class VaultAccessPolicy
{
    public static async Task<bool> CanReadAssetAsync(
        VaultAsset asset,
        Guid userId,
        ProjectRole? projectRole,
        bool isActiveOrgMember,
        IVaultAssetStore store,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (asset.DeletedAt is not null || asset.Status == VaultAssetStatus.Deleted)
            return false;

        if (asset.OwnerUserId == userId || projectRole is ProjectRole.ProjectOwner or ProjectRole.Maintainer)
            return true;

        return asset.Visibility switch
        {
            "public" => projectRole is not null || isActiveOrgMember,
            "project" => projectRole is not null,
            "organization" => isActiveOrgMember,
            "owner" => asset.OwnerUserId == userId,
            "selected" => await store.HasExplicitGrantAsync(asset.Id, userId, now, ct),
            _ => false
        };
    }

    public static bool IsAllowedAssetType(string fileName, string contentType, ReadOnlySpan<byte> headerBytes, out string normalizedMime, out bool quarantine)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        quarantine = false;
        normalizedMime = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType.Trim().ToLowerInvariant();

        // Reject executable/script uploads in Asset Vault
        if (ext is ".exe" or ".dll" or ".so" or ".dylib" or ".bat" or ".cmd" or ".ps1" or ".sh" or ".msi")
            return false;

        // Check MZ (PE) or ELF magic bytes
        if (headerBytes.Length >= 2 && headerBytes[0] == 0x4D && headerBytes[1] == 0x5A)
            return false;
        if (headerBytes.Length >= 4 && headerBytes[0] == 0x7F && headerBytes[1] == (byte)'E' && headerBytes[2] == (byte)'L' && headerBytes[3] == (byte)'F')
            return false;

        // Magic-byte validation for common Godot assets
        if (ext == ".png")
        {
            normalizedMime = "image/png";
            if (headerBytes.Length >= 8 && !(headerBytes[0] == 0x89 && headerBytes[1] == 0x50 && headerBytes[2] == 0x4E && headerBytes[3] == 0x47))
                quarantine = true;
        }
        else if (ext is ".jpg" or ".jpeg")
        {
            normalizedMime = "image/jpeg";
            if (headerBytes.Length >= 2 && !(headerBytes[0] == 0xFF && headerBytes[1] == 0xD8))
                quarantine = true;
        }
        else if (ext == ".wav") normalizedMime = "audio/wav";
        else if (ext == ".ogg") normalizedMime = "audio/ogg";
        else if (ext == ".mp3") normalizedMime = "audio/mpeg";
        else if (ext == ".glb") normalizedMime = "model/gltf-binary";
        else if (ext == ".gltf") normalizedMime = "model/gltf+json";
        else if (ext == ".svg") normalizedMime = "image/svg+xml";
        else if (ext == ".webp") normalizedMime = "image/webp";
        else if (ext is ".ttf" or ".otf") normalizedMime = "font/ttf";
        else if (ext == ".json") normalizedMime = "application/json";
        else if (ext is ".tres" or ".tscn" or ".gdshader") normalizedMime = "text/plain";

        return true;
    }
}

public sealed record ListVaultAssetsQuery(Guid ProjectId, Guid ActorId, string? Visibility, string? Search, int Page, int PageSize)
    : IRequest<Result<PagedResult<VaultAssetDto>>>;

public sealed class ListVaultAssetsQueryHandler(
    IVaultAssetStore store,
    IProjectRepository projects,
    IProjectMemberRepository projectMembers,
    IOrganizationMemberRepository orgMembers,
    IClock clock) : IRequestHandler<ListVaultAssetsQuery, Result<PagedResult<VaultAssetDto>>>
{
    public async Task<Result<PagedResult<VaultAssetDto>>> Handle(ListVaultAssetsQuery r, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(r.ProjectId, ct);
        if (project is null || project.DeletedAt is not null || project.Status is ProjectStatus.Deleted or ProjectStatus.Deleting)
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");

        var isOrgActive = await orgMembers.IsActiveAsync(project.OrganizationId, r.ActorId, ct);
        var membership = isOrgActive ? await projectMembers.GetMembershipAsync(r.ProjectId, r.ActorId, ct) : null;
        if (!isOrgActive) return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");

        var now = clock.UtcNow;
        var all = await store.GetProjectAssetsAsync(r.ProjectId, ct);
        var visible = new List<VaultAsset>();
        foreach (var asset in all)
        {
            if (await VaultAccessPolicy.CanReadAssetAsync(asset, r.ActorId, membership?.Role, isOrgActive, store, now, ct))
                visible.Add(asset);
        }

        IEnumerable<VaultAsset> filtered = visible;
        if (!string.IsNullOrWhiteSpace(r.Visibility))
            filtered = filtered.Where(a => a.Visibility.Equals(r.Visibility.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(r.Search))
        {
            var term = r.Search.Trim();
            filtered = filtered.Where(a => a.LogicalPath.Contains(term, StringComparison.OrdinalIgnoreCase) || a.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        var list = filtered.OrderBy(a => a.LogicalPath, StringComparer.Ordinal).ToList();
        var page = Math.Max(1, r.Page);
        var pageSize = Math.Clamp(r.PageSize, 1, 100);
        var pageItems = list.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        var latestMap = await store.GetLatestVersionsMapAsync(pageItems.Select(a => a.Id), ct);

        var dtos = pageItems.Select(a =>
        {
            latestMap.TryGetValue(a.Id, out var ver);
            return new VaultAssetDto(
                a.Id, a.ProjectId, a.LogicalPath, a.DisplayName, a.Visibility, a.OwnerUserId,
                a.CurrentVersionNumber, a.Status.ToString(), a.LicenseSpdx, a.Description,
                ver?.Sha256Hash, ver?.MimeType, ver?.SizeBytes ?? 0, a.Version, a.CreatedAt, a.UpdatedAt);
        }).ToList();

        return new PagedResult<VaultAssetDto>(dtos, page, pageSize, list.Count);
    }
}

public sealed record GetVaultAssetDetailQuery(Guid ProjectId, Guid AssetId, Guid ActorId) : IRequest<Result<VaultAssetDetailDto>>;

public sealed class GetVaultAssetDetailQueryHandler(
    IVaultAssetStore store,
    IProjectRepository projects,
    IProjectMemberRepository projectMembers,
    IOrganizationMemberRepository orgMembers,
    IClock clock) : IRequestHandler<GetVaultAssetDetailQuery, Result<VaultAssetDetailDto>>
{
    public async Task<Result<VaultAssetDetailDto>> Handle(GetVaultAssetDetailQuery r, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(r.ProjectId, ct);
        if (project is null || project.DeletedAt is not null) return ApplicationError.NotFound("ASSET_NOT_FOUND", "Asset was not found.");
        var isOrgActive = await orgMembers.IsActiveAsync(project.OrganizationId, r.ActorId, ct);
        var membership = isOrgActive ? await projectMembers.GetMembershipAsync(r.ProjectId, r.ActorId, ct) : null;
        var asset = await store.GetAssetByIdAsync(r.ProjectId, r.AssetId, ct);
        if (asset is null || !isOrgActive || !await VaultAccessPolicy.CanReadAssetAsync(asset, r.ActorId, membership?.Role, isOrgActive, store, clock.UtcNow, ct))
            return ApplicationError.NotFound("ASSET_NOT_FOUND", "Asset was not found.");

        var versions = await store.GetVersionsAsync(asset.Id, ct);
        var latest = versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault();
        var grants = await store.GetActivePermissionsAsync(asset.Id, clock.UtcNow, ct);
        var audits = await store.GetRecentDownloadAuditsAsync(asset.Id, 25, ct);

        var dto = new VaultAssetDto(
            asset.Id, asset.ProjectId, asset.LogicalPath, asset.DisplayName, asset.Visibility, asset.OwnerUserId,
            asset.CurrentVersionNumber, asset.Status.ToString(), asset.LicenseSpdx, asset.Description,
            latest?.Sha256Hash, latest?.MimeType, latest?.SizeBytes ?? 0, asset.Version, asset.CreatedAt, asset.UpdatedAt);

        return new VaultAssetDetailDto(
            dto,
            versions.Select(v => new VaultAssetVersionDto(v.Id, v.VersionNumber, v.Sha256Hash, v.MimeType, v.SizeBytes, v.QuarantineStatus.ToString(), v.UploadedBy, v.CreatedAt)).ToList(),
            grants.Select(g => new VaultAssetGrantDto(g.Id, g.SubjectType, g.SubjectId, g.Permission, g.ExpiresAt, g.CreatedAt)).ToList(),
            audits.Select(a => new VaultAssetDownloadAuditDto(a.Id, a.ActorUserId, a.Outcome, a.Reason, a.CreatedAt)).ToList());
    }
}

public sealed record UploadVaultAssetCommand(
    Guid ProjectId,
    Guid ActorId,
    string LogicalPath,
    string DisplayName,
    string Visibility,
    string? LicenseSpdx,
    string? Description,
    string FileName,
    string ContentType,
    byte[] Content,
    string CorrelationId) : IRequest<Result<VaultAssetDto>>;

public sealed class UploadVaultAssetCommandHandler(
    IVaultAssetStore store,
    IObjectStorageService storage,
    IAuthorizationService auth,
    IAuditWriter audit,
    IActivityWriter activity,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<UploadVaultAssetCommand, Result<VaultAssetDto>>
{
    private const long MaxAssetBytes = 50 * 1024 * 1024; // 50 MiB per asset

    public async Task<Result<VaultAssetDto>> Handle(UploadVaultAssetCommand r, CancellationToken ct)
    {
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.ProjectsRead, ct))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        if (!await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AssetsUpload, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to upload assets to this project.");

        if (r.Content.Length == 0 || r.Content.LongLength > MaxAssetBytes)
            return ApplicationError.Validation("ASSET_SIZE_LIMIT_EXCEEDED", "Asset size must be between 1 byte and 50 MiB.");

        var logicalPath = NormalizeLogicalPath(r.LogicalPath);
        if (logicalPath is null)
            return ApplicationError.Validation("VALIDATION_ERROR", "Logical path must be a valid project-relative res:// path without traversal.");

        if (!VaultAccessPolicy.IsAllowedAssetType(r.FileName, r.ContentType, r.Content.AsSpan(0, Math.Min(16, r.Content.Length)), out var mime, out var quarantine))
            return ApplicationError.Validation("ASSET_TYPE_INVALID", "Executable or disallowed binary files cannot be uploaded to Asset Vault.");

        string visibility;
        try { visibility = VaultAsset.NormalizeVisibility(r.Visibility); }
        catch (ArgumentException ex) { return ApplicationError.Validation("VALIDATION_ERROR", ex.Message); }

        var now = clock.UtcNow;
        var existing = await store.GetAssetByLogicalPathAsync(r.ProjectId, logicalPath, ct);
        VaultAsset asset;
        if (existing is null)
        {
            asset = VaultAsset.Create(r.ProjectId, logicalPath, string.IsNullOrWhiteSpace(r.DisplayName) ? Path.GetFileName(logicalPath) : r.DisplayName, visibility, r.ActorId, r.LicenseSpdx, r.Description, now);
            await store.AddAssetAsync(asset, ct);
        }
        else
        {
            asset = existing;
        }

        var nextVersion = asset.CurrentVersionNumber + 1;
        var objectKey = $"projects/{r.ProjectId:N}/assets/{asset.Id:N}/v{nextVersion}/{Path.GetFileName(r.FileName)}";
        using var stream = new MemoryStream(r.Content, writable: false);
        var stored = await storage.PutObjectAsync(objectKey, stream, mime, ct);

        var qStatus = quarantine ? VaultAssetQuarantineStatus.Quarantined : VaultAssetQuarantineStatus.Clean;
        var version = VaultAssetVersion.Create(asset.Id, nextVersion, stored.ObjectKey, stored.Sha256Hash, mime, stored.SizeBytes, qStatus, r.ActorId, now);
        await store.AddVersionAsync(version, ct);
        asset.AdvanceVersion(nextVersion, quarantine ? VaultAssetStatus.Quarantined : VaultAssetStatus.Active, now);
        await store.UpsertManifestEntryAsync(r.ProjectId, logicalPath, asset.Id, nextVersion, stored.Sha256Hash, r.ActorId, now, ct);

        await audit.WriteAuditAsync(r.ActorId, r.ProjectId, "vault.asset_uploaded", "vault_asset", asset.Id, "succeeded",
            new { logicalPath, version = nextVersion, visibility = asset.Visibility, sha256 = stored.Sha256Hash, quarantine }, ct);
        await activity.WriteAsync(r.ProjectId, r.ActorId, "vault.asset_uploaded", "vault_asset", asset.Id.ToString(), ActivityStatus.Succeeded, r.CorrelationId, null, ct);
        await unitOfWork.SaveChangesAsync(ct);

        return new VaultAssetDto(
            asset.Id, asset.ProjectId, asset.LogicalPath, asset.DisplayName, asset.Visibility, asset.OwnerUserId,
            asset.CurrentVersionNumber, asset.Status.ToString(), asset.LicenseSpdx, asset.Description,
            stored.Sha256Hash, mime, stored.SizeBytes, asset.Version, asset.CreatedAt, asset.UpdatedAt);
    }

    private static string? NormalizeLogicalPath(string path)
    {
        var p = (path ?? string.Empty).Trim().Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(p) || p.Contains("..", StringComparison.Ordinal) || p.Length > 480) return null;
        if (!p.StartsWith("res://", StringComparison.Ordinal)) p = "res://" + p.TrimStart('/');
        return p;
    }
}

public sealed record UpdateVaultAssetPolicyCommand(
    Guid ProjectId,
    Guid AssetId,
    Guid ActorId,
    string Visibility,
    string? LicenseSpdx,
    string? Description,
    IReadOnlyList<Guid>? GrantedUserIds,
    string CorrelationId) : IRequest<Result<VaultAssetDto>>;

public sealed class UpdateVaultAssetPolicyCommandHandler(
    IVaultAssetStore store,
    IAuthorizationService auth,
    IAuditWriter audit,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<UpdateVaultAssetPolicyCommand, Result<VaultAssetDto>>
{
    public async Task<Result<VaultAssetDto>> Handle(UpdateVaultAssetPolicyCommand r, CancellationToken ct)
    {
        var asset = await store.GetAssetByIdAsync(r.ProjectId, r.AssetId, ct);
        if (asset is null || asset.DeletedAt is not null)
            return ApplicationError.NotFound("ASSET_NOT_FOUND", "Asset was not found.");

        var canManage = await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AssetsManagePolicy, ct) || asset.OwnerUserId == r.ActorId;
        if (!canManage)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to manage asset policies.");

        var now = clock.UtcNow;
        try { asset.UpdatePolicy(r.Visibility, r.LicenseSpdx, r.Description, now); }
        catch (ArgumentException ex) { return ApplicationError.Validation("VALIDATION_ERROR", ex.Message); }

        if (r.GrantedUserIds is not null)
        {
            var grants = r.GrantedUserIds.Distinct().Select(uid =>
                VaultAssetPermission.Create(asset.Id, "user", uid, "download", r.ActorId, null, now));
            await store.ReplacePermissionsAsync(asset.Id, grants, now, ct);
        }

        await audit.WriteAuditAsync(r.ActorId, r.ProjectId, "vault.policy_updated", "vault_asset", asset.Id, "succeeded",
            new { asset.Visibility, grantCount = r.GrantedUserIds?.Count ?? 0 }, ct);
        await unitOfWork.SaveChangesAsync(ct);

        var latest = (await store.GetVersionsAsync(asset.Id, ct)).OrderByDescending(v => v.VersionNumber).FirstOrDefault();
        return new VaultAssetDto(
            asset.Id, asset.ProjectId, asset.LogicalPath, asset.DisplayName, asset.Visibility, asset.OwnerUserId,
            asset.CurrentVersionNumber, asset.Status.ToString(), asset.LicenseSpdx, asset.Description,
            latest?.Sha256Hash, latest?.MimeType, latest?.SizeBytes ?? 0, asset.Version, asset.CreatedAt, asset.UpdatedAt);
    }
}

public sealed record RequestVaultAssetDownloadCommand(Guid ProjectId, Guid AssetId, int? VersionNumber, Guid ActorId, string FallbackDownloadUrl)
    : IRequest<Result<VaultDownloadUrlDto>>;

public sealed class RequestVaultAssetDownloadCommandHandler(
    IVaultAssetStore store,
    IObjectStorageService storage,
    IProjectRepository projects,
    IProjectMemberRepository projectMembers,
    IOrganizationMemberRepository orgMembers,
    IAuditWriter audit,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<RequestVaultAssetDownloadCommand, Result<VaultDownloadUrlDto>>
{
    public async Task<Result<VaultDownloadUrlDto>> Handle(RequestVaultAssetDownloadCommand r, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(r.ProjectId, ct);
        if (project is null || project.DeletedAt is not null)
            return ApplicationError.NotFound("ASSET_NOT_FOUND", "Asset was not found.");

        var now = clock.UtcNow;
        var isOrgActive = await orgMembers.IsActiveAsync(project.OrganizationId, r.ActorId, ct);
        var membership = isOrgActive ? await projectMembers.GetMembershipAsync(r.ProjectId, r.ActorId, ct) : null;
        var asset = await store.GetAssetByIdAsync(r.ProjectId, r.AssetId, ct);
        if (asset is null || asset.DeletedAt is not null)
            return ApplicationError.NotFound("ASSET_NOT_FOUND", "Asset was not found.");

        var versions = await store.GetVersionsAsync(asset.Id, ct);
        var version = r.VersionNumber.HasValue
            ? versions.FirstOrDefault(v => v.VersionNumber == r.VersionNumber.Value)
            : versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault();
        if (version is null)
            return ApplicationError.NotFound("ASSET_VERSION_NOT_FOUND", "Asset version was not found.");

        if (!isOrgActive || !await VaultAccessPolicy.CanReadAssetAsync(asset, r.ActorId, membership?.Role, isOrgActive, store, now, ct))
        {
            await store.AddDownloadAuditAsync(VaultAssetDownloadAudit.Create(asset.Id, version.Id, r.ProjectId, r.ActorId, "denied", "ASSET_PERMISSION_DENIED", now), ct);
            await audit.WriteAuditAsync(r.ActorId, r.ProjectId, "vault.download_denied", "vault_asset", asset.Id, "denied", new { version = version.VersionNumber }, ct);
            await unitOfWork.SaveChangesAsync(ct);
            return ApplicationError.NotFound("ASSET_PERMISSION_DENIED", "You do not have permission to download this protected asset.");
        }

        if (version.QuarantineStatus != VaultAssetQuarantineStatus.Clean)
            return ApplicationError.Conflict("ASSET_QUARANTINED", "This asset version is quarantined and cannot be downloaded.");

        var signed = storage.CreateSignedDownloadUrl(version.ObjectKey, r.FallbackDownloadUrl);
        await store.AddDownloadAuditAsync(VaultAssetDownloadAudit.Create(asset.Id, version.Id, r.ProjectId, r.ActorId, "allowed", null, now), ct);
        await audit.WriteAuditAsync(r.ActorId, r.ProjectId, "vault.download_issued", "vault_asset", asset.Id, "succeeded", new { version = version.VersionNumber, signed.ExpiresAt }, ct);
        await unitOfWork.SaveChangesAsync(ct);

        return new VaultDownloadUrlDto(asset.Id, version.VersionNumber, version.Sha256Hash, signed.DownloadUrl, signed.ExpiresAt, signed.IsExternalSignedUrl);
    }
}

public sealed record GetAssetManifestQuery(Guid ProjectId, Guid ActorId) : IRequest<Result<IReadOnlyList<AssetManifestEntryDto>>>;

public sealed class GetAssetManifestQueryHandler(
    IVaultAssetStore store,
    IProjectRepository projects,
    IProjectMemberRepository projectMembers,
    IOrganizationMemberRepository orgMembers,
    IClock clock) : IRequestHandler<GetAssetManifestQuery, Result<IReadOnlyList<AssetManifestEntryDto>>>
{
    public async Task<Result<IReadOnlyList<AssetManifestEntryDto>>> Handle(GetAssetManifestQuery r, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(r.ProjectId, ct);
        if (project is null || project.DeletedAt is not null || project.Status is ProjectStatus.Deleted or ProjectStatus.Deleting)
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");

        var isOrgActive = await orgMembers.IsActiveAsync(project.OrganizationId, r.ActorId, ct);
        if (!isOrgActive)
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        var membership = await projectMembers.GetMembershipAsync(r.ProjectId, r.ActorId, ct);

        var now = clock.UtcNow;
        var entries = await store.GetManifestEntriesAsync(r.ProjectId, ct);
        var assetsById = (await store.GetProjectAssetsAsync(r.ProjectId, ct)).ToDictionary(a => a.Id);
        var visible = new List<AssetManifestEntryDto>();
        foreach (var e in entries)
        {
            if (assetsById.TryGetValue(e.VaultAssetId, out var asset) &&
                await VaultAccessPolicy.CanReadAssetAsync(asset, r.ActorId, membership?.Role, isOrgActive, store, now, ct))
            {
                visible.Add(new AssetManifestEntryDto(e.LogicalPath, e.VaultAssetId, e.VersionNumber, e.Sha256Hash, e.UpdatedAt));
            }
        }
        return visible;
    }
}

public sealed record ValidateAssetManifestCommand(Guid ProjectId, Guid ActorId) : IRequest<Result<AssetManifestValidationDto>>;

public sealed class ValidateAssetManifestCommandHandler(
    IVaultAssetStore store,
    IProjectRepository projects,
    IProjectMemberRepository projectMembers,
    IOrganizationMemberRepository orgMembers,
    IClock clock) : IRequestHandler<ValidateAssetManifestCommand, Result<AssetManifestValidationDto>>
{
    public async Task<Result<AssetManifestValidationDto>> Handle(ValidateAssetManifestCommand r, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(r.ProjectId, ct);
        if (project is null || project.DeletedAt is not null || project.Status is ProjectStatus.Deleted or ProjectStatus.Deleting)
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");

        var isOrgActive = await orgMembers.IsActiveAsync(project.OrganizationId, r.ActorId, ct);
        if (!isOrgActive)
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");
        var membership = await projectMembers.GetMembershipAsync(r.ProjectId, r.ActorId, ct);

        var now = clock.UtcNow;
        var entries = await store.GetManifestEntriesAsync(r.ProjectId, ct);
        var errors = new List<string>();
        var checkedCount = 0;
        foreach (var entry in entries)
        {
            var asset = await store.GetAssetByIdAsync(r.ProjectId, entry.VaultAssetId, ct);
            if (asset is null || asset.DeletedAt is not null)
            {
                if (membership?.Role is ProjectRole.ProjectOwner or ProjectRole.Maintainer)
                {
                    checkedCount++;
                    errors.Add($"{entry.LogicalPath}: Referenced asset '{entry.VaultAssetId}' does not exist.");
                }
                continue;
            }
            if (!await VaultAccessPolicy.CanReadAssetAsync(asset, r.ActorId, membership?.Role, isOrgActive, store, now, ct))
                continue;

            checkedCount++;
            var versions = await store.GetVersionsAsync(asset.Id, ct);
            var version = versions.FirstOrDefault(v => v.VersionNumber == entry.VersionNumber);
            if (version is null)
                errors.Add($"{entry.LogicalPath}: Version {entry.VersionNumber} does not exist.");
            else if (!string.Equals(version.Sha256Hash, entry.Sha256Hash, StringComparison.OrdinalIgnoreCase))
                errors.Add($"{entry.LogicalPath}: SHA-256 mismatch (manifest {entry.Sha256Hash[..12]} vs stored {version.Sha256Hash[..12]}).");
            else if (version.QuarantineStatus != VaultAssetQuarantineStatus.Clean)
                errors.Add($"{entry.LogicalPath}: Asset version is quarantined.");
        }

        return new AssetManifestValidationDto(errors.Count == 0, checkedCount, errors);
    }
}

public sealed record DeleteVaultAssetCommand(Guid ProjectId, Guid AssetId, Guid ActorId) : IRequest<Result>;

public sealed class DeleteVaultAssetCommandHandler(
    IVaultAssetStore store,
    IAuthorizationService auth,
    IAuditWriter audit,
    IUnitOfWork unitOfWork,
    IClock clock) : IRequestHandler<DeleteVaultAssetCommand, Result>
{
    public async Task<Result> Handle(DeleteVaultAssetCommand r, CancellationToken ct)
    {
        var asset = await store.GetAssetByIdAsync(r.ProjectId, r.AssetId, ct);
        if (asset is null || asset.DeletedAt is not null)
            return ApplicationError.NotFound("ASSET_NOT_FOUND", "Asset was not found.");

        var canManage = await auth.HasPermissionAsync(r.ActorId, r.ProjectId, Permissions.AssetsManagePolicy, ct) || asset.OwnerUserId == r.ActorId;
        if (!canManage)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to delete this asset.");

        asset.SoftDelete(clock.UtcNow);
        await audit.WriteAuditAsync(r.ActorId, r.ProjectId, "vault.asset_deleted", "vault_asset", asset.Id, "succeeded", new { asset.LogicalPath }, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}
