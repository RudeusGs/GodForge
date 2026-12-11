using GodForge.Application.Features.Intelligence.DTOs;

namespace GodForge.Application.Common.Interfaces;

/// <summary>
/// Server-side queries for large-scale Godot project architecture exploration,
/// unified graph filtering, Dependency Structure Matrix, path discovery, hotspots,
/// and canonical AI context export estimation/generation.
/// </summary>
public interface IProjectExplorationStore
{
    Task<FilteredGraphResultDto?> QueryFilteredGraphAsync(
        Guid projectId,
        FilteredGraphFilterSpec filter,
        CancellationToken cancellationToken = default);

    Task<ArchitectureSummaryDto?> GetArchitectureSummaryAsync(
        Guid projectId,
        string? commitSha,
        CancellationToken cancellationToken = default);

    Task<DependencyMatrixDto?> GetDependencyMatrixAsync(
        Guid projectId,
        string? commitSha,
        string metric,
        IReadOnlyList<string>? referenceKinds,
        IReadOnlyList<string>? resolutionStatuses,
        string? search,
        string? sort,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<DependencyPathResultDto?> FindDependencyPathsAsync(
        Guid projectId,
        string? commitSha,
        string sourceType,
        string sourceId,
        string targetType,
        string targetId,
        int maxDepth,
        int maxPaths,
        bool includeReverse,
        IReadOnlyList<string>? relationKinds,
        bool includeSymbolRefs,
        CancellationToken cancellationToken = default);

    Task<ArchitectureHotspotsDto?> GetArchitectureHotspotsAsync(
        Guid projectId,
        string? commitSha,
        int limit,
        string? baseCommitSha,
        CancellationToken cancellationToken = default);

    Task<AiContextExportEstimateDto?> EstimateAiContextExportAsync(
        Guid projectId,
        AiContextExportRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record AiContextExportArtifactResult(
    string TempFilePath,
    string ContentType,
    string Extension,
    string FileName,
    string CompletenessStatus,
    int ExportedRecordCount,
    int ExportedFileCount,
    int RedactedSecretCount,
    string ProvenanceJson);

public interface IAiContextExportGenerator
{
    Task<AiContextExportArtifactResult> GenerateToTempFileAsync(
        Guid projectId,
        Guid exportId,
        Guid actorUserId,
        AiContextExportRequest request,
        Func<int, string, CancellationToken, Task>? reportProgress,
        CancellationToken cancellationToken = default);
}
