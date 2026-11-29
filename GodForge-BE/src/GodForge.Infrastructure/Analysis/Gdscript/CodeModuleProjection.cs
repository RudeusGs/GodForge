using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Infrastructure.Analysis.Gdscript;

/// <summary>
/// Derives architecture modules from real project evidence.
///
/// <para>
/// A module is a <em>derived grouping</em>, never a hardcoded classification.
/// The grouping is derived from the directory structure of the Godot project
/// root, the scene roots, the autoload declarations and the script attachments.
/// The label is always a neutral directory or cluster name — GodForge never
/// asserts a business domain that the code does not prove.
/// </para>
///
/// <para>
/// Module keys are relative to the Godot project root, so the same directory
/// always produces the same key regardless of where the project lives inside
/// the repository. Grouping is deterministic: the same revision always
/// produces the same module keys, which keeps navigation stable across
/// analyses.
/// </para>
/// </summary>
public static class CodeModuleProjection
{
    /// <summary>
    /// The deepest directory level that still forms a meaningful module.
    /// Deeper files are attributed to their nearest module ancestor.
    /// </summary>
    private const int MaxModuleDepth = 2;

    /// <summary>
    /// Directories that never form a module of their own; the files inside them
    /// are attributed to their nearest module ancestor.
    /// </summary>
    private static readonly HashSet<string> NonModuleDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "addons", ".godot", ".import", "assets", "resources", "media", "third_party", "vendor"
    };

    /// <summary>
    /// Projects the modules of a revision.
    /// </summary>
    /// <param name="filePaths">Every repository-relative file path of the revision.</param>
    /// <param name="symbols">The symbols of the revision.</param>
    /// <param name="references">The references of the revision.</param>
    /// <param name="projectRootPath">The Godot project root, relative to the repository root.</param>
    public static IReadOnlyList<ParsedCodeModule> Project(
        IReadOnlyCollection<string> filePaths,
        IReadOnlyCollection<ParsedCodeSymbol> symbols,
        IReadOnlyCollection<ParsedCodeReference> references,
        string? projectRootPath = null)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(references);

        var moduleOfFile = new Dictionary<string, string>(StringComparer.Ordinal);
        var keys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var filePath in filePaths)
        {
            var key = ModuleKeyFor(filePath, projectRootPath);
            moduleOfFile[filePath] = key;
            keys.Add(key);
        }

        // A file that holds symbols but was not part of the file inventory still
        // needs a module, otherwise its symbols would be lost.
        foreach (var symbol in symbols)
        {
            if (moduleOfFile.ContainsKey(symbol.FilePath)) continue;
            var key = ModuleKeyFor(symbol.FilePath, projectRootPath);
            moduleOfFile[symbol.FilePath] = key;
            keys.Add(key);
        }

        var fileCount = new Dictionary<string, int>(StringComparer.Ordinal);
        var sceneCount = new Dictionary<string, int>(StringComparer.Ordinal);
        var scriptCount = new Dictionary<string, int>(StringComparer.Ordinal);
        var resourceCount = new Dictionary<string, int>(StringComparer.Ordinal);
        var assetCount = new Dictionary<string, int>(StringComparer.Ordinal);
        var symbolCount = new Dictionary<string, int>(StringComparer.Ordinal);
        var referenceCount = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var (filePath, moduleKey) in moduleOfFile)
        {
            fileCount[moduleKey] = fileCount.GetValueOrDefault(moduleKey) + 1;

            // The content type is derived from the file extension, which is the
            // only classification GodForge can prove from the repository alone.
            switch (Path.GetExtension(filePath).ToLowerInvariant())
            {
                case ".tscn":
                case ".scn":
                    sceneCount[moduleKey] = sceneCount.GetValueOrDefault(moduleKey) + 1;
                    break;
                case ".gd":
                case ".cs":
                    scriptCount[moduleKey] = scriptCount.GetValueOrDefault(moduleKey) + 1;
                    break;
                case ".tres":
                case ".res":
                case ".gdshader":
                case ".shader":
                    resourceCount[moduleKey] = resourceCount.GetValueOrDefault(moduleKey) + 1;
                    break;
                default:
                    if (!filePath.EndsWith("project.godot", StringComparison.OrdinalIgnoreCase))
                        assetCount[moduleKey] = assetCount.GetValueOrDefault(moduleKey) + 1;
                    break;
            }
        }

        foreach (var symbol in symbols)
        {
            var key = moduleOfFile.GetValueOrDefault(symbol.FilePath, ModuleKeyFor(symbol.FilePath, projectRootPath));
            symbolCount[key] = symbolCount.GetValueOrDefault(key) + 1;
        }

        foreach (var reference in references)
        {
            var key = moduleOfFile.GetValueOrDefault(reference.SourceFilePath, ModuleKeyFor(reference.SourceFilePath, projectRootPath));
            referenceCount[key] = referenceCount.GetValueOrDefault(key) + 1;
        }

        var modules = new List<ParsedCodeModule>();
        foreach (var key in keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            modules.Add(new ParsedCodeModule(
                key,
                LabelFor(key),
                "directory_structure",
                fileCount.GetValueOrDefault(key),
                sceneCount.GetValueOrDefault(key),
                scriptCount.GetValueOrDefault(key),
                resourceCount.GetValueOrDefault(key),
                assetCount.GetValueOrDefault(key),
                symbolCount.GetValueOrDefault(key),
                referenceCount.GetValueOrDefault(key)));
        }

        return modules;
    }

    /// <summary>
    /// Projects the aggregated module relationships.
    ///
    /// <para>
    /// Every module edge aggregates real underlying file relationships and
    /// preserves the reference count, so a module edge can always be drilled
    /// down to the file edges and then to the exact code reference.
    /// </para>
    /// </summary>
    public static IReadOnlyList<ParsedCodeModuleEdge> ProjectEdges(
        IReadOnlyCollection<ParsedCodeSymbol> symbols,
        IReadOnlyCollection<ParsedCodeReference> references,
        IReadOnlyCollection<ParsedCodeModule> modules,
        string? projectRootPath = null)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(modules);

        var fileToModule = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var symbol in symbols)
        {
            fileToModule[symbol.FilePath] = ModuleKeyFor(symbol.FilePath, projectRootPath);
        }

        // Aggregate the symbol-level relationships between modules.
        var edges = new Dictionary<(string Source, string Target, string Kind), ModuleEdgeAggregate>();

        foreach (var reference in references)
        {
            if (reference.TargetFilePath is null) continue;
            if (reference.ResolutionStatus != CodeResolutionStatuses.Resolved) continue;

            var sourceModule = fileToModule.GetValueOrDefault(reference.SourceFilePath, ModuleKeyFor(reference.SourceFilePath, projectRootPath));
            var targetModule = fileToModule.GetValueOrDefault(reference.TargetFilePath, ModuleKeyFor(reference.TargetFilePath, projectRootPath));
            if (!modules.Any(m => m.ModuleKey == sourceModule) || !modules.Any(m => m.ModuleKey == targetModule)) continue;
            if (string.Equals(sourceModule, targetModule, StringComparison.Ordinal)) continue;

            var key = (sourceModule, targetModule, reference.ReferenceKind);
            if (!edges.TryGetValue(key, out var aggregate))
            {
                aggregate = new ModuleEdgeAggregate();
                edges[key] = aggregate;
            }

            aggregate.References++;
            aggregate.Files.Add($"{reference.SourceFilePath}|{reference.TargetFilePath}");
        }

        return edges
            .Select(kv => new ParsedCodeModuleEdge(
                kv.Key.Source,
                kv.Key.Target,
                kv.Key.Kind,
                kv.Value.References,
                kv.Value.Files.Count))
            .OrderBy(e => e.SourceModuleKey, StringComparer.Ordinal)
            .ThenBy(e => e.TargetModuleKey, StringComparer.Ordinal)
            .ThenBy(e => e.RelationKind, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The mutable accumulator of a module edge.
    /// </summary>
    private sealed class ModuleEdgeAggregate
    {
        public int References { get; set; }

        public HashSet<string> Files { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Computes the stable module key of a repository-relative file path.
    /// </summary>
    /// <param name="filePath">The repository-relative path of the file.</param>
    /// <param name="projectRootPath">The Godot project root, relative to the repository root.</param>
    public static string ModuleKeyFor(string filePath, string? projectRootPath = null)
    {
        var normalized = filePath.Replace('\\', '/').TrimStart('/');

        // The module key is relative to the Godot project root, so the project
        // root prefix never consumes a module level.
        var prefix = string.IsNullOrEmpty(projectRootPath) ? string.Empty : projectRootPath.Trim('/') + "/";
        if (!string.IsNullOrEmpty(prefix) &&
            normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[prefix.Length..];
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return "root";

        // The last segment is the file name, not a directory. The module key is
        // built from the directories that contain it.
        var directories = segments.Take(segments.Length - 1).ToList();

        var parts = new List<string>();
        foreach (var segment in directories)
        {
            if (NonModuleDirectories.Contains(segment)) continue;
            parts.Add(segment);
            if (parts.Count >= MaxModuleDepth) break;
        }

        if (parts.Count == 0) return "root";
        return string.Join('/', parts);
    }

    /// <summary>
    /// Computes the human-readable label of a module key.
    /// </summary>
    /// <remarks>
    /// The label is derived from the directory names only. It never asserts a
    /// business domain that the code does not prove.
    /// </remarks>
    public static string LabelFor(string moduleKey)
    {
        if (moduleKey == "root") return "Project Root";

        var segments = moduleKey.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return "Project Root";

        var label = string.Join(" / ", segments.Select(s => s.Replace('_', ' ').Replace('-', ' ')));
        return label.Length == 0 ? "Project Root" : label;
    }
}
