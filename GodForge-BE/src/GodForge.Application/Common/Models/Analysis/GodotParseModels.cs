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
    ParsedAssetImport? ImportMetadata);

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
    IReadOnlyList<ParsedDiagnostic> Diagnostics);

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

public sealed record EvaluatedHealthResult(
    string RuleSetVersion,
    int OverallScore,
    HealthCategoryScores Categories,
    int CriticalCount,
    int WarningCount,
    int InfoCount,
    IReadOnlyList<EvaluatedHealthFinding> Findings);
