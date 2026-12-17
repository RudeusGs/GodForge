using System.Text;

namespace GodForge.Infrastructure.Analysis;

/// <summary>
/// A single entry declared in the <c>[autoload]</c> section of <c>project.godot</c>.
/// </summary>
public sealed record GodotAutoloadEntry(
    string Name,
    string ResPath,
    string? RepositoryRelativePath,
    bool IsSingletonEnabled,
    bool IsScene);

/// <summary>
/// Section-aware parsed representation of a Godot <c>project.godot</c> manifest.
/// </summary>
public sealed record GodotManifestData(
    string? ConfigVersion,
    string? ProjectName,
    string? GodotVersion,
    string? MainScene,
    string? ProjectIcon,
    IReadOnlyList<GodotAutoloadEntry> Autoloads,
    bool IsValidHeader)
{
    public IReadOnlyList<string> AutoloadNames => Autoloads.Select(a => a.Name).ToList();

    public static GodotManifestData Empty { get; } = new(null, null, null, null, null, [], false);
}

/// <summary>
/// Unified section-aware parser for Godot <c>project.godot</c> manifests.
/// Shared by <see cref="GodotProjectRootDiscovery"/> and <see cref="GodotParserEngine"/>
/// so project discovery, autoload resolution, and validation never disagree.
/// </summary>
public static class GodotManifestParser
{
    public const long DefaultMaxManifestBytes = 1024 * 1024;

    public static GodotManifestData ParseFile(
        string manifestFullPath,
        string? projectRootPath,
        long maxBytes = DefaultMaxManifestBytes)
    {
        try
        {
            var info = new FileInfo(manifestFullPath);
            if (!info.Exists || info.Length > maxBytes)
                return GodotManifestData.Empty;

            var content = File.ReadAllText(manifestFullPath, Encoding.UTF8);
            return ParseContent(content, projectRootPath);
        }
        catch (IOException) { return GodotManifestData.Empty; }
        catch (UnauthorizedAccessException) { return GodotManifestData.Empty; }
        catch (DecoderFallbackException) { return GodotManifestData.Empty; }
    }

    public static GodotManifestData ParseContent(string content, string? projectRootPath)
    {
        if (string.IsNullOrEmpty(content))
            return GodotManifestData.Empty;

        string? configVersion = null;
        string? projectName = null;
        string? godotVersion = null;
        string? mainScene = null;
        string? projectIcon = null;
        var autoloads = new List<GodotAutoloadEntry>();
        var seenAutoloads = new HashSet<string>(StringComparer.Ordinal);

        var currentSection = string.Empty;
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == ';' || line[0] == '#')
                continue;

            // INI section header: [application], [autoload], etc.
            if (line[0] == '[')
            {
                var closeIdx = line.IndexOf(']');
                if (closeIdx > 1)
                {
                    currentSection = line[1..closeIdx].Trim();
                }
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0) continue;

            var key = line[..eq].Trim();
            var value = StripInlineComment(line[(eq + 1)..].Trim());

            if (currentSection.Length == 0)
            {
                if (string.Equals(key, "config_version", StringComparison.Ordinal))
                    configVersion = value;
                continue;
            }

            if (string.Equals(currentSection, "application", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(key, "config/name", StringComparison.Ordinal))
                {
                    projectName = Unquote(value);
                }
                else if (string.Equals(key, "config/features", StringComparison.Ordinal))
                {
                    godotVersion = ExtractGodotVersion(value) ?? godotVersion;
                }
                else if (string.Equals(key, "run/main_scene", StringComparison.Ordinal))
                {
                    mainScene = Unquote(value);
                }
                else if (string.Equals(key, "config/icon", StringComparison.Ordinal))
                {
                    projectIcon = Unquote(value);
                }
                continue;
            }

            if (string.Equals(currentSection, "autoload", StringComparison.OrdinalIgnoreCase))
            {
                // Valid autoload identifier cannot contain path separators.
                if (key.Length == 0 || key.Contains('/', StringComparison.Ordinal) || key.Contains(' ', StringComparison.Ordinal))
                    continue;

                var unquoted = Unquote(value);
                var isSingleton = unquoted.StartsWith('*');
                var rawPath = isSingleton ? unquoted[1..] : unquoted;
                if (!rawPath.StartsWith(GodotPathIdentity.ResScheme, StringComparison.Ordinal))
                    continue;

                var resolvedRepoPath = GodotPathIdentity.ResolveResPath(rawPath, projectRootPath);
                var isScene = rawPath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) ||
                              rawPath.EndsWith(".scn", StringComparison.OrdinalIgnoreCase);

                if (seenAutoloads.Add(key))
                {
                    autoloads.Add(new GodotAutoloadEntry(
                        key,
                        rawPath,
                        resolvedRepoPath,
                        isSingleton,
                        isScene));
                }
            }
        }

        var isValidHeader = configVersion is not null || projectName is not null;
        return new GodotManifestData(
            configVersion,
            projectName,
            godotVersion,
            mainScene,
            projectIcon,
            autoloads,
            isValidHeader);
    }

    private static string StripInlineComment(string raw)
    {
        var inQuotes = false;
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c == '\\' && inQuotes && i + 1 < raw.Length)
            {
                i++;
                continue;
            }
            if (c == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }
            if (!inQuotes && c == ';')
            {
                return raw[..i].TrimEnd();
            }
        }
        return raw;
    }

    private static string Unquote(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return trimmed[1..^1]
                .Replace("\\\"", "\"", StringComparison.Ordinal)
                .Replace("\\\\", "\\", StringComparison.Ordinal);
        }
        return trimmed;
    }

    private static string? ExtractGodotVersion(string raw)
    {
        // Matches e.g. PackedStringArray("4.3", "Forward Plus")
        var idx = 0;
        while (idx < raw.Length)
        {
            var open = raw.IndexOf('"', idx);
            if (open < 0) break;
            var close = raw.IndexOf('"', open + 1);
            if (close < 0) break;
            var token = raw[(open + 1)..close];
            if (IsVersionToken(token)) return token;
            idx = close + 1;
        }
        return null;
    }

    private static bool IsVersionToken(string token)
    {
        if (token.Length < 3 || !char.IsDigit(token[0])) return false;
        var dotCount = 0;
        foreach (var ch in token)
        {
            if (ch == '.') { dotCount++; continue; }
            if (!char.IsDigit(ch)) return false;
        }
        return dotCount is 1 or 2;
    }
}
