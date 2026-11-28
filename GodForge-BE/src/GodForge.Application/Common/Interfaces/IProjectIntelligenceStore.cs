using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Domain.Entities.Analysis;

namespace GodForge.Application.Common.Interfaces;

public interface IProjectIntelligenceStore
{
    Task<Guid> PersistParsedMetadataAsync(
        Guid projectId,
        Guid repositoryId,
        Guid snapshotId,
        Guid? jobId,
        string commitSha,
        GodotParseResult parseResult,
        EvaluatedHealthResult healthResult,
        DateTimeOffset now,
        CancellationToken cancellationToken = default,
        string executionMode = "full");

    Task<GodotParseResult?> LoadParsedMetadataAsync(
        Guid projectId,
        Guid repositoryId,
        string commitSha,
        string expectedParserVersion,
        CancellationToken cancellationToken = default);

    Task<IReadOnlySet<string>> GetActiveSuppressionKeysAsync(Guid projectId, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<HealthIssueSuppression> AddSuppressionAsync(HealthIssueSuppression suppression, CancellationToken cancellationToken = default);
    Task<HealthIssueSuppression?> GetSuppressionAsync(Guid projectId, Guid suppressionId, CancellationToken cancellationToken = default);

    Task<PagedResult<RevisionSummaryDto>> GetRevisionsAsync(Guid projectId, int page, int pageSize, CancellationToken cancellationToken = default);
    Task<RevisionSummaryDto?> GetRevisionSummaryAsync(Guid projectId, string commitSha, CancellationToken cancellationToken = default);
    Task<RevisionValidationDto?> GetRevisionValidationAsync(Guid projectId, string commitSha, CancellationToken cancellationToken = default);
    Task<PagedResult<SceneSummaryDto>> GetScenesAsync(Guid projectId, string commitSha, string? search, int page, int pageSize, CancellationToken cancellationToken = default);
    Task<SceneDetailDto?> GetSceneDetailAsync(Guid projectId, string commitSha, Guid sceneId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ScriptSummaryDto>> GetScriptsAsync(Guid projectId, string commitSha, string? search, CancellationToken cancellationToken = default);
    Task<PagedResult<ProjectAssetDto>> GetAssetsAsync(Guid projectId, string commitSha, string? assetType, string? search, bool? onlyOrphans, bool? onlyDuplicates, int page, int pageSize, CancellationToken cancellationToken = default);
    Task<BoundedDependencyGraphDto?> GetDependencyGraphAsync(Guid projectId, string? commitSha, string? nodeType, string? search, string? rootNodeKey, int depth, bool impactMode, CancellationToken cancellationToken = default);
    Task<RevisionHealthDto?> GetRevisionHealthAsync(Guid projectId, string? commitSha, CancellationToken cancellationToken = default);
    Task<RevisionComparisonDto?> CompareRevisionsAsync(Guid projectId, string baseCommitSha, string headCommitSha, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<RevisionComparisonDto?> GetComparisonByIdAsync(Guid projectId, Guid comparisonId, CancellationToken cancellationToken = default);
    Task<PagedResult<SearchResultItemDto>> SearchAuthorizedAsync(Guid userId, string query, Guid? projectId, string? entityType, int page, int pageSize, CancellationToken cancellationToken = default);
}
