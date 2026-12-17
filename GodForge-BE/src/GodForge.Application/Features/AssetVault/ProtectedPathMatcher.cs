namespace GodForge.Application.Features.AssetVault;

/// <summary>
/// Deterministic matching of protected-asset path patterns.
///
/// The SAME matcher is used by:
/// <list type="bullet">
///   <item>the Forgejo server-side guard (to derive the path deny-list it enforces),</item>
///   <item>the Godot parser (to know which <c>res://</c> references are legitimately
///   served from object storage rather than from the Git tree),</item>
///   <item>the CLI (to explain the effective protection decision to the developer).</item>
/// </list>
/// Sharing one implementation prevents the server gate and the analysis engine from
/// disagreeing about what "protected" means, which would either leak bytes or produce
/// false "missing resource" findings.
///
/// Pattern grammar (Git-style, deliberately small and unambiguous):
/// <list type="bullet">
///   <item><c>*</c> matches any run of characters except <c>/</c>.</item>
///   <item><c>**</c> matches any run of characters including <c>/</c>.</item>
///   <item><c>?</c> matches exactly one character except <c>/</c>.</item>
///   <item>A pattern without a <c>/</c> matches the file name at any depth.</item>
///   <item>A pattern ending in <c>/</c> matches everything under that directory.</item>
///   <item><c>{a,b}</c> expands to alternatives (no nesting).</item>
/// </list>
/// Matching is case-sensitive because Git paths are case-sensitive.
/// </summary>
public static class ProtectedPathMatcher
{
    public const int MaxPatterns = 200;
    public const int MaxPatternLength = 400;

    /// <summary>File extensions that are never treated as protected game assets.</summary>
    private static readonly HashSet<string> NeverProtectedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gd", ".cs", ".tscn", ".scn", ".tres", ".res", ".godot", ".import", ".cfg", ".json",
        ".txt", ".md", ".yml", ".yaml", ".toml", ".ini", ".xml", ".csv", ".sh", ".bat", ".cmd",
        ".ps1", ".gitignore", ".gitattributes", ".gitmodules"
    };

    /// <summary>Extensions that are protected game assets by default when protection is enabled.</summary>
    public static readonly IReadOnlyList<string> DefaultProtectedExtensions = new[]
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".tga", ".svg",
        ".wav", ".ogg", ".mp3", ".flac",
        ".glb", ".gltf", ".obj", ".fbx", ".blend",
        ".ttf", ".otf", ".woff", ".woff2",
        ".aseprite", ".ase", ".psd", ".kra", ".spine"
    };

    /// <summary>
    /// Splits a raw pattern list (newline or comma separated) into clean patterns.
    /// Comments and blank lines are removed. Returns an empty list when nothing is usable.
    /// </summary>
    public static IReadOnlyList<string> NormalizePatterns(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var result = new List<string>();
        foreach (var line in raw.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            foreach (var piece in SplitTopLevelCommas(trimmed))
            {
                var pattern = piece.Trim();
                if (pattern.Length is 0 or > MaxPatternLength) continue;
                if (pattern.Any(ch => char.IsControl(ch))) continue;
                if (pattern.StartsWith('/')) pattern = pattern[1..];
                if (pattern.Length == 0) continue;
                if (!result.Contains(pattern, StringComparer.Ordinal)) result.Add(pattern);
                if (result.Count >= MaxPatterns) return result;
            }
        }
        return result;
    }

    private static IEnumerable<string> SplitTopLevelCommas(string line)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '{') depth++;
            else if (ch == '}' && depth > 0) depth--;
            else if (ch == ',' && depth == 0)
            {
                if (i > start) yield return line[start..i];
                start = i + 1;
            }
        }
        if (start < line.Length)
            yield return line[start..];
    }

    /// <summary>
    /// Builds the effective protected extension set. Only extensions that are game-asset
    /// types are returned; ordinary source, scene, script and configuration files are
    /// never silently classified as protected.
    /// </summary>
    public static IReadOnlyList<string> NormalizeExtensions(string? raw)
    {
        var requested = NormalizePatterns(raw);
        if (requested.Count == 0) return [];
        var result = new List<string>();
        foreach (var extension in requested)
        {
            var normalized = extension.StartsWith('.') ? extension : "." + extension;
            if (normalized.Length is < 2 or > 12) continue;
            if (NeverProtectedExtensions.Contains(normalized)) continue;
            if (!DefaultProtectedExtensions.Contains(normalized, StringComparer.OrdinalIgnoreCase)) continue;
            if (!result.Contains(normalized, StringComparer.OrdinalIgnoreCase)) result.Add(normalized);
        }
        return result;
    }

    /// <summary>
    /// Expands brace alternatives (for example <c>**.{png,wav,ogg}</c>) into concrete patterns.
    /// Nesting is not supported; an unbalanced brace is treated as a literal.
    /// </summary>
    public static IReadOnlyList<string> ExpandBraces(string pattern)
    {
        var open = pattern.IndexOf('{', StringComparison.Ordinal);
        if (open < 0) return [pattern];
        var close = pattern.IndexOf('}', open + 1);
        if (close < 0) return [pattern];
        var prefix = pattern[..open];
        var suffix = pattern[(close + 1)..];
        var alternatives = pattern[(open + 1)..close].Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (alternatives.Length == 0) return [pattern];
        var expanded = new List<string>();
        foreach (var alternative in alternatives)
        {
            var candidate = prefix + alternative.Trim() + suffix;
            if (candidate.Length > MaxPatternLength) continue;
            expanded.Add(candidate);
            if (expanded.Count >= MaxPatterns) break;
        }
        return expanded;
    }

    /// <summary>
    /// Decides whether a repository-relative path is protected.
    /// </summary>
    /// <param name="relativePath">Repository-relative path, for example <c>assets/hero.png</c>.</param>
    /// <param name="protectedPatterns">Explicit path patterns (normalized).</param>
    /// <param name="protectedExtensions">Effective protected extension set.</param>
    /// <param name="excludedPatterns">Patterns that explicitly opt a path out.</param>
    public static bool IsProtected(
        string relativePath,
        IReadOnlyList<string> protectedPatterns,
        IReadOnlyList<string> protectedExtensions,
        IReadOnlyList<string> excludedPatterns)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0 || normalized.Contains("..", StringComparison.Ordinal)) return false;

        // An explicit exclusion always wins: the developer opted this path out.
        if (excludedPatterns.Count > 0 && MatchesAny(normalized, excludedPatterns)) return false;

        if (protectedPatterns.Count > 0 && MatchesAny(normalized, protectedPatterns)) return true;

        if (protectedExtensions.Count == 0) return false;
        var extension = Path.GetExtension(normalized);
        if (extension.Length == 0) return false;
        return protectedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns true when any pattern matches the path. A pattern that contains a
    /// <c>/</c> is anchored at the repository root; a pattern without one matches the
    /// file name at any depth.
    /// </summary>
    public static bool MatchesAny(string relativePath, IReadOnlyList<string> patterns)
    {
        foreach (var pattern in patterns)
        {
            foreach (var expanded in ExpandBraces(pattern))
            {
                if (MatchesSingle(relativePath, expanded)) return true;
            }
        }
        return false;
    }

    private static bool MatchesSingle(string path, string pattern)
    {
        if (pattern.Length == 0) return false;
        if (pattern.EndsWith('/'))
        {
            var directory = pattern.TrimEnd('/');
            return path.StartsWith(directory + "/", StringComparison.Ordinal) ||
                   MatchesSingle(path, directory + "/**");
        }

        if (!pattern.Contains('/'))
        {
            var name = path[(path.LastIndexOf('/') + 1)..];
            return MatchSegments(name, pattern);
        }

        return MatchSegments(path, pattern);
    }

    /// <summary>
    /// Matches a path against a pattern, splitting both on <c>/</c>. <c>**</c> consumes
    /// zero or more segments.
    /// </summary>
    private static bool MatchSegments(string path, string pattern)
    {
        var pathSegments = path.Split('/');
        var patternSegments = pattern.Split('/');
        return MatchSegmentsCore(pathSegments, 0, patternSegments, 0);
    }

    private static bool MatchSegmentsCore(string[] path, int pathIndex, string[] pattern, int patternIndex)
    {
        while (patternIndex < pattern.Length)
        {
            if (pattern[patternIndex] == "**")
            {
                // `**` may consume zero or more path segments.
                if (patternIndex == pattern.Length - 1) return true;
                for (var skip = pathIndex; skip <= path.Length; skip++)
                    if (MatchSegmentsCore(path, skip, pattern, patternIndex + 1)) return true;
                return false;
            }

            if (pathIndex >= path.Length) return false;
            if (!MatchSegment(path[pathIndex], pattern[patternIndex])) return false;
            pathIndex++;
            patternIndex++;
        }
        return pathIndex == path.Length;
    }

    /// <summary>
    /// Matches one path segment against one pattern segment. <c>*</c> and <c>?</c> are
    /// supported; a <c>*</c> never crosses a <c>/</c> because segments are matched
    /// individually.
    /// </summary>
    private static bool MatchSegment(string segment, string pattern)
    {
        int segmentIndex = 0, patternIndex = 0, starIndex = -1, matchIndex = 0;
        while (segmentIndex < segment.Length)
        {
            if (patternIndex < pattern.Length && (pattern[patternIndex] == '?' || pattern[patternIndex] == segment[segmentIndex]))
            {
                segmentIndex++;
                patternIndex++;
            }
            else if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex;
                matchIndex = segmentIndex;
                patternIndex++;
            }
            else if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                matchIndex++;
                segmentIndex = matchIndex;
            }
            else
            {
                return false;
            }
        }
        while (patternIndex < pattern.Length && pattern[patternIndex] == '*') patternIndex++;
        return patternIndex == pattern.Length;
    }
}
