using System.Globalization;
using System.Text.RegularExpressions;
using GodForge.Application.Features.Media;

namespace GodForge.Infrastructure.Media;

/// <summary>
/// Pure static text parser for Godot 4 .import, .tres (SpriteFrames / TileSet / AtlasTexture),
/// and .tscn (Sprite2D / AnimatedSprite2D) files. Never executes Godot scripts or resources.
/// </summary>
public static class GodotMediaMetadataParser
{
    private static readonly Regex KeyValueRegex = new(@"^([A-Za-z0-9_./-]+)\s*=\s*(.+)$", RegexOptions.Compiled);
    private static readonly Regex Rect2Regex = new(@"Rect2\(\s*(-?\d+(?:\.\d+)?)\s*,\s*(-?\d+(?:\.\d+)?)\s*,\s*(\d+(?:\.\d+)?)\s*,\s*(\d+(?:\.\d+)?)\s*\)", RegexOptions.Compiled);
    private static readonly Regex Vector2iRegex = new(@"Vector2i?\(\s*(-?\d+(?:\.\d+)?)\s*,\s*(-?\d+(?:\.\d+)?)\s*\)", RegexOptions.Compiled);
    private static readonly Regex ExtResourceRegex = new(@"\[ext_resource\s+[^\]]*path=""([^""]+)""[^\]]*id=""([^""]+)""", RegexOptions.Compiled);
    private static readonly Regex SubResourceHeaderRegex = new(@"^\[sub_resource\s+type=""([^""]+)""\s+id=""([^""]+)""\]", RegexOptions.Compiled);
    private static readonly Regex SubResourceRefRegex = new(@"SubResource\(\s*""([^""]+)""\s*\)", RegexOptions.Compiled);
    private static readonly Regex TileCoordRegex = new(@"^(\d+:\d+)/\d+\s*=", RegexOptions.Compiled);

    public static GodotImportInfoDto? ParseImportFile(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;

        string? importer = null;
        string? type = null;
        string? uid = null;
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = "";

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim().ToLowerInvariant();
                continue;
            }

            var match = KeyValueRegex.Match(line);
            if (!match.Success) continue;
            var key = match.Groups[1].Value.Trim();
            var value = match.Groups[2].Value.Trim().Trim('"');

            if (section == "remap")
            {
                if (key.Equals("importer", StringComparison.OrdinalIgnoreCase)) importer = value;
                else if (key.Equals("type", StringComparison.OrdinalIgnoreCase)) type = value;
                else if (key.Equals("uid", StringComparison.OrdinalIgnoreCase)) uid = value;
            }
            else if (section == "params")
            {
                parameters[key] = value;
            }
        }

        if (importer is null && type is null && parameters.Count == 0)
            return null;

        return new GodotImportInfoDto(importer, type, uid, parameters);
    }

    /// <summary>
    /// Extracts SpriteFrames animations and TileSetAtlasSource definitions referencing a target image path
    /// from a .tres or .tscn text document.
    /// </summary>
    public static (IReadOnlyList<GodotSpriteAnimationDto> Animations, IReadOnlyList<GodotTileSetAtlasDto> Atlases)
        ParseResourceReferences(string resourcePath, string content, string targetNormalizedPath)
    {
        var animations = new List<GodotSpriteAnimationDto>();
        var atlases = new List<GodotTileSetAtlasDto>();

        if (string.IsNullOrWhiteSpace(content))
            return (animations, atlases);

        // 1) Map ext_resource IDs whose path matches targetNormalizedPath
        var matchingExtIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in ExtResourceRegex.Matches(content))
        {
            var resPath = NormalizeResPath(m.Groups[1].Value);
            if (resPath.Equals(targetNormalizedPath, StringComparison.OrdinalIgnoreCase) ||
                resPath.EndsWith("/" + targetNormalizedPath, StringComparison.OrdinalIgnoreCase) ||
                targetNormalizedPath.EndsWith("/" + resPath, StringComparison.OrdinalIgnoreCase))
            {
                matchingExtIds.Add(m.Groups[2].Value);
            }
        }

        if (matchingExtIds.Count == 0)
            return (animations, atlases);

        // 2) Scan [sub_resource] blocks for AtlasTexture and TileSetAtlasSource
        var atlasRegionsBySubId = new Dictionary<string, (int X, int Y, int W, int H)>(StringComparer.Ordinal);
        var lines = content.Replace("\r\n", "\n").Split('\n');

        string? curSubType = null;
        string? curSubId = null;
        var curBlock = new List<string>();

        void FlushSubResource()
        {
            if (curSubType is null || curSubId is null) return;
            var blockText = string.Join('\n', curBlock);
            var referencesTarget = matchingExtIds.Any(id => blockText.Contains($"ExtResource(\"{id}\")", StringComparison.Ordinal));
            if (!referencesTarget) return;

            if (curSubType.Equals("AtlasTexture", StringComparison.OrdinalIgnoreCase))
            {
                var rMatch = Rect2Regex.Match(blockText);
                if (rMatch.Success)
                {
                    atlasRegionsBySubId[curSubId] = (
                        (int)Math.Round(double.Parse(rMatch.Groups[1].Value, CultureInfo.InvariantCulture)),
                        (int)Math.Round(double.Parse(rMatch.Groups[2].Value, CultureInfo.InvariantCulture)),
                        Math.Max(1, (int)Math.Round(double.Parse(rMatch.Groups[3].Value, CultureInfo.InvariantCulture))),
                        Math.Max(1, (int)Math.Round(double.Parse(rMatch.Groups[4].Value, CultureInfo.InvariantCulture))));
                }
            }
            else if (curSubType.Equals("TileSetAtlasSource", StringComparison.OrdinalIgnoreCase))
            {
                int tileW = 16, tileH = 16, marginX = 0, marginY = 0, sepX = 0, sepY = 0;
                var coords = new List<string>();

                foreach (var bl in curBlock)
                {
                    var trimmed = bl.Trim();
                    if (trimmed.StartsWith("texture_region_size", StringComparison.OrdinalIgnoreCase))
                    {
                        var vm = Vector2iRegex.Match(trimmed);
                        if (vm.Success)
                        {
                            tileW = Math.Max(1, (int)Math.Round(double.Parse(vm.Groups[1].Value, CultureInfo.InvariantCulture)));
                            tileH = Math.Max(1, (int)Math.Round(double.Parse(vm.Groups[2].Value, CultureInfo.InvariantCulture)));
                        }
                    }
                    else if (trimmed.StartsWith("margins", StringComparison.OrdinalIgnoreCase))
                    {
                        var vm = Vector2iRegex.Match(trimmed);
                        if (vm.Success)
                        {
                            marginX = Math.Max(0, (int)Math.Round(double.Parse(vm.Groups[1].Value, CultureInfo.InvariantCulture)));
                            marginY = Math.Max(0, (int)Math.Round(double.Parse(vm.Groups[2].Value, CultureInfo.InvariantCulture)));
                        }
                    }
                    else if (trimmed.StartsWith("separation", StringComparison.OrdinalIgnoreCase))
                    {
                        var vm = Vector2iRegex.Match(trimmed);
                        if (vm.Success)
                        {
                            sepX = Math.Max(0, (int)Math.Round(double.Parse(vm.Groups[1].Value, CultureInfo.InvariantCulture)));
                            sepY = Math.Max(0, (int)Math.Round(double.Parse(vm.Groups[2].Value, CultureInfo.InvariantCulture)));
                        }
                    }
                    else
                    {
                        var cm = TileCoordRegex.Match(trimmed);
                        if (cm.Success && coords.Count < 512)
                            coords.Add(cm.Groups[1].Value);
                    }
                }

                atlases.Add(new GodotTileSetAtlasDto(resourcePath, tileW, tileH, marginX, marginY, sepX, sepY, coords.Distinct().ToList()));
            }
        }

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('['))
            {
                FlushSubResource();
                curBlock.Clear();
                var sm = SubResourceHeaderRegex.Match(trimmed);
                if (sm.Success)
                {
                    curSubType = sm.Groups[1].Value;
                    curSubId = sm.Groups[2].Value;
                }
                else
                {
                    curSubType = null;
                    curSubId = null;
                }
            }
            else if (curSubType is not null)
            {
                curBlock.Add(line);
            }
        }
        FlushSubResource();

        // 3) Parse SpriteFrames animations = [ { "frames": [...], "loop": true, "name": &"idle", "speed": 8.0 } ]
        if (atlasRegionsBySubId.Count > 0 && content.Contains("animations = [", StringComparison.Ordinal))
        {
            var animStart = content.IndexOf("animations = [", StringComparison.Ordinal);
            var animSlice = content[animStart..Math.Min(content.Length, animStart + 64_000)];
            var entryMatches = Regex.Matches(
                animSlice,
                @"\{[^{}]*""frames""\s*:\s*\[(?<frames>[^\]]*)\][^{}]*""loop""\s*:\s*(?<loop>true|false)[^{}]*""name""\s*:\s*&?""(?<name>[^""]+)""[^{}]*""speed""\s*:\s*(?<speed>\d+(?:\.\d+)?)",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);

            foreach (Match em in entryMatches)
            {
                var framesText = em.Groups["frames"].Value;
                var frameList = new List<SpriteFrameRegionDto>();

                var frameObjs = Regex.Matches(framesText, @"\{(?<body>[^{}]+)\}", RegexOptions.Singleline);
                foreach (Match fm in frameObjs)
                {
                    var body = fm.Groups["body"].Value;
                    var subRef = SubResourceRefRegex.Match(body);
                    if (!subRef.Success) continue;
                    if (!atlasRegionsBySubId.TryGetValue(subRef.Groups[1].Value, out var rect)) continue;

                    double dur = 1.0;
                    var durMatch = Regex.Match(body, @"""duration""\s*:\s*(\d+(?:\.\d+)?)");
                    if (durMatch.Success && double.TryParse(durMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var parsedDur) && parsedDur > 0)
                        dur = parsedDur;

                    frameList.Add(new SpriteFrameRegionDto(rect.X, rect.Y, rect.W, rect.H, dur));
                }

                if (frameList.Count > 0)
                {
                    var fps = double.TryParse(em.Groups["speed"].Value, CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 5.0;
                    var loop = em.Groups["loop"].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
                    animations.Add(new GodotSpriteAnimationDto(em.Groups["name"].Value, fps, loop, resourcePath, frameList));
                }
            }
        }

        return (animations, atlases);
    }

    public static GodotSpriteSheetHintDto? TryParseSpriteNodeProperties(string scenePath, string? propertiesJson)
    {
        if (string.IsNullOrWhiteSpace(propertiesJson)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(propertiesJson);
            var root = doc.RootElement;
            int hframes = 1, vframes = 1;
            if (root.TryGetProperty("hframes", out var hf) && int.TryParse(hf.ToString(), out var ph) && ph > 0) hframes = ph;
            if (root.TryGetProperty("vframes", out var vf) && int.TryParse(vf.ToString(), out var pv) && pv > 0) vframes = pv;

            int? rx = null, ry = null, rw = null, rh = null;
            if (root.TryGetProperty("region_rect", out var rr))
            {
                var m = Rect2Regex.Match(rr.ToString());
                if (m.Success)
                {
                    rx = (int)Math.Round(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
                    ry = (int)Math.Round(double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                    rw = Math.Max(1, (int)Math.Round(double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)));
                    rh = Math.Max(1, (int)Math.Round(double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture)));
                }
            }

            if (hframes > 1 || vframes > 1 || rw.HasValue)
                return new GodotSpriteSheetHintDto(scenePath, hframes, vframes, rx, ry, rw, rh);
        }
        catch { }
        return null;
    }

    private static string NormalizeResPath(string raw)
    {
        var p = raw.Trim().Replace('\\', '/');
        if (p.StartsWith("res://", StringComparison.OrdinalIgnoreCase)) p = p[6..];
        return p.TrimStart('/');
    }
}
