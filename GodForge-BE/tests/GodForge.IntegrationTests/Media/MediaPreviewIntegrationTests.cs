using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.AssetVault;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Metadata;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Configuration;
using GodForge.Infrastructure.Git;
using GodForge.Infrastructure.Media;
using GodForge.Infrastructure.Persistence.Repositories;
using GodForge.Infrastructure.Security;
using GodForge.Infrastructure.Storage;
using GodForge.IntegrationTests.Persistence;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace GodForge.IntegrationTests.Media;

[Collection(PostgresPersistenceCollection.CollectionName)]
public sealed class MediaPreviewIntegrationTests(PostgresPersistenceFixture fixture)
{
    private readonly DateTimeOffset _now = new(2026, 12, 2, 1, 0, 0, TimeSpan.Zero);

    private static byte[] CreatePng(int width, int height, SKColor color, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using (var canvas = new SKCanvas(bmp)) canvas.Clear(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(format, 100);
        return data.ToArray();
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void RunGit(string workDir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        proc.WaitForExit(15000);
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {proc.StandardError.ReadToEnd()}");
    }

    private static string GitOutput(string workDir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(15000);
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {proc.StandardError.ReadToEnd()}");
        return stdout.Trim();
    }

    private async Task<(Guid OrgId, Guid ProjectId, Guid OwnerId, Guid ViewerId, Guid OutsiderId)> SeedTenantAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var owner = User.Create($"media-owner-{suffix}@test.local", $"Owner {suffix}", "hash", _now);
        var viewer = User.Create($"media-viewer-{suffix}@test.local", $"Viewer {suffix}", "hash", _now);
        var outsider = User.Create($"media-outsider-{suffix}@test.local", $"Outsider {suffix}", "hash", _now);
        var org = Organization.Create($"Media Org {suffix}", $"media-org-{suffix}", owner.Id, _now);
        var project = Project.Create(org.Id, $"Media Proj {suffix}", $"media-proj-{suffix}", null, "4.3", ProjectVisibility.Private, owner.Id, _now);

        var omOwner = OrganizationMember.Create(org.Id, owner.Id, OrganizationRole.OrganizationOwner, owner.Id, _now);
        var omViewer = OrganizationMember.Create(org.Id, viewer.Id, OrganizationRole.OrganizationMember, owner.Id, _now);
        var pmOwner = ProjectMember.Create(project.Id, org.Id, owner.Id, ProjectRole.ProjectOwner, ProjectMemberSource.Direct, owner.Id, _now);
        var pmViewer = ProjectMember.Create(project.Id, org.Id, viewer.Id, ProjectRole.Viewer, ProjectMemberSource.Direct, owner.Id, _now);

        await using var ctx = fixture.CreateContext();
        ctx.AddRange(owner, viewer, outsider, org, project, omOwner, omViewer, pmOwner, pmViewer);
        await ctx.SaveChangesAsync();
        return (org.Id, project.Id, owner.Id, viewer.Id, outsider.Id);
    }

    [Fact]
    public async Task UnifiedMediaPreview_GitRevisionsVaultPinningRbacCachingAndTextBlobBinaryRejection()
    {
        var env = await SeedTenantAsync();
        var tempRoot = Path.Combine(Path.GetTempPath(), $"gf-media-itest-{Guid.NewGuid():N}");
        var workRepoDir = Path.Combine(tempRoot, "work");
        var storageRoot = Path.Combine(tempRoot, "storage");
        var cacheRoot = Path.Combine(tempRoot, "gitcache");
        Directory.CreateDirectory(workRepoDir);
        Directory.CreateDirectory(storageRoot);
        Directory.CreateDirectory(cacheRoot);

        try
        {
            // Seed a real local Git repository with 2 commits:
            // Commit 1: red 64x32 PNG sprite + .godforge/assets.json pinning Vault v1 (32x32 red)
            // Commit 2: blue 128x64 PNG sprite + .godforge/assets.json pinning Vault v2 (64x64 blue) + quarantined v3
            RunGit(workRepoDir, "init", "-b", "main");
            RunGit(workRepoDir, "config", "user.email", "test@godforge.local");
            RunGit(workRepoDir, "config", "user.name", "GodForge Test");

            var spriteV1Bytes = CreatePng(64, 32, SKColors.Crimson);
            var spriteV2Bytes = CreatePng(128, 64, SKColors.RoyalBlue);
            var vaultV1Bytes = CreatePng(32, 32, SKColors.Gold);
            var vaultV2Bytes = CreatePng(64, 64, SKColors.Teal);
            var vaultQuarantinedBytes = CreatePng(48, 48, SKColors.Purple);

            var storage = new LocalFallbackObjectStorage(storageRoot);

            Guid repoId;
            Guid vaultAssetId;
            Guid quarantinedAssetId;

            await using (var seedCtx = fixture.CreateContext())
            {
                var repo = GitRepository.CreateLinked(env.ProjectId, "https://github.com/example/media-test.git", GitProvider.GitHub, "main", null, false, _now);
                repo.MarkSyncStarted("media-sync-key", _now);
                repo.MarkSynchronized("0000000000000000000000000000000000000000", 1024, _now);
                repoId = repo.Id;

                // Owner-only protected Vault asset with v1 and v2
                var vaultAsset = VaultAsset.Create(env.ProjectId, "assets/secret/boss.png", "boss.png", "owner", env.OwnerId, null, null, _now, repo.Id);
                vaultAssetId = vaultAsset.Id;
                var v1Key = $"vault/{env.ProjectId}/{vaultAsset.Id}/v1.png";
                var v2Key = $"vault/{env.ProjectId}/{vaultAsset.Id}/v2.png";
                await storage.PutObjectAsync(v1Key, new MemoryStream(vaultV1Bytes), "image/png");
                await storage.PutObjectAsync(v2Key, new MemoryStream(vaultV2Bytes), "image/png");
                var ver1 = VaultAssetVersion.Create(vaultAsset.Id, 1, v1Key, Sha256Hex(vaultV1Bytes), "image/png", vaultV1Bytes.Length, VaultAssetQuarantineStatus.Clean, env.OwnerId, _now.AddMinutes(-5));
                var ver2 = VaultAssetVersion.Create(vaultAsset.Id, 2, v2Key, Sha256Hex(vaultV2Bytes), "image/png", vaultV2Bytes.Length, VaultAssetQuarantineStatus.Clean, env.OwnerId, _now);
                vaultAsset.AdvanceVersion(2, VaultAssetStatus.Active, _now);

                // Quarantined Vault asset
                var qAsset = VaultAsset.Create(env.ProjectId, "assets/secret/quarantined.png", "quarantined.png", "project", env.OwnerId, null, null, _now, repo.Id);
                quarantinedAssetId = qAsset.Id;
                var qKey = $"vault/{env.ProjectId}/{qAsset.Id}/v1.png";
                await storage.PutObjectAsync(qKey, new MemoryStream(vaultQuarantinedBytes), "image/png");
                var qVer = VaultAssetVersion.Create(qAsset.Id, 1, qKey, Sha256Hex(vaultQuarantinedBytes), "image/png", vaultQuarantinedBytes.Length, VaultAssetQuarantineStatus.Quarantined, env.OwnerId, _now);
                qAsset.AdvanceVersion(1, VaultAssetStatus.Quarantined, _now);

                seedCtx.AddRange(repo, vaultAsset, ver1, ver2, qAsset, qVer);
                await seedCtx.SaveChangesAsync();
            }

            // Write Commit 1 files
            Directory.CreateDirectory(Path.Combine(workRepoDir, "assets", "sprites"));
            Directory.CreateDirectory(Path.Combine(workRepoDir, ".godforge"));
            await File.WriteAllBytesAsync(Path.Combine(workRepoDir, "assets", "sprites", "hero.png"), spriteV1Bytes);
            var manifest1 = JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                repositoryId = repoId,
                assets = new[]
                {
                    new { path = "assets/secret/boss.png", assetId = vaultAssetId, versionNumber = 1 }
                }
            });
            await File.WriteAllTextAsync(Path.Combine(workRepoDir, ".godforge", "assets.json"), manifest1);
            RunGit(workRepoDir, "add", ".");
            RunGit(workRepoDir, "commit", "-m", "commit 1");
            var commit1 = GitOutput(workRepoDir, "rev-parse", "HEAD");

            // Write Commit 2 files (updated sprite + manifest pointing to Vault v2 + quarantined asset)
            await File.WriteAllBytesAsync(Path.Combine(workRepoDir, "assets", "sprites", "hero.png"), spriteV2Bytes);
            var manifest2 = JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                repositoryId = repoId,
                assets = new[]
                {
                    new { path = "assets/secret/boss.png", assetId = vaultAssetId, versionNumber = 2 },
                    new { path = "assets/secret/quarantined.png", assetId = quarantinedAssetId, versionNumber = 1 }
                }
            });
            await File.WriteAllTextAsync(Path.Combine(workRepoDir, ".godforge", "assets.json"), manifest2);
            RunGit(workRepoDir, "add", ".");
            RunGit(workRepoDir, "commit", "-m", "commit 2");
            var commit2 = GitOutput(workRepoDir, "rev-parse", "HEAD");

            // Clone workRepoDir as bare repo into cacheRoot/{repoId:N}-browse so GitWorkspaceService reads it directly
            var bareRepoDir = Path.Combine(cacheRoot, $"{repoId:N}-browse");
            RunGit(tempRoot, "clone", "--bare", workRepoDir, bareRepoDir);

            await using var ctx = fixture.CreateContext();
            var gitOptions = Options.Create(new RepositoryProcessingSettings { WorkspaceRoot = cacheRoot });
            var browser = new GitWorkspaceService(gitOptions, new NoopLockProvider(), NullLogger<GitWorkspaceService>.Instance);
            var auth = new AuthorizationService(
                new ProjectMemberRepository(ctx),
                new OrganizationMemberRepository(ctx),
                new UserRepository(ctx),
                new ProjectRepository(ctx));
            using var memCache = new MemoryCache(new MemoryCacheOptions());
            var service = new UnifiedMediaPreviewService(
                ctx,
                new ProjectRepository(ctx),
                new GitRepositoryRepository(ctx),
                new OrganizationMemberRepository(ctx),
                new ProjectMemberRepository(ctx),
                auth,
                new VaultAssetStore(ctx),
                new ThrowingHostedGitStub(),
                browser,
                storage,
                new MediaPreviewProcessor(),
                memCache,
                new TestClock(_now));

            // 1) Ordinary Git PNG preview works WITHOUT analysis + caches thumbnail
            var firstThumb = await service.GetThumbnailAsync(env.ProjectId, env.ViewerId, commit1, "assets/sprites/hero.png", 64, false);
            Assert.True(firstThumb.IsSuccess, firstThumb.Error?.Message);
            Assert.False(firstThumb.Value.CacheHit);
            Assert.Equal("git", firstThumb.Value.Source);
            Assert.Equal(64, firstThumb.Value.Width);
            Assert.Equal(32, firstThumb.Value.Height);

            var secondThumb = await service.GetThumbnailAsync(env.ProjectId, env.ViewerId, commit1, "assets/sprites/hero.png", 64, false);
            Assert.True(secondThumb.IsSuccess);
            Assert.True(secondThumb.Value.CacheHit);

            // 2) Existing text-blob endpoint STILL rejects binary PNG with REPOSITORY_BINARY_FILE!
            var binaryEx = await Assert.ThrowsAsync<HostedGitException>(() => browser.BlobAsync(repoId, commit1, "assets/sprites/hero.png", CancellationToken.None));
            Assert.Equal("REPOSITORY_BINARY_FILE", binaryEx.Code);

            // 3) Revision comparison accurately reports modified + dimension delta + pixelsIdentical=false
            var cmp = await service.CompareRevisionsAsync(env.ProjectId, env.ViewerId, commit1, commit2, "assets/sprites/hero.png", null);
            Assert.True(cmp.IsSuccess, cmp.Error?.Message);
            Assert.Equal("modified", cmp.Value.Status);
            Assert.Equal(64, cmp.Value.WidthDelta);
            Assert.Equal(32, cmp.Value.HeightDelta);
            Assert.Equal(false, cmp.Value.PixelsIdentical);

            // 4) Protected Vault asset is strictly revision-pinned: commit1 returns v1 (32x32), commit2 returns v2 (64x64)
            var ownerV1 = await service.GetThumbnailAsync(env.ProjectId, env.OwnerId, commit1, "assets/secret/boss.png", 128, false);
            Assert.True(ownerV1.IsSuccess, ownerV1.Error?.Message);
            Assert.Equal("vault", ownerV1.Value.Source);
            Assert.Equal(32, ownerV1.Value.Width);
            Assert.Equal(32, ownerV1.Value.Height);

            var ownerV2 = await service.GetThumbnailAsync(env.ProjectId, env.OwnerId, commit2, "assets/secret/boss.png", 128, false);
            Assert.True(ownerV2.IsSuccess, ownerV2.Error?.Message);
            Assert.Equal("vault", ownerV2.Value.Source);
            Assert.Equal(64, ownerV2.Value.Width);
            Assert.Equal(64, ownerV2.Value.Height);

            // 5) Authorization enforced BEFORE cached thumbnail retrieval: Viewer blocked from owner-only asset even though owner already cached it!
            var viewerBlocked = await service.GetThumbnailAsync(env.ProjectId, env.ViewerId, commit1, "assets/secret/boss.png", 128, false);
            Assert.False(viewerBlocked.IsSuccess);
            Assert.Equal(ErrorType.Forbidden, viewerBlocked.Error?.Type);

            // 6) Cross-tenant outsider masked with NotFound
            var outsiderBlocked = await service.GetThumbnailAsync(env.ProjectId, env.OutsiderId, commit1, "assets/sprites/hero.png", 64, false);
            Assert.False(outsiderBlocked.IsSuccess);
            Assert.Equal(ErrorType.NotFound, outsiderBlocked.Error?.Type);

            // 7) Quarantined Vault asset version blocked with ASSET_QUARANTINED
            var quarantined = await service.GetThumbnailAsync(env.ProjectId, env.OwnerId, commit2, "assets/secret/quarantined.png", 128, false);
            Assert.False(quarantined.IsSuccess);
            Assert.Equal("ASSET_QUARANTINED", quarantined.Error?.Code);

            // 8) Asset Explorer Vault metadata leakage regression + dimension filtering in ProjectIntelligenceStore
            var snap = RepositorySnapshot.Create(repoId, commit2, "main", _now);
            snap.MarkAsReady("{}");
            var run = AnalysisRun.Create(env.ProjectId, repoId, snap.Id, null, null, _now, GodotParserEngine.CurrentParserVersion, "v1", "p1", "full", "h");
            var metaRun = MetadataRun.Create(env.ProjectId, repoId, snap.Id, null, "full", _now);
            metaRun.MarkAsCompleted(2, 0, 0, 0, 2, 0, _now);
            run.AttachMetadataRun(metaRun.Id);
            run.MarkAsCompleted(_now);
            var aPublic = Asset.Create(repoId, snap.Id, metaRun.Id, "assets/sprites/hero.png", "hero.png", "texture", 1024, "image/png", "{\"width\":128,\"height\":64}", null, "h1", null);
            var aSecret = Asset.Create(repoId, snap.Id, metaRun.Id, "assets/secret/boss.png", "boss.png", "texture", 4096, "image/png", "{\"width\":64,\"height\":64}", null, "h2", null);
            ctx.AddRange(snap, run, metaRun, aPublic, aSecret);
            await ctx.SaveChangesAsync();

            var intelStore = new ProjectIntelligenceStore(ctx, storage);
            // Viewer must NOT see VaultAssetId / VaultVisibility for owner-only boss.png
            var viewerPage = await intelStore.GetAssetsAsync(
                env.ProjectId, commit2, null, null, null, null, 1, 20, CancellationToken.None,
                actorId: env.ViewerId, sortBy: "size_desc");
            var viewerSecret = Assert.Single(viewerPage.Items, i => i.FilePath == "assets/secret/boss.png");
            Assert.Null(viewerSecret.VaultAssetId);
            Assert.Null(viewerSecret.VaultVisibility);
            Assert.Equal(64, viewerSecret.Width);

            // Owner DOES see VaultAssetId / VaultVisibility
            var ownerPage = await intelStore.GetAssetsAsync(
                env.ProjectId, commit2, null, null, null, null, 1, 20, CancellationToken.None,
                actorId: env.OwnerId, sortBy: "size_desc");
            var ownerSecret = Assert.Single(ownerPage.Items, i => i.FilePath == "assets/secret/boss.png");
            Assert.Equal(vaultAssetId, ownerSecret.VaultAssetId);
            Assert.Equal("owner", ownerSecret.VaultVisibility);

            // Server-side dimension filter minWidth=100 returns only 128x64 hero.png
            var widePage = await intelStore.GetAssetsAsync(
                env.ProjectId, commit2, null, null, null, null, 1, 20, CancellationToken.None,
                actorId: env.OwnerId, minWidth: 100, sortBy: "name");
            Assert.Equal(1, widePage.TotalItems);
            Assert.Equal("assets/sprites/hero.png", Assert.Single(widePage.Items).FilePath);
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { /* best-effort cleanup */ }
        }
    }

    private sealed class TestClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class NoopLockProvider : IRepositoryLockProvider
    {
        public Task<IAsyncDisposable> AcquireOperationAsync(Guid repositoryId, TimeSpan timeout, CancellationToken cancellationToken = default)
            => Task.FromResult<IAsyncDisposable>(new Handle());

        public Task<IAsyncDisposable> AcquireAsync(Guid repositoryId, TimeSpan timeout, CancellationToken cancellationToken = default)
            => Task.FromResult<IAsyncDisposable>(new Handle());

        private sealed class Handle : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class LocalFallbackObjectStorage(string rootDir) : IObjectStorageService
    {
        private string ResolvePath(string key)
        {
            var full = Path.Combine(rootDir, key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            return full;
        }

        public async Task<StoredObjectResult> PutObjectAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default)
        {
            var path = ResolvePath(objectKey);
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms, cancellationToken);
            var bytes = ms.ToArray();
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            return new StoredObjectResult(objectKey, Sha256Hex(bytes), bytes.LongLength);
        }

        public async Task<byte[]?> GetObjectBytesAsync(string objectKey, CancellationToken cancellationToken = default)
        {
            var path = Path.Combine(rootDir, objectKey.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken) : null;
        }

        public Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken = default)
        {
            var path = Path.Combine(rootDir, objectKey.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path)) File.Delete(path);
            return Task.CompletedTask;
        }

        public SignedDownloadResult CreateSignedDownloadUrl(string objectKey, string fallbackApiUrl, int? ttlSeconds = null)
            => new(fallbackApiUrl, DateTimeOffset.UtcNow.AddSeconds(ttlSeconds ?? 60), false);
    }

    private sealed class ThrowingHostedGitStub : IHostedGitService
    {
        public bool IsConfigured => false;
        public Task<long> EnsureWebhookAsync(string providerId, long? managedHookId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<ForgejoUserDto> VerifyIdentityAsync(string personalToken, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<ForgejoCollaboratorDto>> CollaboratorsAsync(string providerId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task SetCollaboratorAsync(string providerId, long userId, string login, string? permission, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<bool> ProtectionAsync(string providerId, string branch, bool? enabled, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<HostedRepositoryProvisionResult> ProvisionAsync(HostedRepositoryProvisionRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<RepositoryBranchDto>> BranchesAsync(string providerId, int page, int pageSize, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<RepositoryCommitDto>> CommitsAsync(string providerId, string branch, int page, int pageSize, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<RepositoryTreeDto> TreeAsync(string providerId, string commitSha, string path, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<RepositoryBlobDto> BlobAsync(string providerId, string commitSha, string path, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
