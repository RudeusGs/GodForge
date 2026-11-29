using System.Text.RegularExpressions;

namespace GodForge.Infrastructure.Analysis;

/// <summary>
/// Discovers the Godot project root inside a Git repository.
///
/// <para>
/// A Git repository root is not necessarily the Godot project root. A project
/// that lives in <c>game/</c> resolves <c>res://</c> relative to
/// <c>game/</c>, not relative to the repository root. Getting this wrong
/// produces false "missing resource" findings and breaks every
/// <c>res://</c> resolution in the platform.
/// </para>
///
/// <para>
/// Discovery is deterministic and conservative:
/// </para>
/// <list type="bullet">
/// <item><description>Only a file literally named <c>project.godot</c> marks a project root.</description></item>
/// <item><description>Nested projects are all reported, so the caller can offer a selection workflow instead of silently merging unrelated games.</description></item>
/// <item><description>An <c>addons/</c> directory never defines a project root on its own.</description></item>
/// <item><description>A candidate nested inside another candidate is still reported, because a demo project may legitimately live inside the main project.</description></item>
/// </list>
/// </summary>
public static partial class GodotProjectRootDiscovery
{
    /// <summary>Directory names that never host a standalone Godot project.</summary>
    private static readonly HashSet<string> NonProjectDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".godot", ".import", ".github", "node_modules", "bin", "obj", "dist",
        "build", "vendor", ".cache", "addons", ".vscode", ".idea", ".gradle"
    };

    [GeneratedRegex(@"^\s*config/name\s*=\s*""(?<name>[^""]*)""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ConfigNameRegex();

    [GeneratedRegex(@"^\s*config/features\s*=\s*.*?""(?<version>\d+\.\d+(?:\.\d+)?)""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ConfigFeaturesRegex();

    [GeneratedRegex(@"^\s*run/main_scene\s*=\s*""(?<scene>[^""]*)""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex MainSceneRegex();

    [GeneratedRegex(@"^\s*(?<key>[A-Za-z0-9_/]+)\s*=\s*""\*res://(?<path>[^""]+)""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AutoloadRegex();

    /// <summary>
    /// Discovers the Godot project root of a workspace.
    /// </summary>
    /// <param name="workspacePath">The Git workspace root.</param>
    /// <param name="maxDepth">How deep the discovery may descend. Bounded so a pathological repository cannot stall the analysis.</param>
    /// <returns>
    /// The discovery result. When several candidates exist the result is marked
    /// ambiguous and the candidates are listed so a selection workflow can be
    /// offered.
    /// </returns>
    public static GodotProjectRootResult Discover(string workspacePath, int maxDepth = 6)
    {
        var root = Path.GetFullPath(workspacePath);
        if (!Directory.Exists(root)) return GodotProjectRootResult.None;

        var candidates = new List<string>();
        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();

            if (File.Exists(Path.Combine(current, "project.godot")))
                candidates.Add(ToRelative(root, current));

            if (depth >= maxDepth) continue;

            IEnumerable<string> subDirectories;
            try
            {
                subDirectories = Directory.EnumerateDirectories(current).OrderBy(d => d, StringComparer.Ordinal);
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (var directory in subDirectories)
            {
                var name = Path.GetFileName(directory);
                if (NonProjectDirectories.Contains(name)) continue;

                try
                {
                    var info = new DirectoryInfo(directory);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }

                queue.Enqueue((directory, depth + 1));
            }
        }

        if (candidates.Count == 0) return GodotProjectRootResult.None;

        // Deterministic ordering: shallowest first, then lexicographic.
        var ordered = candidates
            .Select(path => new { Path = path, Depth = path.Count(c => c == '/') })
            .OrderBy(c => c.Depth)
            .ThenBy(c => c.Path, StringComparer.Ordinal)
            .Select(c => c.Path)
            .ToList();

        // The primary project is the shallowest candidate. When several
        // candidates share the shallowest depth the result is ambiguous.
        var shallowestDepth = ordered[0].Count(c => c == '/');
        var shallowest = ordered.Where(p => p.Count(c => c == '/') == shallowestDepth).ToList();
        var ambiguous = shallowest.Count > 1;

        var primary = shallowest[0];
        var manifestPath = Path.Combine(root, primary.Replace('/', Path.DirectorySeparatorChar), "project.godot");
        var manifest = ReadManifest(manifestPath);

        return new GodotProjectRootResult(
            primary,
            string.IsNullOrEmpty(primary) ? "project.godot" : $"{primary}/project.godot",
            manifest.ProjectName,
            manifest.GodotVersion,
            manifest.MainScene,
            manifest.AutoloadNames,
            ordered,
            ambiguous);
    }

    /// <summary>
    /// Resolves a <c>res://</c> path to a repository-relative path.
    /// </summary>
    /// <param name="resPath">The Godot resource path.</param>
    /// <param name="projectRootPath">The discovered project root, relative to the repository root.</param>
    /// <returns>
    /// The repository-relative path, or <c>null</c> when the path escapes the
    /// project root.
    /// </returns>
    public static string? ResolveResPath(string resPath, string? projectRootPath)
    {
        if (string.IsNullOrWhiteSpace(resPath)) return null;
        if (!resPath.StartsWith("res://", StringComparison.Ordinal)) return null;

        var relative = resPath["res://".Length..].Replace('\\', '/').TrimStart('/');
        if (relative.Length == 0) return null;
        if (relative.Contains("..", StringComparison.Ordinal)) return null;

        var prefix = string.IsNullOrEmpty(projectRootPath) ? string.Empty : projectRootPath.Trim('/') + "/";
        return prefix + relative;
    }

    /// <summary>
    /// Converts a repository-relative path into a <c>res://</c> path.
    /// </summary>
    public static string ToResPath(string repositoryRelativePath, string? projectRootPath)
    {
        var normalized = repositoryRelativePath.Replace('\\', '/').TrimStart('/');
        var prefix = string.IsNullOrEmpty(projectRootPath) ? string.Empty : projectRootPath.Trim('/') + "/";
        if (!string.IsNullOrEmpty(prefix) &&
            normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[prefix.Length..];
        }
        return "res://" + normalized;
    }

    private static string ToRelative(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        return relative == "." ? string.Empty : relative;
    }

    private static (string? ProjectName, string? GodotVersion, string? MainScene, IReadOnlyList<string> AutoloadNames) ReadManifest(string manifestPath)
    {
        string? projectName = null;
        string? godotVersion = null;
        string? mainScene = null;
        var autoloads = new List<string>();

        string content;
        try
        {
            content = File.ReadAllText(manifestPath);
        }
        catch (IOException) { return (null, null, null, []); }
        catch (UnauthorizedAccessException) { return (null, null, null, []); }

        var nameMatch = ConfigNameRegex().Match(content);
        if (nameMatch.Success) projectName = nameMatch.Groups["name"].Value;

        var featuresMatch = ConfigFeaturesRegex().Match(content);
        if (featuresMatch.Success) godotVersion = featuresMatch.Groups["version"].Value;

        var mainSceneMatch = MainSceneRegex().Match(content);
        if (mainSceneMatch.Success) mainScene = mainSceneMatch.Groups["scene"].Value;

        foreach (Match match in AutoloadRegex().Matches(content))
        {
            var key = match.Groups["key"].Value;
            if (key.Contains('/', StringComparison.Ordinal)) continue;
            autoloads.Add(key);
        }

        return (projectName, godotVersion, mainScene, autoloads);
    }
}
