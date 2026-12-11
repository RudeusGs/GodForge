using GodForge.Application.Common.Models.Analysis;
using GodForge.Infrastructure.Analysis.Gdscript;

namespace GodForge.Infrastructure.Analysis.Gdscript;

/// <summary>
/// The canonical code intelligence analysis for one revision.
///
/// <para>
/// This is the single authoritative source for every symbol, reference and
/// module projection in GodForge. The dependency graph builder, the health
/// engine, the API surface and the UI all project from this result, so no two
/// components can infer incompatible relationships.
/// </para>
/// </summary>
public sealed record CodeIntelligenceResult(
    string ParserVersion,
    string ResolverVersion,
    IReadOnlyList<ParsedCodeSymbol> Symbols,
    IReadOnlyList<ParsedCodeReference> References,
    IReadOnlyList<ParsedCodeModule> Modules,
    IReadOnlyList<ParsedCodeModuleEdge> ModuleEdges,
    IReadOnlyList<string> Warnings)
{
    public static CodeIntelligenceResult Empty { get; } = new(
        "1.0.0", "1.0.0", [], [], [], [], []);
}

/// <summary>
/// The canonical deterministic code intelligence pipeline for GDScript.
///
/// <para>
/// The pipeline runs in four deterministic stages:
/// </para>
/// <list type="number">
/// <item><description>Tokenize every script.</description></item>
/// <item><description>Extract declarations and their lexical scopes.</description></item>
/// <item><description>Extract usages with their exact source ranges.</description></item>
/// <item><description>Resolve usages against the declarations of the revision.</description></item>
/// </list>
///
/// <para>
/// Resolution happens <em>after</em> every file has been indexed, because a
/// declaration in a later file may be the target of a reference in an earlier
/// one. The result is therefore independent of the order in which files are
/// processed, which keeps the analysis reproducible.
/// </para>
/// </summary>
public sealed class GdscriptCodeIntelligencePipeline
{
    /// <summary>Version of the extraction pipeline.</summary>
    public const string CurrentPipelineVersion = "1.0.0";

    private readonly GdscriptSymbolExtractor _symbolExtractor = new();
    private readonly GdscriptReferenceExtractor _referenceExtractor = new();
    private readonly GdscriptSymbolResolver _resolver = new();

    /// <summary>
    /// Analyses every GDScript file of a revision.
    /// </summary>
    /// <param name="files">The GDScript sources to analyse, keyed by repository-relative path.</param>
    /// <param name="projectRootPath">The discovered Godot project root, relative to the repository root.</param>
    /// <param name="autoloadNames">Autoload singleton names declared in the manifest.</param>
    /// <param name="autoloadFiles">Maps an autoload name onto the script implementing it.</param>
    /// <param name="allFilePaths">
    /// Every repository-relative file path of the revision. The module
    /// projection is built from the complete inventory so a module reflects
    /// its scenes, resources and assets, not only its scripts.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public CodeIntelligenceResult Analyze(
        IReadOnlyDictionary<string, string> files,
        string? projectRootPath,
        IReadOnlyCollection<string>? autoloadNames,
        IReadOnlyDictionary<string, string>? autoloadFiles,
        IReadOnlyCollection<string>? allFilePaths = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);

        var warnings = new List<string>();
        var symbols = new List<ParsedCodeSymbol>();
        var rawReferences = new List<ParsedCodeReference>();
        var symbolsByFile = new Dictionary<string, List<ParsedCodeSymbol>>(StringComparer.Ordinal);
        var scopePathsByFile = new Dictionary<string, IReadOnlyDictionary<int, string>>(StringComparer.Ordinal);

        // Stage 1 + 2 + 3: extract declarations and usages for every file.
        // Hoist resource target map outside the loop to keep extraction O(N) instead of O(N^2).
        var resourceTargets = BuildResourceTargets(files, projectRootPath);
        foreach (var (filePath, source) in files.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var tokenizer = new GdscriptTokenizer();
            var tokens = tokenizer.Tokenize(source);
            if (tokenizer.Errors.Count > 0)
            {
                foreach (var error in tokenizer.Errors)
                    warnings.Add($"{filePath}: {error}");
            }

            var fileSymbols = _symbolExtractor.Extract(filePath, source);
            var fileSymbolList = fileSymbols.ToList();
            symbols.AddRange(fileSymbolList);
            symbolsByFile[filePath] = fileSymbolList;

            // The lexical scope chain of every line of the file. It is the
            // decisive evidence for visibility, so it is captured from the very
            // same token walk that produced the declarations.
            var fileScopePaths = _symbolExtractor.LineScopes;
            scopePathsByFile[filePath] = fileScopePaths;

            // The scope resolver maps a source line onto the innermost symbol
            // that contains it, so every reference is attributed to the
            // declaration that owns it.
            var scopeResolver = BuildScopeResolver(fileSymbolList);

            var fileReferences = _referenceExtractor.Extract(
                filePath,
                source,
                scopeResolver,
                resourceTargets,
                _symbolExtractor.ScopePathOfLine);
            rawReferences.AddRange(fileReferences);
        }

        // Stage 4: resolve every reference against the whole revision.
        _resolver.BuildIndex(symbols, autoloadNames, autoloadFiles, scopePathsByFile);

        var references = new List<ParsedCodeReference>(rawReferences.Count);
        foreach (var reference in rawReferences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceSymbols = symbolsByFile.GetValueOrDefault(reference.SourceFilePath, []);
            references.Add(_resolver.Resolve(reference, sourceSymbols));
        }

        var modules = CodeModuleProjection.Project(
            allFilePaths ?? files.Keys.ToList(), symbols, references, projectRootPath);
        var moduleEdges = CodeModuleProjection.ProjectEdges(symbols, references, modules, projectRootPath);

        return new CodeIntelligenceResult(
            CurrentPipelineVersion,
            GdscriptSymbolResolver.CurrentResolverVersion,
            symbols,
            references,
            modules,
            moduleEdges,
            warnings);
    }

    /// <summary>
    /// Builds the mapping from a source line onto the innermost enclosing symbol.
    /// </summary>
    private static Func<int, string?> BuildScopeResolver(IReadOnlyList<ParsedCodeSymbol> fileSymbols)
    {
        // Declarations that can contain other declarations, ordered by their
        // declaration range so the innermost one wins.
        var containers = fileSymbols
            .Where(s => s.Kind is CodeSymbolKinds.Class or CodeSymbolKinds.InnerClass
                or CodeSymbolKinds.Function or CodeSymbolKinds.Method or CodeSymbolKinds.StaticMethod)
            .OrderBy(s => s.DeclarationRange.StartLine)
            .ThenBy(s => s.DeclarationRange.StartColumn)
            .ToList();

        return line =>
        {
            ParsedCodeSymbol? best = null;
            foreach (var container in containers)
            {
                var range = container.DeclarationRange;
                if (line < range.StartLine) continue;
                if (range.EndLine > 0 && line > range.EndLine) continue;

                if (best is null) { best = container; continue; }

                // The innermost declaration wins: it starts later, or it spans
                // fewer lines than the current best.
                var bestRange = best.DeclarationRange;
                if (range.StartLine > bestRange.StartLine ||
                    (range.StartLine == bestRange.StartLine && range.StartColumn > bestRange.StartColumn))
                {
                    best = container;
                }
            }
            return best?.SymbolId;
        };
    }

    /// <summary>
    /// Builds the map from a <c>res://</c> path onto the repository-relative path
    /// of the referenced file, so resource loads can be resolved exactly.
    /// </summary>
    private static IReadOnlyDictionary<string, string> BuildResourceTargets(
        IReadOnlyDictionary<string, string> files,
        string? projectRootPath)
    {
        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        var prefix = string.IsNullOrEmpty(projectRootPath) ? string.Empty : projectRootPath.Trim('/') + "/";

        foreach (var filePath in files.Keys)
        {
            var normalized = filePath.Replace('\\', '/').TrimStart('/');
            if (!string.IsNullOrEmpty(prefix) &&
                normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized[prefix.Length..];
            }

            targets["res://" + normalized] = filePath;
        }

        return targets;
    }
}
