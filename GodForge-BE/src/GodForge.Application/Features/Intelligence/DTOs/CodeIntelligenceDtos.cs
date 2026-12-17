namespace GodForge.Application.Features.Intelligence.DTOs;

/// <summary>
/// An exact source range expressed in 1-based lines and 1-based UTF-16 columns.
/// </summary>
/// <remarks>
/// The end position is exclusive and the column convention matches the
/// JavaScript string model used by the frontend, so the frontend can slice the
/// raw source without a coordinate conversion.
/// </remarks>
public sealed record CodeRangeDto(
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn);

/// <summary>
/// A symbol declaration of an analyzed revision.
/// </summary>
public sealed record CodeSymbolDto(
    string SymbolId,
    string FilePath,
    string SymbolKind,
    string Name,
    string QualifiedName,
    string? ParentSymbolId,
    string ScopePath,
    string? DeclaredType,
    string? Signature,
    CodeRangeDto DeclarationRange,
    CodeRangeDto IdentifierRange,
    string? ModuleKey);

/// <summary>
/// A symbol usage of an analyzed revision.
/// </summary>
public sealed record CodeReferenceDto(
    string ReferenceId,
    string SourceFilePath,
    string? SourceSymbolId,
    string? TargetSymbolId,
    string? TargetFilePath,
    string? TargetName,
    string ReferenceKind,
    string ResolutionStatus,
    string? EvidenceJson,
    int CandidateCount,
    CodeRangeDto Range,
    CodeRangeDto IdentifierRange,
    string? ModuleKey);

/// <summary>
/// A derived architecture module of an analyzed revision.
/// </summary>
public sealed record CodeModuleDto(
    string ModuleKey,
    string Label,
    string DetectionBasis,
    int FileCount,
    int SceneCount,
    int ScriptCount,
    int ResourceCount,
    int AssetCount,
    int SymbolCount,
    int ReferenceCount);

/// <summary>
/// An aggregated relationship between two derived architecture modules.
/// </summary>
public sealed record CodeModuleEdgeDto(
    string SourceModuleKey,
    string TargetModuleKey,
    string RelationKind,
    int ReferenceCount,
    int FileEdgeCount);

/// <summary>
/// The architecture overview of an analyzed revision.
/// </summary>
/// <remarks>
/// This is the default view of the Code Intelligence workspace. It shows the
/// derived modules and their aggregated relationships instead of every
/// individual resource, so a large project stays readable at normal zoom.
/// </remarks>
public sealed record ArchitectureOverviewDto(
    string CommitSha,
    string? ProjectRootPath,
    string? ProjectName,
    string? MainScene,
    IReadOnlyList<string> AutoloadNames,
    string ParserVersion,
    string ResolverVersion,
    IReadOnlyList<CodeModuleDto> Modules,
    IReadOnlyList<CodeModuleEdgeDto> Edges,
    int SymbolCount,
    int ReferenceCount,
    int UnresolvedReferenceCount);

/// <summary>
/// The evidence of a single relationship between two files or modules.
/// </summary>
public sealed record RelationshipEvidenceDto(
    string SourceFilePath,
    string TargetFilePath,
    string RelationKind,
    int ReferenceCount,
    string ResolutionStatus,
    IReadOnlyList<CodeReferenceDto> References,
    IReadOnlyList<CodeSymbolDto> SourceSymbols,
    IReadOnlyList<CodeSymbolDto> TargetSymbols,
    int Page, int PageSize, string? KindFilter, bool ResolvedOnly);

/// <summary>
/// One file-level relationship that underlies an aggregated module edge.
/// </summary>
/// <remarks>
/// A module edge is a projection of real file-level relationships. This DTO
/// makes the projection reversible: every module edge can be drilled down to
/// the file relationships that establish it, and every file relationship can
/// then be drilled down to the exact code reference.
/// </remarks>
public sealed record ModuleFileRelationshipDto(
    string SourceFilePath,
    string TargetFilePath,
    string RelationKind,
    int ReferenceCount,
    string ResolutionStatus);

/// <summary>
/// The underlying file relationships of an aggregated module edge.
/// </summary>
public sealed record RelationshipKindCountDto(string RelationKind, int ReferenceCount, int FileRelationshipCount);

public sealed record FeatureGraphDto(
    string CommitSha, string ModuleKey, int FilePage, int FilePageSize, int TotalFiles,
    string? FocusNodeKey, int RelationshipPage, int RelationshipPageSize, int TotalRelationships,
    IReadOnlyList<GraphNodeItemDto> Files, IReadOnlyList<GraphNodeItemDto> Nodes,
    IReadOnlyList<GraphEdgeItemDto> Edges);

public sealed record ModuleRelationshipEvidenceDto(
    string SourceModuleKey,
    string TargetModuleKey,
    string RelationKind,
    int TotalReferenceCount,
    int FileRelationshipCount,
    bool IsTruncated,
    IReadOnlyList<ModuleFileRelationshipDto> FileRelationships,
    IReadOnlyList<RelationshipKindCountDto> KindCounts,
    int TotalFilePairs, int Page, int PageSize);

/// <summary>
/// A symbol together with the declaration site and its navigation targets.
/// </summary>
public sealed record SymbolDefinitionDto(
    CodeSymbolDto Symbol,
    IReadOnlyList<CodeSymbolDto> Candidates);

/// <summary>
/// The result of a "find all references" query.
/// </summary>
public sealed record SymbolReferencesDto(
    string SymbolId,
    string SymbolName,
    string QualifiedName,
    string SymbolKind,
    string FilePath,
    CodeRangeDto IdentifierRange,
    IReadOnlyList<CodeReferenceDto> References,
    bool IsTruncated,
    int TotalCount);

/// <summary>
/// One node of a bounded function call hierarchy.
/// </summary>
public sealed record CallHierarchyNodeDto(
    string SymbolId,
    string Name,
    string QualifiedName,
    string SymbolKind,
    string FilePath,
    string? ModuleKey,
    string? DeclaredType,
    string ResolutionStatus,
    int Depth,
    CodeRangeDto IdentifierRange);

/// <summary>
/// The bounded call hierarchy of a function.
/// </summary>
public sealed record CallHierarchyDto(
    string RootSymbolId,
    string RootName,
    string QualifiedName,
    string FilePath,
    int Depth,
    bool IsTruncated,
    IReadOnlyList<CallHierarchyNodeDto> Callers,
    IReadOnlyList<CallHierarchyNodeDto> Callees);

/// <summary>
/// A signal declaration together with its emission and connection evidence.
/// </summary>
public sealed record SignalRelationshipDto(
    string SignalName,
    string? DeclaringFilePath,
    string? DeclaringSymbolId,
    string? DeclaredParameters,
    IReadOnlyList<CodeReferenceDto> Emissions,
    IReadOnlyList<CodeReferenceDto> Connections,
    IReadOnlyList<CodeReferenceDto> Callbacks,
    IReadOnlyList<string> ReceiverFilePaths,
    int EmissionCount, int ConnectionCount, bool IsTruncated);

/// <summary>
/// The usages of a variable or property, split by access kind.
/// </summary>
public sealed record VariableUsageDto(
    string SymbolId,
    string Name,
    string QualifiedName,
    string SymbolKind,
    string? DeclaredType,
    string FilePath,
    CodeRangeDto IdentifierRange,
    IReadOnlyList<CodeReferenceDto> Reads,
    IReadOnlyList<CodeReferenceDto> Writes,
    IReadOnlyList<CodeReferenceDto> ReadWrites,
    IReadOnlyList<string> AccessorFilePaths,
    int ReadCount, int WriteCount, int ReadWriteCount, int TotalCount, int Page, int PageSize);
