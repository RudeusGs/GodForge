using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.AssetVault;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Configuration;
using GodForge.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace GodForge.UnitTests.Application.AssetVault;

public sealed class AssetVaultTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IsAllowedAssetType_RejectsDangerousExecutables_AndQuarantinesInvalidPngMagicBytes()
    {
        var exeOk = VaultAccessPolicy.IsAllowedAssetType("evil.exe", "application/octet-stream", [0x4D, 0x5A], out _, out _);
        Assert.False(exeOk);

        var validPngHeader = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var validPngOk = VaultAccessPolicy.IsAllowedAssetType("sprites/hero.png", "image/png", validPngHeader, out var mime, out var quarantine);
        Assert.True(validPngOk);
        Assert.Equal("image/png", mime);
        Assert.False(quarantine);

        var fakePngHeader = new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07 };
        var fakePngOk = VaultAccessPolicy.IsAllowedAssetType("sprites/spoofed.png", "image/png", fakePngHeader, out _, out var fakeQuarantine);
        Assert.True(fakePngOk);
        Assert.True(fakeQuarantine);
    }

    [Fact]
    public async Task VisibilityPolicy_EnforcesOwnerSelectedProjectOrganizationAndPublicRules()
    {
        var projectId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var otherMemberId = Guid.NewGuid();
        var grantedUserId = Guid.NewGuid();
        var orgOnlyUserId = Guid.NewGuid();

        var ownerAsset = VaultAsset.Create(projectId, "res://assets/secret.png", "secret.png", "owner", ownerId, null, null, Now);
        var selectedAsset = VaultAsset.Create(projectId, "res://assets/concept.png", "concept.png", "selected", ownerId, null, null, Now);
        var projectAsset = VaultAsset.Create(projectId, "res://assets/tile.png", "tile.png", "project", ownerId, null, null, Now);
        var orgAsset = VaultAsset.Create(projectId, "res://assets/logo.png", "logo.png", "organization", ownerId, null, null, Now);

        var fakeStore = new StubVaultStore([
            VaultAssetPermission.Create(selectedAsset.Id, "user", grantedUserId, "download", ownerId, Now.AddDays(1), Now)
        ]);

        // Owner-only asset
        Assert.True(await VaultAccessPolicy.CanReadAssetAsync(ownerAsset, ownerId, ProjectRole.Developer, true, fakeStore, Now, CancellationToken.None));
        Assert.False(await VaultAccessPolicy.CanReadAssetAsync(ownerAsset, otherMemberId, ProjectRole.Developer, true, fakeStore, Now, CancellationToken.None));
        Assert.False(await VaultAccessPolicy.CanReadAssetAsync(ownerAsset, otherMemberId, ProjectRole.ProjectOwner, true, fakeStore, Now, CancellationToken.None));

        // Selected users asset
        Assert.True(await VaultAccessPolicy.CanReadAssetAsync(selectedAsset, grantedUserId, ProjectRole.Viewer, true, fakeStore, Now, CancellationToken.None));
        Assert.False(await VaultAccessPolicy.CanReadAssetAsync(selectedAsset, otherMemberId, ProjectRole.Developer, true, fakeStore, Now, CancellationToken.None));

        // Project asset: org member without project role cannot read
        Assert.False(await VaultAccessPolicy.CanReadAssetAsync(projectAsset, orgOnlyUserId, null, true, fakeStore, Now, CancellationToken.None));
        Assert.True(await VaultAccessPolicy.CanReadAssetAsync(projectAsset, otherMemberId, ProjectRole.Viewer, true, fakeStore, Now, CancellationToken.None));

        // Org asset: active org member can read even without project role
        Assert.True(await VaultAccessPolicy.CanReadAssetAsync(orgAsset, orgOnlyUserId, null, true, fakeStore, Now, CancellationToken.None));
    }

    [Fact]
    public void MinioObjectStorageService_GeneratesAwsSigV4PresignedUrl_WhenEnabled()
    {
        var settings = Options.Create(new MinioSettings
        {
            Enabled = true,
            Endpoint = "http://localhost:9000",
            PublicEndpoint = "http://localhost:9000",
            BucketName = "godforge-vault",
            AccessKey = "minioadmin",
            SecretKey = "minioadmin_secret",
            SignedUrlTtlSeconds = 120
        });
        var service = new MinioObjectStorageService(
            new HttpClient(),
            settings,
            new FixedClock(Now),
            NullLogger<MinioObjectStorageService>.Instance);

        var signed = service.CreateSignedDownloadUrl("vault/proj1/asset1/v1.png", "/api/v1/fallback", 120);

        Assert.True(signed.IsExternalSignedUrl);
        Assert.Contains("X-Amz-Algorithm=AWS4-HMAC-SHA256", signed.DownloadUrl, StringComparison.Ordinal);
        Assert.Contains("X-Amz-Signature=", signed.DownloadUrl, StringComparison.Ordinal);
        Assert.Contains("X-Amz-Expires=120", signed.DownloadUrl, StringComparison.Ordinal);
        Assert.Equal(Now.AddSeconds(120), signed.ExpiresAt);
    }

    /// <summary>
    /// The asset payload is part of the public API contract. The quarantine state of
    /// the CURRENT version must travel with the asset: the client uses it to decide
    /// whether the bytes may be previewed or downloaded, and it cannot be re-derived
    /// from any other field the asset carries. A client that reads a field the API
    /// never sends silently compares against <c>undefined</c> and renders a
    /// quarantined asset as previewable.
    /// </summary>
    [Fact]
    public void VaultAssetDto_CarriesTheCurrentVersionQuarantineStatus()
    {
        var assetId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var now = Now;

        var asset = VaultAsset.Create(projectId, "res://assets/sprites/hero.png", "hero.png", "owner", ownerId, null, null, now);
        var version = VaultAssetVersion.Create(asset.Id, 1, "vault/p1/a1/v1.png", new string('a', 64), "image/png", 2048,
            VaultAssetQuarantineStatus.Quarantined, ownerId, now);

        var dto = new VaultAssetDto(
            asset.Id, asset.ProjectId, asset.LogicalPath, asset.DisplayName, asset.Visibility, asset.OwnerUserId,
            asset.CurrentVersionNumber, asset.Status.ToString(), asset.LicenseSpdx, asset.Description,
            version.Sha256Hash, version.MimeType, version.SizeBytes, version.QuarantineStatus.ToString(),
            asset.Version, asset.CreatedAt, asset.UpdatedAt);

        Assert.Equal("Quarantined", dto.LatestQuarantineStatus);
        Assert.Equal("image/png", dto.LatestMimeType);
        Assert.Equal(2048, dto.LatestSizeBytes);
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class StubVaultStore(IReadOnlyList<VaultAssetPermission> grants) : IVaultAssetStore
    {
        public Task<(IReadOnlyList<VaultAsset> Items, int Total)> GetReadablePageAsync(Guid projectId, Guid actorId, bool hasProjectRole,
            DateTimeOffset now, string? visibility, string? search, int page, int pageSize, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<VaultAsset>> GetProjectAssetsAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VaultAsset>>([]);
        public Task<VaultAsset?> GetAssetByIdAsync(Guid projectId, Guid assetId, CancellationToken ct = default) => Task.FromResult<VaultAsset?>(null);
        public Task<VaultAsset?> GetAssetByLogicalPathAsync(Guid projectId, string logicalPath, CancellationToken ct = default) => Task.FromResult<VaultAsset?>(null);
        public Task<IReadOnlyList<VaultAssetVersion>> GetVersionsAsync(Guid vaultAssetId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VaultAssetVersion>>([]);
        public Task<IReadOnlyList<VaultAssetPermission>> GetActivePermissionsAsync(Guid vaultAssetId, DateTimeOffset now, CancellationToken ct = default) => Task.FromResult(grants);
        public Task<IReadOnlyList<VaultAssetDownloadAudit>> GetRecentDownloadAuditsAsync(Guid vaultAssetId, int limit, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VaultAssetDownloadAudit>>([]);
        public Task<IReadOnlyList<VaultAssetManifestEntry>> GetManifestEntriesAsync(Guid projectId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VaultAssetManifestEntry>>([]);
        public Task AddAssetAsync(VaultAsset asset, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddVersionAsync(VaultAssetVersion version, CancellationToken ct = default) => Task.CompletedTask;
        public Task ReplacePermissionsAsync(Guid vaultAssetId, IEnumerable<VaultAssetPermission> permissions, DateTimeOffset now, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddDownloadAuditAsync(VaultAssetDownloadAudit audit, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpsertManifestEntryAsync(Guid projectId, string logicalPath, Guid vaultAssetId, int versionNumber, string sha256Hash, Guid updatedBy, DateTimeOffset now, CancellationToken ct = default) => Task.CompletedTask;
        public Task ReplaceManifestAsync(Guid projectId, IEnumerable<VaultAssetManifestEntry> entries, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> HasExplicitGrantAsync(Guid vaultAssetId, Guid userId, DateTimeOffset now, CancellationToken ct = default)
            => Task.FromResult(grants.Any(g => g.VaultAssetId == vaultAssetId && g.SubjectId == userId && g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now)));
        public Task<Dictionary<Guid, VaultAssetVersion>> GetLatestVersionsMapAsync(IEnumerable<Guid> assetIds, CancellationToken ct = default) => Task.FromResult(new Dictionary<Guid, VaultAssetVersion>());
    }
}
