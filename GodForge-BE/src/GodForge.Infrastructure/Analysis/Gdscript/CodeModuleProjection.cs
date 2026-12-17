using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Infrastructure.Analysis.Gdscript;

/// <summary>
/// Derives architecture modules and aggregated module edges from canonical project evidence.
/// Uses O(1) HashSet/Dictionary lookups, precomputed file-to-module maps, structured tuple
/// file-pair keys, and accurate Godot asset extension classification (never counting README/LICENSE/config as assets).
/// </summary>
public static class CodeModuleProjection
{
    private const int MaxModuleDepth = 2;

    private static readonly HashSet<string> NonModuleDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "addons", ".godot", ".import", "assets", "resources", "media", "third_party", "vendor"
    };

    private static readonly HashSet<string> KnownAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".svg", ".bmp", ".tga", ".exr", ".hdr",
        ".wav", ".ogg", ".mp3", ".flac",
        ".glb", ".gltf", ".obj", ".fbx", ".dae", ".blend", ".escn",
        ".ttf", ".otf", ".woff", ".woff2", ".fnt"
    };

    public static IReadOnlyList<ParsedCodeModule> Project(
        IReadOnlyCollection<string> filePaths,
        IReadOnlyCollection<ParsedCodeSymbol> symbols,
        IReadOnlyCollection<ParsedCodeReference> references,
        string? projectRootPath = null)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(references);

        var moduleOfFile = new Dictionary<string, string>(filePaths.Count + 16, StringComparer.Ordinal);
        var keys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var filePath in filePaths)
        {
            if (moduleOfFile.ContainsKey(filePath)) continue;
            var key = ModuleKeyFor(filePath, projectRootPath);
            moduleOfFile[filePath] = key;
            keys.Add(key);
        }

        foreach (var symbol in symbols)
        {
            if (moduleOfFile.ContainsKey(symbol.FilePath)) continue;
            var key = ModuleKeyFor(symbol.FilePath, projectRootPath);
            moduleOfFile[symbol.FilePath] = key;
            keys.Add(key);
        }

        var fileCount = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);
        var sceneCount = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);
        var scriptCount = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);
        var resourceCount = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);
        var assetCount = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);
        var symbolCount = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);
        var referenceCount = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);

        foreach (var (filePath, moduleKey) in moduleOfFile)
        {
            fileCount[moduleKey] = fileCount.GetValueOrDefault(moduleKey) + 1;

            var ext = Path.GetExtension(filePath);
            if (ext.Equals(".tscn", StringComparison.OrdinalIgnoreCase) || ext.Equals(".scn", StringComparison.OrdinalIgnoreCase))
            {
                sceneCount[moduleKey] = sceneCount.GetValueOrDefault(moduleKey) + 1;
            }
            else if (ext.Equals(".gd", StringComparison.OrdinalIgnoreCase) || ext.Equals(".cs", StringComparison.OrdinalIgnoreCase))
            {
                scriptCount[moduleKey] = scriptCount.GetValueOrDefault(moduleKey) + 1;
            }
            else if (ext.Equals(".tres", StringComparison.OrdinalIgnoreCase) || ext.Equals(".res", StringComparison.OrdinalIgnoreCase) ||
                     ext.Equals(".gdshader", StringComparison.OrdinalIgnoreCase) || ext.Equals(".shader", StringComparison.OrdinalIgnoreCase))
            {
                resourceCount[moduleKey] = resourceCount.GetValueOrDefault(moduleKey) + 1;
            }
            else if (KnownAssetExtensions.Contains(ext))
            {
                assetCount[moduleKey] = assetCount.GetValueOrDefault(moduleKey) + 1;
            }
        }

        foreach (var symbol in symbols)
        {
            if (!moduleOfFile.TryGetValue(symbol.FilePath, out var key))
                key = ModuleKeyFor(symbol.FilePath, projectRootPath);
            symbolCount[key] = symbolCount.GetValueOrDefault(key) + 1;
        }

        foreach (var reference in references)
        {
            if (!moduleOfFile.TryGetValue(reference.SourceFilePath, out var key))
                key = ModuleKeyFor(reference.SourceFilePath, projectRootPath);
            referenceCount[key] = referenceCount.GetValueOrDefault(key) + 1;
        }

        var modules = new List<ParsedCodeModule>(keys.Count);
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

    public static IReadOnlyList<ParsedCodeModuleEdge> ProjectEdges(
        IReadOnlyCollection<ParsedCodeSymbol> symbols,
        IReadOnlyCollection<ParsedCodeReference> references,
        IReadOnlyCollection<ParsedCodeModule> modules,
        string? projectRootPath = null)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(references);
        ArgumentNullException.ThrowIfNull(modules);

        // O(1) valid-module lookup set (replaces O(M) modules.Any(...) inside reference loop!)
        var validModules = new HashSet<string>(modules.Count, StringComparer.Ordinal);
        foreach (var m in modules) validModules.Add(m.ModuleKey);

        var fileToModule = new Dictionary<string, string>(StringComparer.Ordinal);
        string GetModule(string path)
        {
            if (fileToModule.TryGetValue(path, out var cached)) return cached;
            var computed = ModuleKeyFor(path, projectRootPath);
            fileToModule[path] = computed;
            return computed;
        }

        foreach (var symbol in symbols) GetModule(symbol.FilePath);

        var edges = new Dictionary<(string Source, string Target, string Kind), ModuleEdgeAggregate>();

        foreach (var reference in references)
        {
            if (reference.TargetFilePath is null) continue;
            if (reference.ResolutionStatus != CodeResolutionStatuses.Resolved) continue;

            var sourceModule = GetModule(reference.SourceFilePath);
            var targetModule = GetModule(reference.TargetFilePath);
            if (!validModules.Contains(sourceModule) || !validModules.Contains(targetModule)) continue;
            if (string.Equals(sourceModule, targetModule, StringComparison.Ordinal)) continue;

            var key = (sourceModule, targetModule, reference.ReferenceKind);
            if (!edges.TryGetValue(key, out var aggregate))
            {
                aggregate = new ModuleEdgeAggregate();
                edges[key] = aggregate;
            }

            aggregate.References++;
            aggregate.Files.Add((reference.SourceFilePath, reference.TargetFilePath));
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

    private sealed class ModuleEdgeAggregate
    {
        public int References { get; set; }
        public HashSet<(string SourceFile, string TargetFile)> Files { get; } = [];
    }

    public static string ModuleKeyFor(string filePath, string? projectRootPath = null)
    {
        var normalized = GodotPathIdentity.ToProjectRelative(filePath, projectRootPath);
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length <= 1) return "root";

        var parts = new List<string>(MaxModuleDepth);
        for (var i = 0; i < segments.Length - 1; i++)
        {
            var segment = segments[i];
            if (NonModuleDirectories.Contains(segment)) continue;
            parts.Add(segment);
            if (parts.Count >= MaxModuleDepth) break;
        }

        return parts.Count == 0 ? "root" : string.Join('/', parts);
    }

    public static string LabelFor(string moduleKey)
    {
        if (moduleKey == "root") return "Project Root";

        var segments = moduleKey.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return "Project Root";

        var label = string.Join(" / ", segments.Select(s => s.Replace('_', ' ').Replace('-', ' ')));
        return label.Length == 0 ? "Project Root" : label;
    }
}
