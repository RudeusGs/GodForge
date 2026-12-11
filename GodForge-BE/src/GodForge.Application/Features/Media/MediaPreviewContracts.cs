using GodForge.Application.Common.Models;
using MediatR;

namespace GodForge.Application.Features.Media;

public static class MediaPreviewLimits
{
    public const int MaxInputBytes = 20 * 1024 * 1024; // 20 MiB
    public const int MaxImageDimension = 8192;
    public const long MaxPixelCount = 32_000_000; // 32 MP decompression-bomb cap
    public const string PipelineVersion = "v1";

    public static readonly IReadOnlySet<int> AllowedThumbnailSizes = new HashSet<int> { 64, 128, 256, 512 };

    public static int NormalizeSize(int requested)
    {
        if (AllowedThumbnailSizes.Contains(requested)) return requested;
        if (requested <= 64) return 64;
        if (requested <= 128) return 128;
        if (requested <= 256) return 256;
        return 512;
    }
}

public sealed record MediaPreviewBinaryResult(
    byte[] Bytes,
    string ContentType,
    string FileName,
    int? Width,
    int? Height,
    long OriginalSizeBytes,
    string ContentSha256,
    string Source, // git | vault
    bool IsSanitizedSvg,
    bool CacheHit,
    Guid? VaultAssetId = null,
    int? VaultVersionNumber = null);

public sealed record GodotImportInfoDto(
    string? Importer,
    string? ImportType,
    string? Uid,
    IReadOnlyDictionary<string, string> Params);

public sealed record SpriteFrameRegionDto(
    int X,
    int Y,
    int Width,
    int Height,
    double Duration);

public sealed record GodotSpriteAnimationDto(
    string Name,
    double Fps,
    bool Loop,
    string SourceResourcePath,
    IReadOnlyList<SpriteFrameRegionDto> Frames);

public sealed record GodotSpriteSheetHintDto(
    string SourcePath,
    int HFrames,
    int VFrames,
    int? RegionX,
    int? RegionY,
    int? RegionWidth,
    int? RegionHeight);

public sealed record GodotTileSetAtlasDto(
    string SourceResourcePath,
    int TileWidth,
    int TileHeight,
    int MarginX,
    int MarginY,
    int SeparationX,
    int SeparationY,
    IReadOnlyList<string> TileCoords);

public sealed record GodotMediaIntelligenceDto(
    GodotImportInfoDto? ImportInfo,
    IReadOnlyList<GodotSpriteSheetHintDto> SpriteSheetHints,
    IReadOnlyList<GodotSpriteAnimationDto> Animations,
    IReadOnlyList<GodotTileSetAtlasDto> TileSetAtlases,
    bool IsPixelArtSuggested);

public sealed record MediaMetadataDto(
    string CommitSha,
    string Path,
    string FileName,
    string Source, // git | vault
    string MediaKind, // image | svg | audio | unsupported
    string VerifiedMimeType,
    long FileSizeBytes,
    string ContentSha256,
    int? Width,
    int? Height,
    bool HasAlpha,
    bool PreviewSupported,
    bool OriginalSupported,
    bool IsProtectedAsset,
    Guid? VaultAssetId,
    int? VaultVersionNumber,
    string? QuarantineStatus,
    GodotMediaIntelligenceDto Godot);

public sealed record MediaRevisionSideDto(
    string CommitSha,
    string Path,
    bool Exists,
    string? Source,
    string? VerifiedMimeType,
    long? FileSizeBytes,
    string? ContentSha256,
    int? Width,
    int? Height,
    Guid? VaultAssetId,
    int? VaultVersionNumber);

public sealed record MediaComparisonDto(
    string Status, // unchanged | modified | added | removed | renamed
    MediaRevisionSideDto Base,
    MediaRevisionSideDto Head,
    bool ContentHashChanged,
    bool? PixelsIdentical,
    bool DimensionsChanged,
    int? WidthDelta,
    int? HeightDelta,
    long? FileSizeDeltaBytes,
    string Note);

public interface IUnifiedMediaPreviewService
{
    Task<Result<MediaPreviewBinaryResult>> GetThumbnailAsync(
        Guid projectId,
        Guid actorId,
        string commitSha,
        string path,
        int size,
        bool pixelArt,
        CancellationToken ct = default);

    Task<Result<MediaPreviewBinaryResult>> GetOriginalAsync(
        Guid projectId,
        Guid actorId,
        string commitSha,
        string path,
        CancellationToken ct = default);

    Task<Result<MediaMetadataDto>> GetMetadataAsync(
        Guid projectId,
        Guid actorId,
        string commitSha,
        string path,
        CancellationToken ct = default);

    Task<Result<MediaComparisonDto>> CompareRevisionsAsync(
        Guid projectId,
        Guid actorId,
        string baseCommitSha,
        string headCommitSha,
        string path,
        string? basePath = null,
        CancellationToken ct = default);
}

// --- MediatR Queries ---

public sealed record GetMediaPreviewQuery(
    Guid ProjectId,
    Guid ActorId,
    string CommitSha,
    string Path,
    int Size = 256,
    bool PixelArt = false) : IRequest<Result<MediaPreviewBinaryResult>>;

public sealed class GetMediaPreviewQueryHandler(IUnifiedMediaPreviewService service)
    : IRequestHandler<GetMediaPreviewQuery, Result<MediaPreviewBinaryResult>>
{
    public Task<Result<MediaPreviewBinaryResult>> Handle(GetMediaPreviewQuery r, CancellationToken ct)
        => service.GetThumbnailAsync(r.ProjectId, r.ActorId, r.CommitSha, r.Path, r.Size, r.PixelArt, ct);
}

public sealed record GetMediaOriginalQuery(
    Guid ProjectId,
    Guid ActorId,
    string CommitSha,
    string Path) : IRequest<Result<MediaPreviewBinaryResult>>;

public sealed class GetMediaOriginalQueryHandler(IUnifiedMediaPreviewService service)
    : IRequestHandler<GetMediaOriginalQuery, Result<MediaPreviewBinaryResult>>
{
    public Task<Result<MediaPreviewBinaryResult>> Handle(GetMediaOriginalQuery r, CancellationToken ct)
        => service.GetOriginalAsync(r.ProjectId, r.ActorId, r.CommitSha, r.Path, ct);
}

public sealed record GetMediaMetadataQuery(
    Guid ProjectId,
    Guid ActorId,
    string CommitSha,
    string Path) : IRequest<Result<MediaMetadataDto>>;

public sealed class GetMediaMetadataQueryHandler(IUnifiedMediaPreviewService service)
    : IRequestHandler<GetMediaMetadataQuery, Result<MediaMetadataDto>>
{
    public Task<Result<MediaMetadataDto>> Handle(GetMediaMetadataQuery r, CancellationToken ct)
        => service.GetMetadataAsync(r.ProjectId, r.ActorId, r.CommitSha, r.Path, ct);
}

public sealed record CompareMediaRevisionsQuery(
    Guid ProjectId,
    Guid ActorId,
    string BaseCommitSha,
    string HeadCommitSha,
    string Path,
    string? BasePath = null) : IRequest<Result<MediaComparisonDto>>;

public sealed class CompareMediaRevisionsQueryHandler(IUnifiedMediaPreviewService service)
    : IRequestHandler<CompareMediaRevisionsQuery, Result<MediaComparisonDto>>
{
    public Task<Result<MediaComparisonDto>> Handle(CompareMediaRevisionsQuery r, CancellationToken ct)
        => service.CompareRevisionsAsync(r.ProjectId, r.ActorId, r.BaseCommitSha, r.HeadCommitSha, r.Path, r.BasePath, ct);
}
