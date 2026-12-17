namespace GodForge.Application.Features.Intelligence.DTOs;

public static class GraphNodeSubtypes
{
    public const string Project = "project";
    public const string Scene = "scene";
    public const string GdScript = "gdscript";
    public const string CSharp = "csharp";
    public const string Resource = "resource";
    public const string Texture = "texture";
    public const string Shader = "shader";
    public const string Audio = "audio";
    public const string Font = "font";
    public const string Animation = "animation";
    public const string Asset = "asset";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All =
    [
        Project, Scene, GdScript, CSharp, Resource, Texture, Shader, Audio, Font, Animation, Asset, Other
    ];

    public static string Classify(string? nodeType, string? filePath)
    {
        var path = (filePath ?? string.Empty).Trim();
        var fileName = Path.GetFileName(path);
        if (string.Equals(fileName, "project.godot", StringComparison.OrdinalIgnoreCase))
            return Project;

        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".tscn" or ".scn" => Scene,
            ".gd" => GdScript,
            ".cs" => CSharp,
            ".gdshader" or ".shader" or ".gdshaderinc" => Shader,
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".svg" or ".bmp" or ".tga" or ".exr" or ".hdr" or ".dds" => Texture,
            ".wav" or ".ogg" or ".mp3" or ".flac" => Audio,
            ".ttf" or ".otf" or ".woff" or ".woff2" or ".fnt" => Font,
            ".anim" or ".glb" or ".gltf" or ".fbx" or ".dae" or ".blend" => Animation,
            ".tres" or ".res" or ".material" or ".theme" => Resource,
            _ => (nodeType ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "project" => Project,
                "scene" => Scene,
                "script" => GdScript,
                "resource" => Resource,
                "asset" => Asset,
                _ => Other
            }
        };
    }

    public static bool MatchesFilter(string subtype, string rawNodeType, IReadOnlySet<string> allowed)
    {
        if (allowed.Count == 0) return true;
        if (allowed.Contains(subtype)) return true;
        if (allowed.Contains(rawNodeType)) return true;
        if (allowed.Contains("script") && (subtype == GdScript || subtype == CSharp)) return true;
        if (allowed.Contains(Asset) && (subtype is Texture or Audio or Font or Animation or Shader)) return true;
        return false;
    }
}

public static class MatrixMetrics
{
    public const string SymbolReferences = "symbol_references";
    public const string FileDependencies = "file_dependencies";
    public const string MethodCalls = "method_calls";
    public const string PropertyReads = "property_reads";
    public const string PropertyWrites = "property_writes";
    public const string PropertyReadWrite = "property_read_write";
    public const string SignalRelationships = "signal_relationships";

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        SymbolReferences, FileDependencies, MethodCalls, PropertyReads, PropertyWrites, PropertyReadWrite, SignalRelationships
    };
}

public sealed record FilteredGraphFilterSpec
{
    public string? CommitSha { get; init; }
    public IReadOnlyList<string>? ModuleKeys { get; init; }
    public IReadOnlyList<string>? SourceModuleKeys { get; init; }
    public IReadOnlyList<string>? TargetModuleKeys { get; init; }
    public IReadOnlyList<string>? DirectoryPrefixes { get; init; }
    public IReadOnlyList<string>? FilePaths { get; init; }
    public string? FocusNodeKey { get; init; }
    public string? FocusSymbolId { get; init; }
    public string ScopeMode { get; init; } = "all"; // all | internal_only | cross_module_only
    public IReadOnlyList<string>? SourceNodeTypes { get; init; }
    public IReadOnlyList<string>? TargetNodeTypes { get; init; }
    public IReadOnlyList<string>? FileExtensions { get; init; }
    public IReadOnlyList<string>? FileRelationKinds { get; init; }
    public IReadOnlyList<string>? SymbolReferenceKinds { get; init; }
    public IReadOnlyList<string>? SymbolKinds { get; init; }
    public IReadOnlyList<string>? ResolutionStatuses { get; init; }
    public string Direction { get; init; } = "both"; // both | outgoing | incoming
    public int Depth { get; init; } = 1;
    public IReadOnlyList<string>? FindingSeverities { get; init; }
    public bool MissingOnly { get; init; }
    public bool CyclesOnly { get; init; }
    public string? BaseCommitSha { get; init; }
    public string? RevisionChangeFilter { get; init; } // changed_files | added_edges | removed_edges | impacted
    public string? Search { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 50;
}

public sealed record FilteredGraphNodeDto(
    string NodeKey,
    string NodeType,
    string NodeSubtype,
    string? FilePath,
    string Label,
    string ModuleKey,
    int InDegree,
    int OutDegree,
    bool IsMissing,
    bool InCycle,
    int FindingCount,
    int CriticalFindingCount,
    bool IsExternalToScope,
    bool IsFocus);

public sealed record FilteredGraphEdgeDto(
    string SourceNodeKey,
    string TargetNodeKey,
    string RelationshipLayer, // file | symbol
    string RelationKind,
    int FileEdgeCount,
    int SymbolReferenceCount,
    int MethodCallCount,
    int FunctionCallCount,
    int PropertyReadCount,
    int PropertyWriteCount,
    int PropertyReadWriteCount,
    int SignalCount,
    string ResolutionStatus,
    string? SampleSourceFilePath,
    int? SampleStartLine,
    bool IsMissingTarget,
    bool InCycle,
    bool IsCrossModule);

public sealed record GraphFacetCountDto(string Key, int Count);

public sealed record FilteredGraphResultDto(
    Guid GraphSnapshotId,
    string CommitSha,
    string GraphHash,
    int TotalIndexedNodes,
    int TotalIndexedFileEdges,
    int TotalIndexedSymbolReferences,
    int TotalMatchingNodes,
    int TotalMatchingFileEdges,
    int TotalMatchingSymbolReferences,
    int TotalMatchingRelationships,
    int DisplayedNodes,
    int DisplayedRelationships,
    int HiddenMatchingRelationships,
    int TraversalDepth,
    string Direction,
    int Page,
    int PageSize,
    bool IsPaginated,
    IReadOnlyList<FilteredGraphNodeDto> Nodes,
    IReadOnlyList<FilteredGraphEdgeDto> Edges,
    IReadOnlyList<CodeReferenceDto> UnresolvedReferences,
    IReadOnlyList<GraphFacetCountDto> SourceTypeFacets,
    IReadOnlyList<GraphFacetCountDto> TargetTypeFacets,
    IReadOnlyList<GraphFacetCountDto> RelationKindFacets,
    IReadOnlyList<GraphFacetCountDto> ModuleFacets);

public sealed record ArchitectureStatsDto(
    int IndexedFiles,
    int ModuleCount,
    int SceneCount,
    int ScriptCount,
    int ResourceCount,
    int AssetCount,
    int FunctionCount,
    int ClassCount,
    int VariableCount,
    int SignalCount,
    int SymbolCount,
    int ReferenceCount,
    int ResolvedReferenceCount,
    int UnresolvedReferenceCount,
    int FileDependencyCount,
    int CycleCount,
    int FindingCount,
    int CriticalFindingCount,
    int WarningFindingCount,
    int InfoFindingCount,
    double ResolutionCoveragePercent,
    string? AnalysisMode);

public sealed record AutoloadSummaryDto(string Name, string FilePath, string? SymbolId, string ModuleKey);

public sealed record ModuleHierarchyItemDto(
    string ModuleKey,
    string Label,
    string? ParentModuleKey,
    string DetectionBasis,
    int FileCount,
    int SceneCount,
    int ScriptCount,
    int ResourceCount,
    int AssetCount,
    int SymbolCount,
    int ReferenceCount,
    int IncomingModuleCount,
    int OutgoingModuleCount,
    bool InCycle,
    int CriticalFindingCount);

public sealed record RankedScriptRefDto(string FilePath, string ModuleKey, int IncomingReferenceCount, int IncomingFileDependencyCount, int SymbolCount);

public sealed record SharedResourceSummaryDto(string FilePath, string NodeSubtype, string ModuleKey, int ReferencingFileCount, IReadOnlyList<string> SampleReferencingModules);

public sealed record CircularDependencyGroupDto(int GroupIndex, IReadOnlyList<string> NodeKeys, IReadOnlyList<string> FilePaths, IReadOnlyList<string> Modules);

public sealed record ArchitectureSummaryDto(
    string CommitSha,
    string? ProjectRootPath,
    string? ProjectName,
    string? MainScene,
    string? GodotVersion,
    string? ParserVersion,
    string? ResolverVersion,
    string? RuleSetVersion,
    ArchitectureStatsDto Stats,
    IReadOnlyList<AutoloadSummaryDto> Autoloads,
    IReadOnlyList<ModuleHierarchyItemDto> ModuleHierarchy,
    IReadOnlyList<ModuleHierarchyItemDto> LargestModules,
    IReadOnlyList<RankedScriptRefDto> MostReferencedScripts,
    IReadOnlyList<CodeModuleEdgeDto> MajorCrossModuleDependencies,
    IReadOnlyList<SharedResourceSummaryDto> SharedResources,
    IReadOnlyList<CircularDependencyGroupDto> CircularDependencyGroups,
    IReadOnlyList<HealthFindingItemDto> ImportantFindings,
    IReadOnlyList<string> Limitations);

public sealed record MatrixModuleDto(
    string ModuleKey,
    string Label,
    string DetectionBasis,
    int FileCount,
    int SymbolCount,
    int OutgoingTotal,
    int IncomingTotal,
    bool InCycle);

public sealed record MatrixCellDto(
    string SourceModuleKey,
    string TargetModuleKey,
    int PrimaryCount,
    int FileDependencyCount,
    int TotalSymbolReferences,
    int MethodCallCount,
    int FunctionCallCount,
    int PropertyReadCount,
    int PropertyWriteCount,
    int PropertyReadWriteCount,
    int SignalCount);

public sealed record DependencyMatrixDto(
    string CommitSha,
    string Metric,
    string MetricLayer, // file | symbol
    IReadOnlyList<string> AppliedResolutionStatuses,
    int TotalModules,
    int Page,
    int PageSize,
    int TotalDirectionalRelationships,
    IReadOnlyList<MatrixModuleDto> Modules,
    IReadOnlyList<MatrixCellDto> Cells);

public sealed record DependencyPathEdgeDto(
    string SourceKey,
    string TargetKey,
    string SourceLabel,
    string TargetLabel,
    string RelationshipLayer, // file | symbol
    string RelationKind,
    string ResolutionStatus,
    string? SourceFilePath,
    CodeRangeDto? SourceRange);

public sealed record DependencyPathDto(int Hops, IReadOnlyList<DependencyPathEdgeDto> Edges);

public sealed record DependencyPathResultDto(
    string CommitSha,
    string Status, // found | not_found | search_incomplete
    string? Reason,
    string SourceType,
    string SourceId,
    string TargetType,
    string TargetId,
    int MaxDepth,
    int VisitedNodeCount,
    int TraversalBudget,
    IReadOnlyList<DependencyPathDto> Paths,
    string? ReverseStatus,
    IReadOnlyList<DependencyPathDto> ReversePaths);

public sealed record HotspotFileDto(string NodeKey, string FilePath, string NodeSubtype, string ModuleKey, int MetricCount, int InDegree, int OutDegree, bool InCycle);
public sealed record HotspotSymbolDto(string SymbolId, string Name, string QualifiedName, string SymbolKind, string FilePath, string ModuleKey, int ReferenceCount, int ReadCount, int WriteCount, int ReadWriteCount);
public sealed record HotspotModuleDto(string ModuleKey, string Label, int MetricCount, int FileCount, bool InCycle, int CriticalFindingCount);

public sealed record ArchitectureHotspotsDto(
    string CommitSha,
    string? BaseCommitSha,
    string ObservationDisclaimer,
    IReadOnlyList<HotspotFileDto> HighestFileFanIn,
    IReadOnlyList<HotspotFileDto> HighestFileFanOut,
    IReadOnlyList<HotspotSymbolDto> MostReferencedFunctions,
    IReadOnlyList<HotspotSymbolDto> MostAccessedVariables,
    IReadOnlyList<SharedResourceSummaryDto> SharedResources,
    IReadOnlyList<HotspotModuleDto> CircularDependencyModules,
    IReadOnlyList<HotspotModuleDto> CriticalFindingModules,
    IReadOnlyList<HotspotFileDto> FrequentlyChangedFiles,
    IReadOnlyList<HotspotModuleDto> PotentiallyAffectedModules);

public sealed record AiContextExportSections
{
    public bool ProjectMetadata { get; init; } = true;
    public bool DirectoryTree { get; init; } = true;
    public bool Modules { get; init; } = true;
    public bool SceneHierarchy { get; init; } = true;
    public bool FileDependencyGraph { get; init; } = true;
    public bool ModuleDependencyGraph { get; init; } = true;
    public bool Symbols { get; init; } = true;
    public bool References { get; init; } = true;
    public bool Signals { get; init; } = true;
    public bool SourceEvidence { get; init; } = true;
    public bool HealthReport { get; init; } = true;
    public bool Findings { get; init; } = true;
    public bool Diagnostics { get; init; } = true;
    public bool AiAdvisory { get; init; } = false;
    public bool RevisionChanges { get; init; } = true;
}

public sealed record AiContextExportRequest
{
    public string? CommitSha { get; init; }
    public string? BaseCommitSha { get; init; }
    public string Scope { get; init; } = "full_project"; // full_project | modules | file | symbol | neighborhood | filtered_graph | change_impact | findings | revision_comparison
    public string Format { get; init; } = "json"; // json | xml | markdown | zip
    public string Preset { get; init; } = "compact"; // compact | detailed
    public string? OutputLocale { get; init; }
    public IReadOnlyList<string>? ModuleKeys { get; init; }
    public IReadOnlyList<string>? FilePaths { get; init; }
    public IReadOnlyList<string>? SymbolIds { get; init; }
    public IReadOnlyList<string>? FindingIds { get; init; }
    public string? FocusNodeKey { get; init; }
    public FilteredGraphFilterSpec? GraphFilter { get; init; }
    public string Direction { get; init; } = "both";
    public int TraversalDepth { get; init; } = 1;
    public long? MaxBytes { get; init; }
    public int? MaxRecords { get; init; }
    public AiContextExportSections? Sections { get; init; }
    public bool IncludeSourceExcerpts { get; init; } = false;
    public bool IncludeFullSource { get; init; } = false;
}

public sealed record AiContextExportEstimateDto(
    string CommitSha,
    string Scope,
    string Format,
    int EstimatedRecords,
    int EstimatedFiles,
    long EstimatedBytes,
    int EstimatedTokens,
    bool IsEstimate,
    bool RecommendsZipPack,
    IReadOnlyList<string> Warnings);

public sealed record AiContextExportItemDto(
    Guid Id,
    Guid ProjectId,
    string Format,
    string Scope,
    string Preset,
    string Status,
    string? CommitSha,
    string? BaseCommitSha,
    string OutputLocale,
    bool IncludeFullSource,
    string? CompletenessStatus,
    Guid? JobId,
    string? FileName,
    long? SizeBytes,
    string? Sha256Checksum,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt,
    string? ProvenanceJson);
