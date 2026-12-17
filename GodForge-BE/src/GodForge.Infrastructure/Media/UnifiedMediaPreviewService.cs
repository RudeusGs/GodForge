using System.Security.Cryptography;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.AssetVault;
using GodForge.Application.Features.Media;
using GodForge.Application.Features.Repositories;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace GodForge.Infrastructure.Media;

/// <summary>
/// Revision-bound Unified Media Preview Service supporting ordinary Git assets (hosted + linked)
/// and protected Asset Vault versions referenced by the exact commit's .godforge/assets.json manifest.
/// Strictly enforces authorization before EVERY Git read, Vault read, or cached thumbnail retrieval.
/// </summary>
public sealed class UnifiedMediaPreviewService(
    GodForgeDbContext dbContext,
    IProjectRepository projects,
    IGitRepositoryRepository repositories,
    IOrganizationMemberRepository orgMembers,
    IProjectMemberRepository projectMembers,
    IAuthorizationService authorization,
    IVaultAssetStore vaultStore,
    IHostedGitService hostedGit,
    ILinkedRepositoryBrowser linkedBrowser,
    IObjectStorageService objectStorage,
    MediaPreviewProcessor processor,
    IMemoryCache memoryCache,
    IClock clock) : IUnifiedMediaPreviewService
{
    private sealed record ResolvedRawMedia(
        byte[] Bytes,
        string ContentSha256,
        string Source, // git | vault
        string NormalizedPath,
        Guid? VaultAssetId,
        int? VaultVersionNumber,
        string? QuarantineStatus);

    public async Task<Result<MediaPreviewBinaryResult>> GetThumbnailAsync(
        Guid projectId,
        Guid actorId,
        string commitSha,
        string path,
        int size,
        bool pixelArt,
        CancellationToken ct = default)
    {
        var resolved = await ResolveAuthorizedMediaAsync(projectId, actorId, commitSha, path, ct);
        if (!resolved.IsSuccess) return resolved.Error!;

        var media = resolved.Value;
        var sig = MediaPreviewProcessor.DetectSignature(media.Bytes, Path.GetFileName(media.NormalizedPath));
        if (!sig.IsRasterImage && !sig.IsSvg)
            return ApplicationError.Validation("MEDIA_PREVIEW_UNSUPPORTED", "This file is not a supported previewable image format.");

        var normalizedSize = MediaPreviewLimits.NormalizeSize(size);
        var fileName = Path.GetFileName(media.NormalizedPath);

        // SVG: strictly sanitize and return without executing scripts/external refs
        if (sig.IsSvg)
        {
            try
            {
                var (sanitized, sw, sh) = MediaPreviewProcessor.SanitizeSvg(media.Bytes);
                return new MediaPreviewBinaryResult(
                    sanitized,
                    "image/svg+xml",
                    fileName,
                    sw,
                    sh,
                    media.Bytes.LongLength,
                    media.ContentSha256,
                    media.Source,
                    IsSanitizedSvg: true,
                    CacheHit: false,
                    media.VaultAssetId,
                    media.VaultVersionNumber);
            }
            catch (InvalidOperationException ex)
            {
                return ApplicationError.Validation("MEDIA_INVALID_IMAGE", $"SVG could not be safely sanitized ({ex.Message}).");
            }
        }

        // Raster image: identify header first (decompression-bomb check BEFORE cache/decode)
        SafeImageIdentity? identity;
        try
        {
            identity = MediaPreviewProcessor.IdentifyRasterSafely(media.Bytes);
        }
        catch (InvalidOperationException ex)
        {
            return ApplicationError.Validation("MEDIA_IMAGE_TOO_LARGE", $"Image exceeds safe decoding limits ({ex.Message}).");
        }
        if (identity is null)
            return ApplicationError.Validation("MEDIA_INVALID_IMAGE", "The file signature or image header is malformed.");

        var mode = (pixelArt || (identity.Width <= 256 && identity.Height <= 256)) ? "nn" : "smooth";
        var cacheKey = $"derived/thumbnails/{MediaPreviewLimits.PipelineVersion}/{media.ContentSha256}/{normalizedSize}-{mode}.png";

        // Authorization has ALREADY passed above -> safe to check content-addressed cache!
        try
        {
            var cachedBytes = await objectStorage.GetObjectBytesAsync(cacheKey, ct);
            if (cachedBytes is { Length: > 0 })
            {
                return new MediaPreviewBinaryResult(
                    cachedBytes,
                    "image/png",
                    Path.ChangeExtension(fileName, ".png"),
                    identity.Width,
                    identity.Height,
                    media.Bytes.LongLength,
                    media.ContentSha256,
                    media.Source,
                    IsSanitizedSvg: false,
                    CacheHit: true,
                    media.VaultAssetId,
                    media.VaultVersionNumber);
            }
        }
        catch
        {
            // Cache miss / transient storage read error -> fall through to generate on demand
        }

        GeneratedThumbnailResult generated;
        try
        {
            generated = await processor.GenerateThumbnailAsync(media.Bytes, normalizedSize, pixelArt, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ApplicationError.ServiceUnavailable("MEDIA_PROCESSING_TIMEOUT", "Image thumbnail generation timed out.");
        }
        catch (InvalidOperationException ex)
        {
            return ApplicationError.Validation("MEDIA_INVALID_IMAGE", $"Image could not be processed safely ({ex.Message}).");
        }

        // Best-effort store derived thumbnail in object storage (content-addressed deduplication)
        try
        {
            await using var ms = new MemoryStream(generated.Bytes, writable: false);
            await objectStorage.PutObjectAsync(cacheKey, ms, generated.ContentType, ct);
        }
        catch
        {
            // Non-fatal: still return generated thumbnail
        }

        return new MediaPreviewBinaryResult(
            generated.Bytes,
            generated.ContentType,
            Path.ChangeExtension(fileName, "." + generated.Extension),
            generated.SourceWidth,
            generated.SourceHeight,
            media.Bytes.LongLength,
            media.ContentSha256,
            media.Source,
            IsSanitizedSvg: false,
            CacheHit: false,
            media.VaultAssetId,
            media.VaultVersionNumber);
    }

    public async Task<Result<MediaPreviewBinaryResult>> GetOriginalAsync(
        Guid projectId,
        Guid actorId,
        string commitSha,
        string path,
        CancellationToken ct = default)
    {
        var resolved = await ResolveAuthorizedMediaAsync(projectId, actorId, commitSha, path, ct);
        if (!resolved.IsSuccess) return resolved.Error!;

        var media = resolved.Value;
        var fileName = Path.GetFileName(media.NormalizedPath);
        var sig = MediaPreviewProcessor.DetectSignature(media.Bytes, fileName);

        if (sig.IsSvg)
        {
            try
            {
                var (sanitized, sw, sh) = MediaPreviewProcessor.SanitizeSvg(media.Bytes);
                return new MediaPreviewBinaryResult(
                    sanitized,
                    "image/svg+xml",
                    fileName,
                    sw,
                    sh,
                    media.Bytes.LongLength,
                    media.ContentSha256,
                    media.Source,
                    IsSanitizedSvg: true,
                    CacheHit: false,
                    media.VaultAssetId,
                    media.VaultVersionNumber);
            }
            catch (InvalidOperationException ex)
            {
                return ApplicationError.Validation("MEDIA_INVALID_IMAGE", $"SVG could not be safely sanitized ({ex.Message}).");
            }
        }

        if (sig.IsRasterImage)
        {
            SafeImageIdentity? identity;
            try
            {
                identity = MediaPreviewProcessor.IdentifyRasterSafely(media.Bytes);
            }
            catch (InvalidOperationException ex)
            {
                return ApplicationError.Validation("MEDIA_IMAGE_TOO_LARGE", $"Image exceeds safe dimension limits ({ex.Message}).");
            }
            if (identity is null)
                return ApplicationError.Validation("MEDIA_INVALID_IMAGE", "The image header is malformed or corrupt.");

            return new MediaPreviewBinaryResult(
                media.Bytes,
                sig.VerifiedMimeType,
                fileName,
                identity.Width,
                identity.Height,
                media.Bytes.LongLength,
                media.ContentSha256,
                media.Source,
                IsSanitizedSvg: false,
                CacheHit: false,
                media.VaultAssetId,
                media.VaultVersionNumber);
        }

        if (sig.IsAudio)
        {
            return new MediaPreviewBinaryResult(
                media.Bytes,
                sig.VerifiedMimeType,
                fileName,
                null,
                null,
                media.Bytes.LongLength,
                media.ContentSha256,
                media.Source,
                IsSanitizedSvg: false,
                CacheHit: false,
                media.VaultAssetId,
                media.VaultVersionNumber);
        }

        return ApplicationError.Validation("MEDIA_PREVIEW_UNSUPPORTED", "This binary file is not a verified supported image or audio format.");
    }

    public async Task<Result<MediaMetadataDto>> GetMetadataAsync(
        Guid projectId,
        Guid actorId,
        string commitSha,
        string path,
        CancellationToken ct = default)
    {
        var resolved = await ResolveAuthorizedMediaAsync(projectId, actorId, commitSha, path, ct);
        if (!resolved.IsSuccess) return resolved.Error!;

        var media = resolved.Value;
        var fileName = Path.GetFileName(media.NormalizedPath);
        var sig = MediaPreviewProcessor.DetectSignature(media.Bytes, fileName);

        int? width = null, height = null;
        bool hasAlpha = false;
        bool previewSupported = false;

        if (sig.IsRasterImage)
        {
            try
            {
                var id = MediaPreviewProcessor.IdentifyRasterSafely(media.Bytes);
                if (id is not null)
                {
                    width = id.Width;
                    height = id.Height;
                    hasAlpha = id.HasAlpha;
                    previewSupported = true;
                }
            }
            catch { previewSupported = false; }
        }
        else if (sig.IsSvg)
        {
            try
            {
                var (_, sw, sh) = MediaPreviewProcessor.SanitizeSvg(media.Bytes);
                width = sw;
                height = sh;
                hasAlpha = true;
                previewSupported = true;
            }
            catch { previewSupported = false; }
        }

        var repo = await repositories.GetByProjectIdAsync(projectId, ct);
        var hasRepoRead = await authorization.HasPermissionAsync(actorId, projectId, Permissions.RepositoryRead, ct);
        var godot = repo is not null && hasRepoRead
            ? await ExtractGodotIntelligenceAsync(projectId, repo, commitSha, media.NormalizedPath, width, height, ct)
            : new GodotMediaIntelligenceDto(null, [], [], [], width is <= 256 && height is <= 256);

        return new MediaMetadataDto(
            commitSha,
            media.NormalizedPath,
            fileName,
            media.Source,
            sig.MediaKind,
            sig.VerifiedMimeType,
            media.Bytes.LongLength,
            media.ContentSha256,
            width,
            height,
            hasAlpha,
            previewSupported,
            previewSupported || sig.IsAudio,
            media.Source == "vault",
            media.VaultAssetId,
            media.VaultVersionNumber,
            media.QuarantineStatus,
            godot);
    }

    public async Task<Result<MediaComparisonDto>> CompareRevisionsAsync(
        Guid projectId,
        Guid actorId,
        string baseCommitSha,
        string headCommitSha,
        string path,
        string? basePath = null,
        CancellationToken ct = default)
    {
        if (!RepositoryInput.ValidSha(baseCommitSha) || !RepositoryInput.ValidSha(headCommitSha))
            return ApplicationError.Validation("REPOSITORY_REF_INVALID", "Valid 40-character base and head commit SHAs are required.");

        var normalizedHeadPath = NormalizeAssetPath(path);
        var normalizedBasePath = string.IsNullOrWhiteSpace(basePath) ? normalizedHeadPath : NormalizeAssetPath(basePath);
        if (!RepositoryInput.ValidPath(normalizedHeadPath, false) || !RepositoryInput.ValidPath(normalizedBasePath, false))
            return ApplicationError.Validation("REPOSITORY_PATH_INVALID", "Invalid repository asset path.");

        // Check basic project read permission first so unauthorized callers always get 404
        if (!await authorization.HasPermissionAsync(actorId, projectId, Permissions.RepositoryRead, ct))
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository was not found.");

        var baseRes = await ResolveAuthorizedMediaAsync(projectId, actorId, baseCommitSha, normalizedBasePath, ct);
        var headRes = await ResolveAuthorizedMediaAsync(projectId, actorId, headCommitSha, normalizedHeadPath, ct);

        // Propagate explicit forbidden/quarantined errors rather than pretending an unauthorized protected file does not exist
        if (!baseRes.IsSuccess && baseRes.Error!.Type is ErrorType.Forbidden or ErrorType.Conflict)
            return baseRes.Error;
        if (!headRes.IsSuccess && headRes.Error!.Type is ErrorType.Forbidden or ErrorType.Conflict)
            return headRes.Error;

        var baseSide = BuildComparisonSide(baseCommitSha, normalizedBasePath, baseRes.IsSuccess ? baseRes.Value : null);
        var headSide = BuildComparisonSide(headCommitSha, normalizedHeadPath, headRes.IsSuccess ? headRes.Value : null);

        if (!baseSide.Exists && !headSide.Exists)
            return ApplicationError.NotFound("MEDIA_NOT_FOUND", "The specified asset does not exist in either revision.");

        string status;
        bool hashChanged = !string.Equals(baseSide.ContentSha256, headSide.ContentSha256, StringComparison.OrdinalIgnoreCase);
        bool? pixelsIdentical = null;
        string note;

        if (!baseSide.Exists && headSide.Exists)
        {
            status = "added";
            note = "Asset was added in the head revision.";
        }
        else if (baseSide.Exists && !headSide.Exists)
        {
            status = "removed";
            note = "Asset was removed in the head revision.";
        }
        else
        {
            var isRenamed = !string.Equals(normalizedBasePath, normalizedHeadPath, StringComparison.OrdinalIgnoreCase);
            if (!hashChanged)
            {
                pixelsIdentical = true;
                status = isRenamed ? "renamed" : "unchanged";
                note = isRenamed
                    ? "Asset path changed with byte-identical content."
                    : "Asset bytes are identical across both revisions.";
            }
            else
            {
                // Do NOT assume different SHA-256 means visually different! Compare decoded RGBA pixels!
                pixelsIdentical = await processor.ArePixelsIdenticalAsync(baseRes.Value.Bytes, headRes.Value.Bytes, ct);
                status = isRenamed ? "renamed" : "modified";
                note = pixelsIdentical == true
                    ? "File encoding or metadata changed (different SHA-256), but decoded RGBA pixels are visually identical."
                    : pixelsIdentical == false
                        ? "Decoded image pixels changed between revisions."
                        : "File hash changed between revisions (pixel-level equivalence could not be computed for this media format).";
            }
        }

        var dimsChanged = baseSide.Width != headSide.Width || baseSide.Height != headSide.Height;
        int? widthDelta = baseSide.Width.HasValue && headSide.Width.HasValue ? headSide.Width - baseSide.Width : null;
        int? heightDelta = baseSide.Height.HasValue && headSide.Height.HasValue ? headSide.Height - baseSide.Height : null;
        long? sizeDelta = baseSide.FileSizeBytes.HasValue && headSide.FileSizeBytes.HasValue ? headSide.FileSizeBytes - baseSide.FileSizeBytes : null;

        return new MediaComparisonDto(
            status, baseSide, headSide, hashChanged, pixelsIdentical, dimsChanged, widthDelta, heightDelta, sizeDelta, note);
    }

    // --- Core Authorization & Revision-Bound Resolution ---

    private async Task<Result<ResolvedRawMedia>> ResolveAuthorizedMediaAsync(
        Guid projectId,
        Guid actorId,
        string commitSha,
        string rawPath,
        CancellationToken ct)
    {
        if (!RepositoryInput.ValidSha(commitSha))
            return ApplicationError.Validation("REPOSITORY_REF_INVALID", "Commit SHA must be a valid 40-character hexadecimal string.");

        var normalizedPath = NormalizeAssetPath(rawPath);
        if (!RepositoryInput.ValidPath(normalizedPath, false))
            return ApplicationError.Validation("REPOSITORY_PATH_INVALID", "Invalid repository asset path.");

        var project = await projects.GetByIdAsync(projectId, ct);
        if (project is null || project.DeletedAt is not null || project.Status is ProjectStatus.Deleted or ProjectStatus.Deleting)
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository was not found.");

        if (!await orgMembers.IsActiveAsync(project.OrganizationId, actorId, ct))
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository was not found.");

        var membership = await projectMembers.GetMembershipAsync(projectId, actorId, ct);
        var hasRepoRead = await authorization.HasPermissionAsync(actorId, projectId, Permissions.RepositoryRead, ct);

        var repo = await repositories.GetByProjectIdAsync(projectId, ct);
        if (repo is null)
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository is not connected.");

        if ((repo.Mode == RepositoryMode.InternalHosted && string.IsNullOrWhiteSpace(repo.HostedRepositoryId)) ||
            repo.GitRepositoryStatus == GitRepositoryStatus.Disabled)
            return ApplicationError.Conflict("REPOSITORY_PROVISIONING", "Hosted repository is not ready.");

        // 1) Check exact revision's .godforge/assets.json manifest FIRST for protected assets!
        var manifestRefs = await TryLoadRevisionManifestAsync(repo, commitSha, ct);
        var protectedRef = manifestRefs?.FirstOrDefault(r => r.Path.Equals(normalizedPath, StringComparison.OrdinalIgnoreCase));

        if (protectedRef is not null)
        {
            // Protected asset -> MUST authorize via VaultAccessPolicy AND resolve EXACT manifest VersionNumber!
            var asset = await vaultStore.GetAssetByIdAsync(projectId, protectedRef.AssetId, ct);
            if (asset is null || asset.RepositoryId != repo.Id)
                return ApplicationError.NotFound("ASSET_NOT_FOUND", "Protected asset version referenced by this revision was not found.");

            var canReadVault = await VaultAccessPolicy.CanReadAssetAsync(
                asset, actorId, membership?.Role, true, vaultStore, clock.UtcNow, ct);
            if (!canReadVault)
                return hasRepoRead
                    ? ApplicationError.Forbidden("ASSET_PERMISSION_DENIED", "You do not have permission to preview this protected asset.")
                    : ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository was not found.");

            var versions = await vaultStore.GetVersionsAsync(asset.Id, ct);
            var version = versions.FirstOrDefault(v => v.VersionNumber == protectedRef.VersionNumber);
            if (version is null)
                return ApplicationError.NotFound("ASSET_VERSION_NOT_FOUND", $"Protected asset version v{protectedRef.VersionNumber} referenced by this revision is unavailable.");

            if (version.QuarantineStatus != VaultAssetQuarantineStatus.Clean)
                return ApplicationError.Conflict("ASSET_QUARANTINED", "This protected asset version is quarantined and cannot be previewed.");

            var bytes = await objectStorage.GetObjectBytesAsync(version.ObjectKey, ct);
            if (bytes is null)
                return ApplicationError.NotFound("ASSET_CONTENT_MISSING", "Protected asset content is unavailable in object storage.");

            return new ResolvedRawMedia(
                bytes,
                version.Sha256Hash,
                "vault",
                normalizedPath,
                asset.Id,
                version.VersionNumber,
                version.QuarantineStatus.ToString());
        }

        // 2) Ordinary Git repository asset -> requires Permissions.RepositoryRead
        if (!hasRepoRead)
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository was not found.");

        try
        {
            RepositoryRawBlobDto rawBlob;
            if (repo.Mode == RepositoryMode.InternalHosted)
            {
                rawBlob = await hostedGit.RawBlobAsync(repo.HostedRepositoryId!, commitSha, normalizedPath, MediaPreviewLimits.MaxInputBytes, ct);
            }
            else if (repo.Mode == RepositoryMode.ExternalLinked)
            {
                rawBlob = await linkedBrowser.RawBlobAsync(repo.Id, commitSha, normalizedPath, MediaPreviewLimits.MaxInputBytes, ct);
            }
            else
            {
                return ApplicationError.Validation("MEDIA_PREVIEW_UNSUPPORTED", "Repository mode does not support binary preview.");
            }

            var contentSha = Convert.ToHexString(SHA256.HashData(rawBlob.Bytes)).ToLowerInvariant();
            return new ResolvedRawMedia(rawBlob.Bytes, contentSha, "git", normalizedPath, null, null, null);
        }
        catch (HostedGitException ex) when (ex.Code is "REPOSITORY_PATH_INVALID" or "REPOSITORY_PROVIDER_NOT_FOUND")
        {
            return ApplicationError.NotFound("MEDIA_NOT_FOUND", "Asset was not found in the selected revision.");
        }
        catch (HostedGitException ex) when (ex.Code == "REPOSITORY_BLOB_TOO_LARGE")
        {
            return ApplicationError.Validation("MEDIA_FILE_TOO_LARGE", "Asset exceeds the 20 MiB preview size limit.");
        }
        catch (HostedGitException ex) when (ex.Code == "REPOSITORY_SYNC_REQUIRED")
        {
            return ApplicationError.Conflict("REPOSITORY_SYNC_REQUIRED", "Synchronize the repository before previewing media files.");
        }
        catch (HostedGitException ex) when (ex.Code is "FORGEJO_UNAVAILABLE" or "FORGEJO_NOT_CONFIGURED")
        {
            return ApplicationError.ServiceUnavailable("GIT_PROVIDER_UNAVAILABLE", "Git storage is temporarily unavailable.");
        }
    }

    private async Task<IReadOnlyList<RevisionAssetReference>?> TryLoadRevisionManifestAsync(
        GitRepository repo,
        string commitSha,
        CancellationToken ct)
    {
        var cacheKey = $"rev-manifest:{repo.Id:N}:{commitSha}";
        if (memoryCache.TryGetValue(cacheKey, out IReadOnlyList<RevisionAssetReference>? cached))
            return cached;

        const string manifestPath = ".godforge/assets.json";
        try
        {
            string? content = null;
            if (repo.Mode == RepositoryMode.InternalHosted && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId))
            {
                var blob = await hostedGit.BlobAsync(repo.HostedRepositoryId, commitSha, manifestPath, ct);
                content = blob.Content;
            }
            else if (repo.Mode == RepositoryMode.ExternalLinked)
            {
                var blob = await linkedBrowser.BlobAsync(repo.Id, commitSha, manifestPath, ct);
                content = blob.Content;
            }

            if (!string.IsNullOrWhiteSpace(content))
            {
                var parsed = RevisionAssetManifest.Parse(content, repo.Id);
                memoryCache.Set(cacheKey, parsed, TimeSpan.FromMinutes(5));
                return parsed;
            }
        }
        catch (HostedGitException)
        {
            // No .godforge/assets.json in this revision -> ordinary Git repo
        }
        catch
        {
            // Malformed manifest does not block non-protected files
        }

        memoryCache.Set<IReadOnlyList<RevisionAssetReference>?>(cacheKey, null, TimeSpan.FromMinutes(2));
        return null;
    }

    private async Task<GodotMediaIntelligenceDto> ExtractGodotIntelligenceAsync(
        Guid projectId,
        GitRepository repo,
        string commitSha,
        string normalizedPath,
        int? width,
        int? height,
        CancellationToken ct)
    {
        // 1) Try reading `{path}.import` sidecar from the exact commit
        GodotImportInfoDto? importInfo = null;
        try
        {
            var importPath = normalizedPath + ".import";
            var blob = repo.Mode == RepositoryMode.InternalHosted && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId)
                ? await hostedGit.BlobAsync(repo.HostedRepositoryId, commitSha, importPath, ct)
                : repo.Mode == RepositoryMode.ExternalLinked
                    ? await linkedBrowser.BlobAsync(repo.Id, commitSha, importPath, ct)
                    : null;
            importInfo = GodotMediaMetadataParser.ParseImportFile(blob?.Content);
        }
        catch { /* optional sidecar */ }

        var spriteHints = new List<GodotSpriteSheetHintDto>();
        var animations = new List<GodotSpriteAnimationDto>();
        var atlases = new List<GodotTileSetAtlasDto>();

        // 2) If this revision was analyzed, inspect referencing .tscn/.tres files (bounded to 8 files max!)
        var snap = await dbContext.RepositorySnapshots.AsNoTracking()
            .Where(s => s.RepositoryId == repo.Id && s.CommitHash == commitSha)
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (snap is not null)
        {
            var metaId = await dbContext.MetadataRuns.AsNoTracking()
                .Where(m => m.ProjectId == projectId && m.SnapshotId == snap.Id && m.Status == RunStatus.Completed)
                .OrderByDescending(m => m.CreatedAt)
                .Select(m => (Guid?)m.Id)
                .FirstOrDefaultAsync(ct);

            if (metaId is not null)
            {
                var targetVariants = new[] { normalizedPath, "res://" + normalizedPath };
                var refPaths = await dbContext.Dependencies.AsNoTracking()
                    .Where(d => d.MetadataRunId == metaId.Value &&
                                (targetVariants.Contains(d.TargetPath) || d.TargetPath.EndsWith("/" + normalizedPath)))
                    .Select(d => d.SourcePath)
                    .Distinct()
                    .Take(8)
                    .ToListAsync(ct);

                // Check Sprite2D/AnimatedSprite2D node properties in referencing scenes
                var sceneIds = await dbContext.Scenes.AsNoTracking()
                    .Where(s => s.MetadataRunId == metaId.Value && refPaths.Contains(s.FilePath))
                    .Select(s => new { s.Id, s.FilePath })
                    .ToListAsync(ct);

                if (sceneIds.Count > 0)
                {
                    var sIdArr = sceneIds.Select(s => s.Id).ToArray();
                    var scenePathMap = sceneIds.ToDictionary(s => s.Id, s => s.FilePath);
                    var spriteNodes = await dbContext.SceneNodes.AsNoTracking()
                        .Where(n => sIdArr.Contains(n.SceneId) &&
                                    (n.NodeType == "Sprite2D" || n.NodeType == "AnimatedSprite2D" || n.NodeType == "Sprite3D"))
                        .Select(n => new { n.SceneId, n.PropertiesJson })
                        .Take(20)
                        .ToListAsync(ct);

                    foreach (var sn in spriteNodes)
                    {
                        var hint = GodotMediaMetadataParser.TryParseSpriteNodeProperties(scenePathMap[sn.SceneId], sn.PropertiesJson);
                        if (hint is not null) spriteHints.Add(hint);
                    }
                }

                // Parse referencing .tres/.tscn files for SpriteFrames & TileSetAtlasSource
                foreach (var rp in refPaths.Where(p => p.EndsWith(".tres", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase)).Take(5))
                {
                    try
                    {
                        var cleanRp = NormalizeAssetPath(rp);
                        var blob = repo.Mode == RepositoryMode.InternalHosted && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId)
                            ? await hostedGit.BlobAsync(repo.HostedRepositoryId, commitSha, cleanRp, ct)
                            : repo.Mode == RepositoryMode.ExternalLinked
                                ? await linkedBrowser.BlobAsync(repo.Id, commitSha, cleanRp, ct)
                                : null;

                        if (blob is not null)
                        {
                            var (anims, tileAtlases) = GodotMediaMetadataParser.ParseResourceReferences(cleanRp, blob.Content, normalizedPath);
                            animations.AddRange(anims);
                            atlases.AddRange(tileAtlases);
                        }
                    }
                    catch { /* non-fatal */ }
                }
            }
        }

        var isPixelArtSuggested = (width is <= 256 && height is <= 256)
            || spriteHints.Count > 0
            || animations.Count > 0
            || atlases.Count > 0
            || (importInfo?.Params.TryGetValue("mipmaps/generate", out var mm) == true && mm.Equals("false", StringComparison.OrdinalIgnoreCase));

        return new GodotMediaIntelligenceDto(importInfo, spriteHints, animations, atlases, isPixelArtSuggested);
    }

    private static MediaRevisionSideDto BuildComparisonSide(string commitSha, string path, ResolvedRawMedia? media)
    {
        if (media is null)
            return new MediaRevisionSideDto(commitSha, path, false, null, null, null, null, null, null, null, null);

        var sig = MediaPreviewProcessor.DetectSignature(media.Bytes, Path.GetFileName(path));
        int? w = null, h = null;
        if (sig.IsRasterImage)
        {
            try
            {
                var id = MediaPreviewProcessor.IdentifyRasterSafely(media.Bytes);
                w = id?.Width;
                h = id?.Height;
            }
            catch { }
        }
        else if (sig.IsSvg)
        {
            try
            {
                var (_, sw, sh) = MediaPreviewProcessor.SanitizeSvg(media.Bytes);
                w = sw;
                h = sh;
            }
            catch { }
        }

        return new MediaRevisionSideDto(
            commitSha, path, true, media.Source, sig.VerifiedMimeType, media.Bytes.LongLength,
            media.ContentSha256, w, h, media.VaultAssetId, media.VaultVersionNumber);
    }

    public static string NormalizeAssetPath(string raw)
    {
        var p = (raw ?? string.Empty).Trim().Replace('\\', '/');
        if (p.StartsWith("res://", StringComparison.OrdinalIgnoreCase)) p = p[6..];
        return p.TrimStart('/');
    }
}
