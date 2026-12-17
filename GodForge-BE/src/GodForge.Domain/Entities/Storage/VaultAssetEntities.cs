using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Storage;

public sealed class VaultAsset : BaseAuditableEntity, ISoftDeletable
{
    public Guid ProjectId { get; private set; }
    public Guid? RepositoryId { get; private set; }
    public string LogicalPath { get; private set; } = default!;
    public string DisplayName { get; private set; } = default!;
    public string Visibility { get; private set; } = "project"; // public | project | organization | selected | owner
    public Guid OwnerUserId { get; private set; }
    public int CurrentVersionNumber { get; private set; }
    public VaultAssetStatus Status { get; private set; } = VaultAssetStatus.Active;
    public string? LicenseSpdx { get; private set; }
    public string? Description { get; private set; }
    public int Version { get; private set; } = 1;
    public DateTimeOffset? DeletedAt { get; private set; }

    private VaultAsset() { }

    public static VaultAsset Create(
        Guid projectId, string logicalPath, string displayName,
        string visibility, Guid ownerUserId, string? licenseSpdx, string? description, DateTimeOffset now, Guid? repositoryId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        return new VaultAsset
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            RepositoryId = repositoryId,
            LogicalPath = logicalPath.Trim(),
            DisplayName = displayName.Trim(),
            Visibility = NormalizeVisibility(visibility),
            OwnerUserId = ownerUserId,
            CurrentVersionNumber = 0,
            Status = VaultAssetStatus.Active,
            LicenseSpdx = licenseSpdx?.Trim(),
            Description = description?.Trim(),
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void AdvanceVersion(int versionNumber, VaultAssetStatus status, DateTimeOffset now)
    {
        EnumGuard.ThrowIfUndefined(status, nameof(status));
        CurrentVersionNumber = versionNumber;
        Status = status;
        Version++;
        UpdatedAt = now;
    }

    public void UpdatePolicy(string visibility, string? licenseSpdx, string? description, DateTimeOffset now)
    {
        Visibility = NormalizeVisibility(visibility);
        LicenseSpdx = licenseSpdx?.Trim();
        Description = description?.Trim();
        Version++;
        UpdatedAt = now;
    }

    public void SoftDelete(DateTimeOffset now)
    {
        if (DeletedAt is not null) return;
        DeletedAt = now;
        Status = VaultAssetStatus.Deleted;
        Version++;
        UpdatedAt = now;
    }

    public static string NormalizeVisibility(string value)
    {
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized is "public" or "project" or "organization" or "selected" or "owner"
            ? normalized
            : throw new ArgumentException($"Unsupported asset visibility '{value}'.", nameof(value));
    }
}

public sealed class VaultAssetVersion : BaseEntity
{
    public Guid VaultAssetId { get; private set; }
    public int VersionNumber { get; private set; }
    public string ObjectKey { get; private set; } = default!;
    public string Sha256Hash { get; private set; } = default!;
    public string MimeType { get; private set; } = default!;
    public long SizeBytes { get; private set; }
    public VaultAssetQuarantineStatus QuarantineStatus { get; private set; } = VaultAssetQuarantineStatus.Clean;
    public Guid UploadedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private VaultAssetVersion() { }

    public static VaultAssetVersion Create(
        Guid vaultAssetId, int versionNumber, string objectKey, string sha256Hash,
        string mimeType, long sizeBytes, VaultAssetQuarantineStatus quarantineStatus, Guid uploadedBy, DateTimeOffset now)
    {
        EnumGuard.ThrowIfUndefined(quarantineStatus, nameof(quarantineStatus));
        return new VaultAssetVersion
        {
            Id = Guid.NewGuid(),
            VaultAssetId = vaultAssetId,
            VersionNumber = versionNumber,
            ObjectKey = objectKey,
            Sha256Hash = sha256Hash,
            MimeType = mimeType,
            SizeBytes = sizeBytes,
            QuarantineStatus = quarantineStatus,
            UploadedBy = uploadedBy,
            CreatedAt = now
        };
    }
}

public sealed class VaultAssetPermission : BaseEntity
{
    public Guid VaultAssetId { get; private set; }
    public string SubjectType { get; private set; } = "user";
    public Guid SubjectId { get; private set; }
    public string Permission { get; private set; } = "download";
    public Guid GrantedBy { get; private set; }
    public DateTimeOffset? ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private VaultAssetPermission() { }

    public static VaultAssetPermission Create(
        Guid vaultAssetId, string subjectType, Guid subjectId, string permission,
        Guid grantedBy, DateTimeOffset? expiresAt, DateTimeOffset now)
    {
        return new VaultAssetPermission
        {
            Id = Guid.NewGuid(),
            VaultAssetId = vaultAssetId,
            SubjectType = subjectType,
            SubjectId = subjectId,
            Permission = permission,
            GrantedBy = grantedBy,
            ExpiresAt = expiresAt,
            CreatedAt = now
        };
    }

    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;
}

public sealed class VaultAssetManifestEntry : BaseEntity
{
    public Guid ProjectId { get; private set; }
    public string LogicalPath { get; private set; } = default!;
    public Guid VaultAssetId { get; private set; }
    public int VersionNumber { get; private set; }
    public string Sha256Hash { get; private set; } = default!;
    public Guid UpdatedBy { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    private VaultAssetManifestEntry() { }

    public static VaultAssetManifestEntry Create(
        Guid projectId, string logicalPath, Guid vaultAssetId, int versionNumber,
        string sha256Hash, Guid updatedBy, DateTimeOffset now)
    {
        return new VaultAssetManifestEntry
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            LogicalPath = logicalPath.Trim(),
            VaultAssetId = vaultAssetId,
            VersionNumber = versionNumber,
            Sha256Hash = sha256Hash,
            UpdatedBy = updatedBy,
            UpdatedAt = now
        };
    }

    public void Update(Guid vaultAssetId, int versionNumber, string sha256Hash, Guid updatedBy, DateTimeOffset now)
    {
        VaultAssetId = vaultAssetId;
        VersionNumber = versionNumber;
        Sha256Hash = sha256Hash;
        UpdatedBy = updatedBy;
        UpdatedAt = now;
    }
}

public sealed class VaultAssetDownloadAudit : BaseEntity
{
    public Guid VaultAssetId { get; private set; }
    public Guid VaultAssetVersionId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid ActorUserId { get; private set; }
    public string Outcome { get; private set; } = "allowed";
    public string? Reason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private VaultAssetDownloadAudit() { }

    public static VaultAssetDownloadAudit Create(
        Guid vaultAssetId, Guid vaultAssetVersionId, Guid projectId,
        Guid actorUserId, string outcome, string? reason, DateTimeOffset now)
    {
        return new VaultAssetDownloadAudit
        {
            Id = Guid.NewGuid(),
            VaultAssetId = vaultAssetId,
            VaultAssetVersionId = vaultAssetVersionId,
            ProjectId = projectId,
            ActorUserId = actorUserId,
            Outcome = outcome,
            Reason = reason,
            CreatedAt = now
        };
    }
}
