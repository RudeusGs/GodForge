namespace GodForge.Infrastructure.Analysis;

/// <summary>
/// Discovers the Godot project root inside a Git repository using segment-accurate depth ordering
/// and the shared section-aware <see cref="GodotManifestParser"/>.
/// </summary>
public static class GodotProjectRootDiscovery
{
    /// <summary>Directory names that never host a standalone Godot project.</summary>
    private static readonly HashSet<string> NonProjectDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".godot", ".import", ".github", "node_modules", "bin", "obj", "dist",
        "build", "vendor", ".cache", "addons", ".vscode", ".idea", ".gradle"
    };

    /// <summary>
    /// Discovers the Godot project root of a workspace.
    /// </summary>
    public static GodotProjectRootResult Discover(
        string workspacePath,
        int maxDepth = 6,
        long maxManifestBytes = GodotManifestParser.DefaultMaxManifestBytes,
        CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(workspacePath);
        if (!Directory.Exists(root)) return GodotProjectRootResult.None;

        var candidates = new List<string>();
        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (current, depth) = queue.Dequeue();

            var manifestCandidate = Path.Combine(current, "project.godot");
            if (File.Exists(manifestCandidate))
            {
                try
                {
                    var fi = new FileInfo(manifestCandidate);
                    if ((fi.Attributes & FileAttributes.ReparsePoint) == 0 && fi.LinkTarget is null)
                    {
                        candidates.Add(ToRelative(root, current));
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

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
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null) continue;
                }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }

                queue.Enqueue((directory, depth + 1));
            }
        }

        if (candidates.Count == 0) return GodotProjectRootResult.None;

        // Deterministic ordering: shallowest segment depth first (root "" = 0, "game" = 1, "a/b" = 2), then lexicographic.
        var ordered = candidates
            .Select(path => new { Path = path, Depth = GodotPathIdentity.SegmentDepth(path) })
            .OrderBy(c => c.Depth)
            .ThenBy(c => c.Path, StringComparer.Ordinal)
            .Select(c => c.Path)
            .ToList();

        var shallowestDepth = GodotPathIdentity.SegmentDepth(ordered[0]);
        var shallowest = ordered.Where(p => GodotPathIdentity.SegmentDepth(p) == shallowestDepth).ToList();
        var ambiguous = shallowest.Count > 1;

        var primary = shallowest[0];
        var manifestFullPath = string.IsNullOrEmpty(primary)
            ? Path.Combine(root, "project.godot")
            : Path.Combine(root, primary.Replace('/', Path.DirectorySeparatorChar), "project.godot");
        var manifest = GodotManifestParser.ParseFile(manifestFullPath, primary, maxManifestBytes);

        return new GodotProjectRootResult(
            primary,
            string.IsNullOrEmpty(primary) ? "project.godot" : $"{primary}/project.godot",
            manifest.ProjectName,
            manifest.GodotVersion,
            manifest.MainScene,
            manifest.AutoloadNames,
            ordered,
            ambiguous,
            manifest.ProjectIcon,
            manifest.Autoloads);
    }

    public static string? ResolveResPath(string resPath, string? projectRootPath)
        => GodotPathIdentity.ResolveResPath(resPath, projectRootPath);

    public static string ToResPath(string repositoryRelativePath, string? projectRootPath)
        => GodotPathIdentity.ToResPath(repositoryRelativePath, projectRootPath);

    private static string ToRelative(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        return relative == "." ? string.Empty : relative;
    }
}
