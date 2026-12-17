namespace GodForge.Infrastructure.Analysis;

/// <summary>
/// Canonical path identity abstraction unifying Git repository-relative paths,
/// Godot project-relative paths, <c>res://</c> URIs, and workspace containment.
/// </summary>
public static class GodotPathIdentity
{
    public const string ResScheme = "res://";
    public const string UidScheme = "uid://";

    /// <summary>
    /// Normalizes separators to <c>/</c> and trims leading slashes without altering case.
    /// </summary>
    public static string NormalizeRelative(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var normalized = path.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        normalized = normalized.TrimStart('/');
        return normalized == "." ? string.Empty : normalized;
    }

    /// <summary>
    /// Normalizes a Godot project root path relative to the Git repository root.
    /// Returns <see cref="string.Empty"/> for the repository root.
    /// </summary>
    public static string NormalizeProjectRoot(string? projectRootPath)
    {
        if (string.IsNullOrWhiteSpace(projectRootPath)) return string.Empty;
        var normalized = NormalizeRelative(projectRootPath).TrimEnd('/');
        return normalized == "." ? string.Empty : normalized;
    }

    /// <summary>
    /// Computes path depth by counting path segments rather than slash characters:
    /// <c>""</c> -&gt; 0, <c>"game"</c> -&gt; 1, <c>"apps/game"</c> -&gt; 2.
    /// </summary>
    public static int SegmentDepth(string? relativePath)
    {
        var normalized = NormalizeProjectRoot(relativePath);
        if (normalized.Length == 0) return 0;

        var depth = 1;
        for (var i = 0; i < normalized.Length; i++)
        {
            if (normalized[i] == '/') depth++;
        }
        return depth;
    }

    /// <summary>
    /// Validates path segments for directory traversal, drive specifiers, or control characters.
    /// Filenames containing two consecutive dots inside a segment (e.g. <c>v1..v2.gd</c>) are valid.
    /// </summary>
    public static bool HasUnsafePathSegment(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;

        for (var i = 0; i < path.Length; i++)
        {
            var c = path[i];
            if (c < 0x20 || c == '\0') return true;
        }

        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':', StringComparison.Ordinal))
            return true;

        var segments = normalized.Split('/');
        foreach (var segment in segments)
        {
            if (segment is "." or "..") return true;
        }

        return false;
    }

    /// <summary>
    /// Resolves a Godot <c>res://</c> URI to a canonical Git repository-relative path
    /// anchored at <paramref name="projectRootPath"/>. Returns <c>null</c> if invalid or escaping.
    /// </summary>
    public static string? ResolveResPath(string? resPath, string? projectRootPath)
    {
        if (string.IsNullOrWhiteSpace(resPath)) return null;
        if (!resPath.StartsWith(ResScheme, StringComparison.Ordinal)) return null;

        var rawRelative = resPath[ResScheme.Length..].Replace('\\', '/').TrimStart('/');
        if (rawRelative.Length == 0) return null;
        if (HasUnsafePathSegment(rawRelative)) return null;

        // Collapse empty duplicate slashes while preserving exact segment text and case.
        var segments = rawRelative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return null;
        var projectRelative = string.Join('/', segments);

        var rootPrefix = NormalizeProjectRoot(projectRootPath);
        return rootPrefix.Length == 0 ? projectRelative : $"{rootPrefix}/{projectRelative}";
    }

    /// <summary>
    /// Converts a Git repository-relative path into a Godot <c>res://</c> URI
    /// relative to <paramref name="projectRootPath"/>.
    /// </summary>
    public static string ToResPath(string repositoryRelativePath, string? projectRootPath)
    {
        var projectRelative = ToProjectRelative(repositoryRelativePath, projectRootPath);
        return ResScheme + projectRelative;
    }

    /// <summary>
    /// Converts a Git repository-relative path into a path relative to <paramref name="projectRootPath"/>.
    /// </summary>
    public static string ToProjectRelative(string repositoryRelativePath, string? projectRootPath)
    {
        var normalized = NormalizeRelative(repositoryRelativePath);
        var rootPrefix = NormalizeProjectRoot(projectRootPath);
        if (rootPrefix.Length == 0) return normalized;

        var prefixWithSlash = rootPrefix + "/";
        if (normalized.StartsWith(prefixWithSlash, StringComparison.Ordinal))
            return normalized[prefixWithSlash.Length..];

        if (OperatingSystem.IsWindows() &&
            normalized.StartsWith(prefixWithSlash, StringComparison.OrdinalIgnoreCase))
        {
            return normalized[prefixWithSlash.Length..];
        }

        return normalized;
    }

    /// <summary>
    /// Verifies that <paramref name="relativePath"/> resolves safely within <paramref name="workspaceRoot"/>
    /// without escaping via traversal segments or rooted paths.
    /// </summary>
    public static bool IsSafeWorkspaceRelativePath(string workspaceRoot, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || string.IsNullOrWhiteSpace(relativePath))
            return false;
        if (HasUnsafePathSegment(relativePath))
            return false;

        try
        {
            var normalizedRoot = Path.GetFullPath(workspaceRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(workspaceRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return full.StartsWith(normalizedRoot, cmp);
        }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
        catch (PathTooLongException) { return false; }
    }

    /// <summary>
    /// Determines whether a repository-relative file belongs to <paramref name="projectRootPath"/>
    /// and NOT to a nested independent Godot sub-project in <paramref name="otherProjectRoots"/>.
    /// </summary>
    public static bool BelongsToProject(
        string repositoryRelativePath,
        string? projectRootPath,
        IReadOnlyCollection<string>? otherProjectRoots = null)
    {
        var normalized = NormalizeRelative(repositoryRelativePath);
        var selectedRoot = NormalizeProjectRoot(projectRootPath);

        if (selectedRoot.Length > 0)
        {
            var selectedPrefix = selectedRoot + "/";
            var matchesSelected = normalized.StartsWith(selectedPrefix, StringComparison.Ordinal) ||
                                  (OperatingSystem.IsWindows() && normalized.StartsWith(selectedPrefix, StringComparison.OrdinalIgnoreCase));
            if (!matchesSelected) return false;
        }

        if (otherProjectRoots is null || otherProjectRoots.Count == 0)
            return true;

        foreach (var candidate in otherProjectRoots)
        {
            var otherRoot = NormalizeProjectRoot(candidate);
            if (string.Equals(otherRoot, selectedRoot, StringComparison.Ordinal)) continue;
            if (otherRoot.Length == 0) continue;

            // Only exclude sub-projects nested inside the selected project root.
            if (selectedRoot.Length > 0 &&
                !otherRoot.StartsWith(selectedRoot + "/", StringComparison.Ordinal))
            {
                continue;
            }

            var otherPrefix = otherRoot + "/";
            if (normalized.StartsWith(otherPrefix, StringComparison.Ordinal) ||
                (OperatingSystem.IsWindows() && normalized.StartsWith(otherPrefix, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Normalizes a path extracted from a <c>res://</c> URI or plain relative path
    /// into a repository-relative path for reverse-dependency lookups.
    /// </summary>
    public static string ToRepositoryRelative(string pathOrResUri, string? projectRootPath)
    {
        if (pathOrResUri.StartsWith(ResScheme, StringComparison.Ordinal))
        {
            return ResolveResPath(pathOrResUri, projectRootPath) ?? NormalizeRelative(pathOrResUri[ResScheme.Length..]);
        }
        return NormalizeRelative(pathOrResUri);
    }
}
