namespace GodForge.Application.Common.Models.Analysis;

/// <summary>
/// Canonical symbol kinds produced by the deterministic code intelligence pipeline.
///
/// The values are stable strings because they are persisted in PostgreSQL and
/// returned to the frontend; they must never be renamed without a data
/// migration.
/// </summary>
public static class CodeSymbolKinds
{
    public const string Class = "class";
    public const string InnerClass = "inner_class";
    public const string Function = "function";
    public const string Method = "method";
    public const string StaticMethod = "static_method";
    public const string Parameter = "parameter";
    public const string MemberVariable = "member_variable";
    public const string LocalVariable = "local_variable";
    public const string Constant = "constant";
    public const string ExportedProperty = "exported_property";
    public const string Signal = "signal";
    public const string Enum = "enum";
    public const string EnumMember = "enum_member";
    public const string Autoload = "autoload";
}

/// <summary>
/// Canonical reference kinds produced by the deterministic code intelligence pipeline.
/// </summary>
public static class CodeReferenceKinds
{
    public const string MethodCall = "method_call";
    public const string FunctionCall = "function_call";
    public const string PropertyRead = "property_read";
    public const string PropertyWrite = "property_write";
    public const string PropertyReadWrite = "property_read_write";
    public const string ClassReference = "class_reference";
    public const string Instantiation = "instantiation";
    public const string SignalEmit = "signal_emit";
    public const string SignalConnect = "signal_connect";
    public const string SignalDisconnect = "signal_disconnect";
    public const string CallbackReference = "callback_reference";
    public const string Inheritance = "inheritance";
    public const string Override = "override";
    public const string SceneScriptAttachment = "scene_script_attachment";
    public const string ResourceLoad = "resource_load";
    public const string ConstantUsage = "constant_usage";
}

/// <summary>
/// Explicit resolution states for a symbol reference.
///
/// GodForge never fabricates a numeric confidence score. Every reference is
/// either resolved from deterministic evidence, reported as having several
/// possible targets, supported only by limited inference, inherently dynamic,
/// unresolved, or pointing outside the analyzed source.
/// </summary>
public static class CodeResolutionStatuses
{
    /// <summary>Deterministic evidence identifies exactly one target declaration.</summary>
    public const string Resolved = "resolved";

    /// <summary>More than one valid target exists; the reference stays ambiguous.</summary>
    public const string MultipleCandidates = "multiple_candidates";

    /// <summary>The target is supported by limited static inference (e.g. declared type only).</summary>
    public const string Inferred = "inferred";

    /// <summary>Runtime behaviour prevents reliable static resolution.</summary>
    public const string Dynamic = "dynamic";

    /// <summary>There is not enough information to identify a target.</summary>
    public const string Unresolved = "unresolved";

    /// <summary>The target belongs to the engine or an external library outside the analyzed source.</summary>
    public const string External = "external";
}

/// <summary>
/// A half-open source range expressed in 1-based line and 1-based column numbers.
///
/// <para>
/// <b>Coordinate convention.</b> Columns count UTF-16 code units inside the
/// physical line, matching the JavaScript string model used by the frontend
/// (<c>String.prototype.slice</c>). Lines are 1-based. The end position is
/// exclusive: it addresses the first character <em>after</em> the range, so
/// <c>Range(1, 1, 1, 4)</c> covers the three characters <c>abc</c>.
/// </para>
///
/// <para>
/// The convention is stable across CRLF and LF files because a line never
/// contains its terminator. Tabs are counted as a single column, matching the
/// raw source text, so a range always maps back onto the exact bytes the
/// developer sees in the repository.
/// </para>
/// </summary>
public sealed record CodeSourceRange(int StartLine, int StartColumn, int EndLine, int EndColumn)
{
    public static CodeSourceRange Empty { get; } = new(0, 0, 0, 0);

    public bool IsEmpty => StartLine <= 0 || (StartLine == EndLine && StartColumn >= EndColumn);

    /// <summary>Number of physical lines the range spans.</summary>
    public int LineCount => IsEmpty ? 0 : Math.Max(1, EndLine - StartLine + 1);

    /// <summary>True when the range lies inside a single physical line.</summary>
    public bool IsSingleLine => !IsEmpty && StartLine == EndLine;

    public override string ToString() => $"{StartLine}:{StartColumn}-{EndLine}:{EndColumn}";
}

/// <summary>
/// A symbol declaration discovered by the deterministic parser.
/// </summary>
/// <param name="SymbolId">
/// Stable identity derived from the repository-relative file path, the
/// qualified name and the symbol kind. The name alone is never the identity,
/// so two functions called <c>add_item</c> in different files remain distinct.
/// </param>
public sealed record ParsedCodeSymbol(
    string SymbolId,
    string FilePath,
    string Kind,
    string Name,
    string QualifiedName,
    string? ParentSymbolId,
    string ScopePath,
    string? DeclaredType,
    string? Signature,
    CodeSourceRange DeclarationRange,
    CodeSourceRange IdentifierRange,
    bool IsDefinition,
    string? ContainerHash,
    /// <summary>
    /// How the declared type was established: <c>declared</c> for an explicit
    /// annotation, <c>inferred</c> for a type derived from the initializer and
    /// <c>none</c> when the declaration carries no type.
    /// </summary>
    /// <remarks>
    /// The origin is part of the evidence of every relationship that relies on
    /// the type. A reference resolved through an inferred type is never
    /// presented as if the type had been stated.
    /// </remarks>
    string TypeOrigin = "none");

/// <summary>
/// A symbol usage discovered by the deterministic parser.
/// </summary>
public sealed record ParsedCodeReference(
    string ReferenceId,
    string SourceFilePath,
    string? SourceSymbolId,
    CodeSourceRange Range,
    CodeSourceRange IdentifierRange,
    string ReferenceKind,
    string ResolutionStatus,
    string? TargetSymbolId,
    string? TargetFilePath,
    string? TargetName,
    string? EvidenceJson,
    int CandidateCount,
    /// <summary>
    /// The lexical scope chain that contains the reference.
    /// </summary>
    /// <remarks>
    /// The chain is the decisive evidence for visibility. It is recorded while
    /// the token stream is walked, so it is exact and never inferred from a
    /// name or a line number.
    /// </remarks>
    string ScopePath = "");

/// <summary>
/// A discovered Godot project root and the repository-relative paths that
/// belong to it.
/// </summary>
public sealed record GodotProjectInfo(
    string? ProjectRootPath,
    string? ProjectFilePath,
    string? ProjectName,
    string? GodotVersion,
    string? MainScene,
    IReadOnlyList<string> CandidateProjectRoots,
    IReadOnlyList<string> AutoloadPaths);

/// <summary>
/// A derived architecture module. Modules are discovered from real project
/// evidence; the labels are neutral folder or cluster names and never assert a
/// business domain that the code does not prove.
/// </summary>
public sealed record ParsedCodeModule(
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
/// An aggregated relationship between two modules. Every edge is derived from
/// real file-level or symbol-level relationships and keeps the underlying
/// reference count so a module edge can always be drilled down.
/// </summary>
public sealed record ParsedCodeModuleEdge(
    string SourceModuleKey,
    string TargetModuleKey,
    string RelationKind,
    int ReferenceCount,
    int FileEdgeCount);
