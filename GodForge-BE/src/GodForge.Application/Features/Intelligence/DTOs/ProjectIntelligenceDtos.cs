namespace GodForge.Application.Features.Intelligence.DTOs;

public sealed record RevisionSummaryDto(
    Guid SnapshotId,
    string CommitSha,
    string ShortSha,
    string? BranchName,
    string Status,
    int? HealthScore,
    int CriticalCount,
    int WarningCount,
    int InfoCount,
    int SceneCount,
    int ScriptCount,
    int AssetCount,
    int DependencyCount,
    string? ParserVersion,
    string? RuleSetVersion,
    string? ExecutionMode,
    DateTimeOffset CreatedAt);

public sealed record ValidationDiagnosticDto(
    string FilePath,
    string Severity,
    string Code,
    string Message,
    int? Line,
    int? Column);

public sealed record RevisionValidationDto(
    string CommitSha,
    string ValidationStatus,
    string ParserVersion,
    string? GodotVersion,
    string? ProjectName,
    int FileCount,
    int SceneCount,
    int ScriptCount,
    int AssetCount,
    int ResourceCount,
    int DependencyCount,
    IReadOnlyList<ValidationDiagnosticDto> Diagnostics,
    DateTimeOffset AnalyzedAt);

public sealed record SceneSummaryDto(
    Guid Id,
    string FilePath,
    string SceneName,
    int? FormatVersion,
    string? Uid,
    string? RootNodeName,
    string? RootNodeType,
    int NodeCount,
    int ConnectionCount,
    int FindingCount,
    DateTimeOffset ParsedAt);

public sealed record SceneNodeReferenceDto(
    string PropertyName,
    string ReferenceType,
    string? TargetPath,
    string? TargetUid,
    bool TargetExists);

public sealed record SceneNodeDto(
    Guid Id,
    string NodePath,
    string NodeName,
    string NodeType,
    string ParentPath,
    int Depth,
    int NodeOrder,
    string? ScriptPath,
    IReadOnlyList<string> Groups,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyList<SceneNodeReferenceDto> References,
    int WarningCount);

public sealed record SceneConnectionDto(
    Guid Id,
    string SignalName,
    string FromNodePath,
    string ToNodePath,
    string MethodName,
    int? Flags);

public sealed record SceneDetailDto(
    SceneSummaryDto Scene,
    IReadOnlyList<SceneNodeDto> Nodes,
    IReadOnlyList<SceneConnectionDto> Connections,
    IReadOnlyList<HealthFindingItemDto> RelatedFindings);

public sealed record ScriptSymbolDto(string SymbolType, string Name, string? Signature, int? LineNumber);

public sealed record ScriptSummaryDto(
    Guid Id,
    string FilePath,
    string? ClassName,
    string? ExtendsType,
    int LineCount,
    int PublicMethodCount,
    int SignalCount,
    int ExportedPropertyCount,
    IReadOnlyList<ScriptSymbolDto> Symbols);

public sealed record ProjectAssetDto(
    Guid Id,
    string FilePath,
    string FileName,
    string AssetType,
    long FileSizeBytes,
    string? MimeType,
    string FileHash,
    int UsageCount,
    IReadOnlyList<string> ReferencedBy,
    bool IsDuplicate,
    bool IsOrphan,
    Guid? VaultAssetId,
    string? VaultVisibility,
    int? Width = null,
    int? Height = null,
    string? ModuleKey = null,
    int FindingCount = 0);

public sealed record GraphNodeItemDto(
    string NodeKey,
    string NodeType,
    string FilePath,
    string Label,
    int InDegree,
    int OutDegree,
    bool IsMissing,
    bool InCycle);

public sealed record GraphEdgeItemDto(
    string SourceNodeKey,
    string TargetNodeKey,
    string Relation,
    decimal Weight);

public sealed record BoundedDependencyGraphDto(
    Guid GraphSnapshotId,
    string CommitSha,
    string GraphHash,
    int TotalNodes,
    int TotalEdges,
    int CycleCount,
    bool IsTruncated,
    string? FocusNodeKey,
    bool ImpactMode,
    IReadOnlyList<GraphNodeItemDto> Nodes,
    IReadOnlyList<GraphEdgeItemDto> Edges,
    IReadOnlyList<string> ImpactedNodeKeys);

public sealed record HealthFindingItemDto(
    Guid Id,
    string StableFindingKey,
    string RuleCode,
    string Category,
    string Severity,
    string? FilePath,
    string? NodePath,
    string Message,
    string? Recommendation,
    bool IsSuppressed,
    string CollaborationStatus,
    string Priority,
    Guid? AssigneeUserId,
    DateTimeOffset? DueDate,
    DateTimeOffset CreatedAt);

public sealed record RevisionHealthDto(
    Guid ReportId,
    string CommitSha,
    int OverallScore,
    int StructureScore,
    int DependencyScore,
    int AssetScore,
    int SecurityScore,
    int MaintainabilityScore,
    int TotalIssues,
    int CriticalCount,
    int WarningCount,
    int InfoCount,
    string ParserVersion,
    string RuleSetVersion,
    string AnalysisProfileKey,
    string ExecutionMode,
    DateTimeOffset CreatedAt,
    IReadOnlyList<HealthFindingItemDto> Findings,
    int? ReparsedFileCount = null,
    int? ReusedFileCount = null,
    double? ParseDurationMs = null,
    string? FallbackReason = null);

public sealed record SceneDiffEntryDto(
    string ScenePath,
    string ChangeType, // added | removed | modified
    IReadOnlyList<string> AddedNodes,
    IReadOnlyList<string> RemovedNodes,
    IReadOnlyList<string> ModifiedNodes,
    IReadOnlyList<string> AddedConnections,
    IReadOnlyList<string> RemovedConnections);

public sealed record RevisionComparisonDto(
    Guid ComparisonId,
    string BaseCommitSha,
    string HeadCommitSha,
    int? BaseHealthScore,
    int? HeadHealthScore,
    int HealthScoreDelta,
    IReadOnlyList<SceneDiffEntryDto> SceneChanges,
    IReadOnlyList<string> AddedFiles,
    IReadOnlyList<string> RemovedFiles,
    IReadOnlyList<string> AddedDependencies,
    IReadOnlyList<string> RemovedDependencies,
    IReadOnlyList<HealthFindingItemDto> NewFindings,
    IReadOnlyList<HealthFindingItemDto> ResolvedFindings,
    DateTimeOffset GeneratedAt,
    string? BaseRuleSetVersion = null,
    string? HeadRuleSetVersion = null,
    string? BaseParserVersion = null,
    string? HeadParserVersion = null,
    bool RuleSetCompatible = true,
    string? CompatibilityWarning = null);

public sealed record SearchResultItemDto(
    Guid Id,
    Guid ProjectId,
    string EntityType,
    Guid EntityId,
    string Title,
    string? Subtitle,
    string? Path,
    DateTimeOffset UpdatedAt,
    Guid? OrganizationId = null,
    string? ProjectName = null,
    string? RouteHint = null);
