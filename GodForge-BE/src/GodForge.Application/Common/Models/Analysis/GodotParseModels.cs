namespace GodForge.Application.Common.Models.Analysis;

public sealed record ParsedNodeProperty(string Name, string ValueJson, string ValueHash);

public sealed record ParsedNodeReference(string PropertyName, string ReferenceType, string? TargetPath, string? TargetUid, bool TargetExists);

public sealed record ParsedSceneNode(
    string NodePath,
    string NodeName,
    string NodeType,
    string ParentPath,
    int Depth,
    int NodeOrder,
    string? ScriptPath,
    IReadOnlyList<string> Groups,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyList<ParsedNodeReference> References);

public sealed record ParsedSceneConnection(
    string SignalName,
    string FromNodePath,
    string ToNodePath,
    string MethodName,
    int? Flags);

public sealed record ParsedScene(
    string FilePath,
    string SceneName,
    int? FormatVersion,
    string? Uid,
    int? LoadSteps,
    string? RootNodeName,
    string? RootNodeType,
    string FileHash,
    IReadOnlyList<ParsedSceneNode> Nodes,
    IReadOnlyList<ParsedSceneConnection> Connections);

public sealed record ParsedScriptSymbol(
    string SymbolType,
    string Name,
    string? Signature,
    int LineNumber);

public sealed record ParsedScript(
    string FilePath,
    string? ClassName,
    string? ExtendsType,
    int LineCount,
    int PublicMethodCount,
    int SignalCount,
    int ExportedPropertyCount,
    string FileHash,
    IReadOnlyList<ParsedScriptSymbol> Symbols);

public sealed record ParsedResource(
    string FilePath,
    string ResourceType,
    string? Uid,
    string FileHash,
    IReadOnlyDictionary<string, string> Properties);

public sealed record ParsedAssetImport(
    string? Importer,
    string? ImportType,
    string? Uid,
    string? SourceFile,
    IReadOnlyList<string> DestFiles);

public sealed record ParsedAsset(
    string FilePath,
    string FileName,
    string AssetType,
    long FileSizeBytes,
    string MimeType,
    string FileHash,
    ParsedAssetImport? ImportMetadata,
    string? DimensionsJson = null);

public sealed record ParsedDependency(
    string SourceType,
    string SourcePath,
    string TargetType,
    string TargetPath,
    string Relation,
    bool IsMissing);

public sealed record ParsedDiagnostic(
    string FilePath,
    string Severity,
    string Code,
    string Message,
    int? Line,
    int? Column);

/// <summary>
/// The canonical result of parsing a revision.
///
/// <para>
/// Every downstream projection — the dependency graph, the health rules, the
/// architecture modules, the API surface and the UI — is derived from this
/// single result. No component infers its own dependency relationships, so
/// two views can never disagree about the architecture of the project.
/// </para>
/// </summary>
public sealed record GodotParseResult(
    string ParserVersion,
    string ValidationStatus,
    bool HasProjectGodot,
    string? ProjectName,
    string? GodotVersion,
    string? MainScene,
    string InputHash,
    int TotalFileCount,
    long TotalBytes,
    IReadOnlyList<ParsedScene> Scenes,
    IReadOnlyList<ParsedScript> Scripts,
    IReadOnlyList<ParsedResource> Resources,
    IReadOnlyList<ParsedAsset> Assets,
    IReadOnlyList<ParsedDependency> Dependencies,
    IReadOnlyList<ParsedDiagnostic> Diagnostics,
    // ---- Code intelligence -------------------------------------------------
    // The Godot project root the analysis was performed against. It is not
    // necessarily the repository root, so every `res://` path must be resolved
    // through it.
    string? ProjectRootPath = null,
    IReadOnlyList<string>? CandidateProjectRoots = null,
    bool IsProjectRootAmbiguous = false,
    IReadOnlyList<ParsedCodeSymbol>? Symbols = null,
    IReadOnlyList<ParsedCodeReference>? References = null,
    IReadOnlyList<ParsedCodeModule>? Modules = null,
    IReadOnlyList<ParsedCodeModuleEdge>? ModuleEdges = null,
    IReadOnlyList<string>? AutoloadNames = null,
    string? ResolverVersion = null);

public sealed record IncrementalParseResult(
    GodotParseResult Result,
    string ExecutionMode,
    int ReparsedFileCount,
    int ReusedFileCount);

public sealed record HealthCategoryScores(
    int Structure,
    int Dependency,
    int Asset,
    int Security,
    int Maintainability);

public sealed record EvaluatedHealthFinding(
    string StableFindingKey,
    string RuleCode,
    string RuleVersion,
    string Category,
    string Severity,
    string? FilePath,
    string? NodePath,
    string Message,
    string Recommendation,
    string? EvidenceJson,
    bool IsSuppressed);

public static class RuleEvaluationStatus
{
    public const string Completed = "completed";
    public const string Skipped = "skipped";
    public const string Unsupported = "unsupported";
    public const string Partial = "partial";
    public const string Failed = "failed";
}

public sealed record RuleEvaluationRecord(
    string RuleCode,
    string Status,
    int CoveredFileCount,
    IReadOnlySet<string>? FailedFilePaths = null,
    string? Detail = null);

public sealed record EvaluatedHealthResult(
    string RuleSetVersion,
    int OverallScore,
    HealthCategoryScores Categories,
    int CriticalCount,
    int WarningCount,
    int InfoCount,
    IReadOnlyList<EvaluatedHealthFinding> Findings,
    IReadOnlySet<string>? EvaluatedRuleCodes = null,
    IReadOnlyList<RuleEvaluationRecord>? RuleEvaluations = null,
    IReadOnlySet<string>? CoveredFilePaths = null);
