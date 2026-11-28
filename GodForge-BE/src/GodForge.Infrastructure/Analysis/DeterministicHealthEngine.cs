using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Infrastructure.Analysis;

public sealed class DeterministicHealthEngine : IDeterministicHealthEngine
{
    public const string CurrentRuleSetVersion = "1.0.0";

    public EvaluatedHealthResult Evaluate(
        GodotParseResult parseResult,
        int cycleCount,
        IReadOnlyList<IReadOnlyList<string>> detectedCycles,
        IReadOnlySet<string> activeSuppressionKeys)
    {
        var findings = new List<EvaluatedHealthFinding>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string ruleCode, string category, string severity, string? filePath, string? nodePath, string message, string recommendation, object? evidence = null)
        {
            var key = ComputeStableKey(ruleCode, filePath, nodePath, message);
            if (!seen.Add(key)) return;
            var suppressed = activeSuppressionKeys.Contains(key) ||
                             activeSuppressionKeys.Contains($"{ruleCode}|{filePath ?? ""}|{nodePath ?? ""}");
            findings.Add(new EvaluatedHealthFinding(
                key,
                ruleCode,
                CurrentRuleSetVersion,
                category,
                severity,
                filePath,
                nodePath,
                message,
                recommendation,
                evidence is null ? null : JsonSerializer.Serialize(evidence),
                suppressed));
        }

        // 1. Diagnostics from Godot Validation Gateway & Parser
        foreach (var d in parseResult.Diagnostics)
        {
            var (category, recommendation) = d.Code switch
            {
                "GODOT_PROJECT_FILE_MISSING" => ("structure", "Add a valid project.godot manifest at the repository root."),
                "GODOT_PROJECT_FILE_INVALID" => ("structure", "Repair malformed configuration entries in project.godot."),
                "GODOT_SCENE_NOT_FOUND" => ("structure", "Create at least one .tscn scene and configure run/main_scene in project.godot."),
                "GODOT_RESOURCE_MISSING" => ("dependency", "Restore the missing resource or update the broken res:// reference."),
                "GODOT_RESOURCE_PATH_INVALID" => ("security", "Replace path-traversal references with valid repository-local res:// paths."),
                "GODOT_SYMLINK_ESCAPE" => ("security", "Remove symbolic links from the repository; use Godot res:// paths or Asset Vault."),
                "GODOT_SECRET_DETECTED" => ("security", "Revoke the exposed credential immediately and move secrets to environment variables."),
                "GODOT_DANGEROUS_FILE" => ("security", "Remove committed executables/native binaries from Git or manage approved artifacts separately."),
                "GODOT_SCENE_OVERSIZED" => ("maintainability", "Split large scenes into modular sub-scenes to simplify review and runtime instantiation."),
                "GODOT_GENERATED_CACHE_COMMITTED" => ("maintainability", "Add .godot/ and .import/ to .gitignore and untrack generated cache files."),
                _ => ("maintainability", "Inspect the parser diagnostic and fix the malformed file.")
            };

            Add(d.Code, category, d.Severity, string.IsNullOrEmpty(d.FilePath) ? null : d.FilePath, null, d.Message, recommendation,
                new { d.Code, d.FilePath, d.Line, d.Column });
        }

        // 2. Circular Dependencies (Tarjan SCC)
        foreach (var cycle in detectedCycles.OrderBy(c => string.Join("->", c), StringComparer.Ordinal))
        {
            var chain = string.Join(" -> ", cycle);
            Add(
                "GODOT_CIRCULAR_DEPENDENCY",
                "dependency",
                "warning",
                cycle.FirstOrDefault()?.Replace("res://", "", StringComparison.Ordinal),
                null,
                $"Circular dependency cycle detected: {chain}",
                "Break the cycle using signals, an event bus autoload, or interface decoupling.",
                new { cycle });
        }

        // 3. Orphan / Unused Assets
        var referencedTargets = new HashSet<string>(
            parseResult.Dependencies.Select(d => d.TargetPath),
            StringComparer.OrdinalIgnoreCase);

        foreach (var asset in parseResult.Assets)
        {
            var resPath = $"res://{asset.FilePath}";
            if (!referencedTargets.Contains(resPath) &&
                !asset.FileName.Equals("icon.svg", StringComparison.OrdinalIgnoreCase) &&
                !asset.FileName.Equals("icon.png", StringComparison.OrdinalIgnoreCase))
            {
                Add(
                    "GODOT_ORPHAN_ASSET",
                    "asset",
                    "info",
                    asset.FilePath,
                    null,
                    $"Asset '{asset.FilePath}' is not referenced by any parsed scene, resource, or script.",
                    "Remove unused assets or connect them through a scene/resource or Asset Vault manifest.",
                    new { asset.FilePath, asset.AssetType, asset.FileSizeBytes });
            }

            if (asset.FileSizeBytes > 10 * 1024 * 1024)
            {
                Add(
                    "GODOT_ASSET_OVERSIZED",
                    "asset",
                    "warning",
                    asset.FilePath,
                    null,
                    $"Asset '{asset.FilePath}' is {asset.FileSizeBytes / (1024 * 1024.0):F1} MiB (> 10 MiB threshold).",
                    "Compress large assets or move binary assets into GodForge Asset Vault.",
                    new { asset.FilePath, asset.FileSizeBytes });
            }
        }

        // 4. Duplicate Assets (identical SHA-256 content hash)
        var duplicateGroups = parseResult.Assets
            .Where(a => a.FileSizeBytes > 0)
            .GroupBy(a => a.FileHash, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .OrderBy(g => g.Key, StringComparer.Ordinal);

        foreach (var group in duplicateGroups)
        {
            var paths = group.Select(a => a.FilePath).OrderBy(p => p, StringComparer.Ordinal).ToList();
            Add(
                "GODOT_DUPLICATE_ASSET",
                "asset",
                "warning",
                paths[0],
                null,
                $"Duplicate asset bytes detected across {paths.Count} paths (SHA-256 {group.Key[..12]}): {string.Join(", ", paths)}.",
                "Deduplicate identical files and reference a single canonical asset path.",
                new { sha256 = group.Key, paths, bytesEach = group.First().FileSizeBytes });
        }

        // Deterministic category & overall score calculation (unsuppressed findings only)
        var active = findings.Where(f => !f.IsSuppressed).ToList();
        int ScoreCategory(string category)
        {
            var catFindings = active.Where(f => f.Category == category).ToList();
            var penalty = catFindings.Sum(f => f.Severity switch
            {
                "critical" => 25,
                "warning" => 8,
                _ => 2
            });
            return Math.Clamp(100 - penalty, 0, 100);
        }

        var categories = new HealthCategoryScores(
            Structure: ScoreCategory("structure"),
            Dependency: ScoreCategory("dependency"),
            Asset: ScoreCategory("asset"),
            Security: ScoreCategory("security"),
            Maintainability: ScoreCategory("maintainability"));

        var overall = (int)Math.Round(
            categories.Structure * 0.25 +
            categories.Dependency * 0.25 +
            categories.Security * 0.25 +
            categories.Asset * 0.15 +
            categories.Maintainability * 0.10);

        var orderedFindings = findings
            .OrderBy(f => f.Severity switch { "critical" => 0, "warning" => 1, _ => 2 })
            .ThenBy(f => f.RuleCode, StringComparer.Ordinal)
            .ThenBy(f => f.FilePath ?? "", StringComparer.Ordinal)
            .ToList();

        return new EvaluatedHealthResult(
            CurrentRuleSetVersion,
            Math.Clamp(overall, 0, 100),
            categories,
            active.Count(f => f.Severity == "critical"),
            active.Count(f => f.Severity == "warning"),
            active.Count(f => f.Severity == "info"),
            orderedFindings);
    }

    public static string ComputeStableKey(string ruleCode, string? filePath, string? nodePath, string message)
    {
        var raw = $"{ruleCode}|{filePath ?? ""}|{nodePath ?? ""}|{message}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16].ToLowerInvariant();
    }
}
