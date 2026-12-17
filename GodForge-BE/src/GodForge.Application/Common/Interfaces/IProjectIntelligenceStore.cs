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
        CancellationToken cancellationToken = default,
        string? expectedResolverVersion = null);

    Task<IReadOnlySet<string>> GetActiveSuppressionKeysAsync(Guid projectId, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<HealthIssueSuppression> AddSuppressionAsync(HealthIssueSuppression suppression, CancellationToken cancellationToken = default);
    Task<HealthIssueSuppression?> GetSuppressionAsync(Guid projectId, Guid suppressionId, CancellationToken cancellationToken = default);

    Task<PagedResult<RevisionSummaryDto>> GetRevisionsAsync(Guid projectId, int page, int pageSize, CancellationToken cancellationToken = default);
    Task<RevisionSummaryDto?> GetRevisionSummaryAsync(Guid projectId, string commitSha, CancellationToken cancellationToken = default);
    Task<RevisionValidationDto?> GetRevisionValidationAsync(Guid projectId, string commitSha, CancellationToken cancellationToken = default);
    Task<PagedResult<SceneSummaryDto>> GetScenesAsync(Guid projectId, string commitSha, string? search, int page, int pageSize, CancellationToken cancellationToken = default);
    Task<SceneDetailDto?> GetSceneDetailAsync(Guid projectId, string commitSha, Guid sceneId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ScriptSummaryDto>> GetScriptsAsync(Guid projectId, string commitSha, string? search, CancellationToken cancellationToken = default);
    Task<PagedResult<ProjectAssetDto>> GetAssetsAsync(
        Guid projectId,
        string commitSha,
        string? assetType,
        string? search,
        bool? onlyOrphans,
        bool? onlyDuplicates,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default,
        Guid? actorId = null,
        string? moduleKey = null,
        string? folderPrefix = null,
        long? minSizeBytes = null,
        long? maxSizeBytes = null,
        int? minWidth = null,
        int? maxWidth = null,
        int? minHeight = null,
        int? maxHeight = null,
        string? sortBy = null);
    Task<BoundedDependencyGraphDto?> GetDependencyGraphAsync(Guid projectId, string? commitSha, string? nodeType, string? search, string? rootNodeKey, int depth, bool impactMode, CancellationToken cancellationToken = default);
    Task<RevisionHealthDto?> GetRevisionHealthAsync(Guid projectId, string? commitSha, CancellationToken cancellationToken = default);
    Task<RevisionComparisonDto?> CompareRevisionsAsync(Guid projectId, string baseCommitSha, string headCommitSha, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<RevisionComparisonDto?> GetComparisonByIdAsync(Guid projectId, Guid comparisonId, CancellationToken cancellationToken = default);
    Task<PagedResult<SearchResultItemDto>> SearchAuthorizedAsync(Guid userId, string query, Guid? projectId, string? entityType, int page, int pageSize, CancellationToken cancellationToken = default);

    // -------------------------------------------------- code intelligence

    /// <summary>
    /// Loads the architecture overview of a revision: the derived modules and
    /// their aggregated relationships.
    /// </summary>
    Task<FeatureGraphDto?> GetFeatureGraphAsync(Guid projectId, string? commitSha, string moduleKey, int filePage, string? focusNodeKey, int relationshipPage, CancellationToken cancellationToken = default);

    Task<ArchitectureOverviewDto?> GetArchitectureOverviewAsync(Guid projectId, string? commitSha, CancellationToken cancellationToken = default);

    /// <summary>
    /// Searches the symbol table of a revision.
    /// </summary>
    Task<PagedResult<CodeSymbolDto>> SearchSymbolsAsync(Guid projectId, string? commitSha, string? query, string? symbolKind, string? moduleKey, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves the declaration(s) of a symbol. Used by "go to definition".
    /// </summary>
    Task<SymbolDefinitionDto?> GetSymbolDefinitionAsync(Guid projectId, string? commitSha, string? symbolId, string? qualifiedName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds all indexed references to a symbol within the revision.
    /// </summary>
    Task<SymbolReferencesDto?> GetSymbolReferencesAsync(Guid projectId, string? commitSha, string symbolId, string? referenceKind, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the evidence of the relationship between two files.
    /// </summary>
    Task<RelationshipEvidenceDto?> GetRelationshipEvidenceAsync(Guid projectId, string? commitSha, string sourceFilePath, string targetFilePath, CancellationToken cancellationToken = default, string? kind = null, bool resolvedOnly = false, int page = 1);

    /// <summary>
    /// Loads the underlying file relationships of an aggregated module edge.
    /// </summary>
    Task<ModuleRelationshipEvidenceDto?> GetModuleRelationshipEvidenceAsync(Guid projectId, string? commitSha, string sourceModuleKey, string targetModuleKey, CancellationToken cancellationToken = default, int page = 1);

    /// <summary>
    /// Builds the bounded call hierarchy of a function.
    /// </summary>
    Task<CallHierarchyDto?> GetCallHierarchyAsync(Guid projectId, string? commitSha, string symbolId, int depth, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the signal relationships of a revision.
    /// </summary>
    Task<PagedResult<SignalRelationshipDto>> GetSignalRelationshipsAsync(Guid projectId, string? commitSha, string? signalName, CancellationToken cancellationToken = default, int page = 1);

    /// <summary>
    /// Loads the usages of a variable or property.
    /// </summary>
    Task<VariableUsageDto?> GetVariableUsageAsync(Guid projectId, string? commitSha, string symbolId, CancellationToken cancellationToken = default, int page = 1);
}
