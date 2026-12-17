using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models.Analysis;

namespace GodForge.Infrastructure.Analysis;

public sealed class DeterministicHealthEngine : IDeterministicHealthEngine
{
    public const string CurrentRuleSetVersion = "1.0.0";

    public static readonly IReadOnlySet<string> CanonicalRuleCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "GODOT_PROJECT_FILE_MISSING",
        "GODOT_PROJECT_FILE_INVALID",
        "GODOT_SCENE_NOT_FOUND",
        "GODOT_RESOURCE_MISSING",
        "GODOT_RESOURCE_PATH_INVALID",
        "GODOT_SYMLINK_ESCAPE",
        "GODOT_SECRET_DETECTED",
        "GODOT_DANGEROUS_FILE",
        "GODOT_SCENE_OVERSIZED",
        "GODOT_GENERATED_CACHE_COMMITTED",
        "GODOT_CIRCULAR_DEPENDENCY",
        "GODOT_ORPHAN_ASSET",
        "GODOT_ASSET_OVERSIZED",
        "GODOT_DUPLICATE_ASSET"
    };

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
            var firstRel = cycle.FirstOrDefault() is { } first
                ? GodotPathIdentity.ToRepositoryRelative(first, parseResult.ProjectRootPath)
                : null;
            Add(
                "GODOT_CIRCULAR_DEPENDENCY",
                "dependency",
                "warning",
                firstRel,
                null,
                $"Circular dependency cycle detected: {chain}",
                "Break the cycle using signals, an event bus autoload, or interface decoupling.",
                new { sccMembers = cycle, memberCount = cycle.Count });
        }

        // 3. Orphan / Potentially Unused Assets (canonical project-relative res:// matching!)
        var referencedTargets = new HashSet<string>(
            parseResult.Dependencies.Select(d => d.TargetPath),
            StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(parseResult.MainScene))
            referencedTargets.Add(parseResult.MainScene);

        if (parseResult.References is not null)
        {
            foreach (var r in parseResult.References)
            {
                if (r.ReferenceKind == CodeReferenceKinds.ResourceLoad &&
                    r.ResolutionStatus == CodeResolutionStatuses.Resolved &&
                    r.TargetFilePath is not null)
                {
                    referencedTargets.Add(GodotPathIdentity.ToResPath(r.TargetFilePath, parseResult.ProjectRootPath));
                }
            }
        }

        var hasDynamicResourceLoads = parseResult.References?.Any(r =>
            r.ReferenceKind == CodeReferenceKinds.ResourceLoad &&
            r.ResolutionStatus == CodeResolutionStatuses.Dynamic) == true;

        foreach (var asset in parseResult.Assets)
        {
            var resPath = GodotPathIdentity.ToResPath(asset.FilePath, parseResult.ProjectRootPath);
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
                    $"Asset '{asset.FilePath}' has no static references found in parsed scenes, resources, or scripts.",
                    "Verify whether this asset is loaded dynamically at runtime; otherwise remove it or connect it through a scene/resource or Asset Vault manifest.",
                    new
                    {
                        asset.FilePath,
                        asset.AssetType,
                        asset.FileSizeBytes,
                        usageStatus = hasDynamicResourceLoads ? "unknown_dynamic_loads_present" : "no_static_references_found"
                    });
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

        // Honest per-rule coverage tracking: skipped/oversized/unreadable/unsupported files MUST downgrade affected rules to Partial!
        var coveredFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (parseResult.HasProjectGodot)
        {
            var manifestPath = string.IsNullOrEmpty(parseResult.ProjectRootPath)
                ? "project.godot"
                : $"{parseResult.ProjectRootPath.Trim('/')}/project.godot";
            coveredFiles.Add(manifestPath);
        }
        foreach (var s in parseResult.Scenes) coveredFiles.Add(s.FilePath);
        foreach (var sc in parseResult.Scripts) coveredFiles.Add(sc.FilePath);
        foreach (var r in parseResult.Resources) coveredFiles.Add(r.FilePath);
        foreach (var a in parseResult.Assets) coveredFiles.Add(a.FilePath);

        var incompleteOrErroredFiles = parseResult.Diagnostics
            .Where(d => !string.IsNullOrWhiteSpace(d.FilePath) &&
                        (string.Equals(d.Severity, "error", StringComparison.OrdinalIgnoreCase) ||
                         d.Code is "GODOT_TEXT_FILE_TOO_LARGE" or "PARSER_FILE_READ_FAILED" or "GODOT_BINARY_FORMAT_UNSUPPORTED"
                             or "PARSER_MALFORMED_SCENE" or "PARSER_MALFORMED_HEADER" or "PARSER_MALFORMED_NODE"
                             or "GODOT_SYMLINK_ESCAPE" or "GODOT_PROJECT_FILE_INVALID"))
            .Select(d => d.FilePath!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var erroredSceneFiles = incompleteOrErroredFiles
            .Where(p => p.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".scn", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var erroredSourceFiles = incompleteOrErroredFiles
            .Where(p => p.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) ||
                        p.EndsWith(".scn", StringComparison.OrdinalIgnoreCase) ||
                        p.EndsWith(".tres", StringComparison.OrdinalIgnoreCase) ||
                        p.EndsWith(".res", StringComparison.OrdinalIgnoreCase) ||
                        p.EndsWith(".gd", StringComparison.OrdinalIgnoreCase) ||
                        p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var isTruncatedOrLimited = parseResult.Diagnostics.Any(d =>
            d.Code.Contains("TRUNCATED", StringComparison.OrdinalIgnoreCase) ||
            d.Code.Contains("LIMIT", StringComparison.OrdinalIgnoreCase) ||
            d.Code.Contains("INCOMPLETE", StringComparison.OrdinalIgnoreCase) ||
            d.Code.Contains("QUOTA", StringComparison.OrdinalIgnoreCase));

        // A project with warnings (e.g. one oversized file or missing scene) is NOT invalid; only missing/invalid manifest or quota-invalid skips downstream rules.
        var hasValidProject =
            parseResult.HasProjectGodot &&
            !string.Equals(parseResult.ValidationStatus, "invalid", StringComparison.OrdinalIgnoreCase);

        var ruleEvaluations = new List<RuleEvaluationRecord>();
        void RecordRule(string code, string status, int coveredCount, IReadOnlySet<string>? failedFiles = null, string? detail = null)
            => ruleEvaluations.Add(new RuleEvaluationRecord(code, status, coveredCount, failedFiles, detail));

        RecordRule("GODOT_PROJECT_FILE_MISSING", RuleEvaluationStatus.Completed, parseResult.HasProjectGodot ? 1 : 0, null, "Checked repository for project.godot.");
        RecordRule("GODOT_PROJECT_FILE_INVALID",
            parseResult.HasProjectGodot ? RuleEvaluationStatus.Completed : RuleEvaluationStatus.Skipped,
            parseResult.HasProjectGodot ? 1 : 0,
            null,
            parseResult.HasProjectGodot ? "Validated project.godot." : "Skipped because project.godot is missing.");

        var workspaceScanStatus = parseResult.TotalFileCount <= 0
            ? RuleEvaluationStatus.Skipped
            : isTruncatedOrLimited
                ? RuleEvaluationStatus.Partial
                : RuleEvaluationStatus.Completed;
        foreach (var wsRule in new[] { "GODOT_SYMLINK_ESCAPE", "GODOT_SECRET_DETECTED", "GODOT_DANGEROUS_FILE", "GODOT_GENERATED_CACHE_COMMITTED" })
        {
            RecordRule(wsRule, workspaceScanStatus, parseResult.TotalFileCount, null,
                workspaceScanStatus == RuleEvaluationStatus.Partial ? "Repository scan hit size/file limits." : null);
        }

        var sceneRuleStatus = !hasValidProject
            ? RuleEvaluationStatus.Skipped
            : isTruncatedOrLimited || erroredSceneFiles.Count > 0
                ? RuleEvaluationStatus.Partial
                : RuleEvaluationStatus.Completed;
        RecordRule("GODOT_SCENE_NOT_FOUND", sceneRuleStatus, parseResult.Scenes.Count, erroredSceneFiles.Count > 0 ? erroredSceneFiles : null);
        RecordRule("GODOT_SCENE_OVERSIZED", sceneRuleStatus, parseResult.Scenes.Count, erroredSceneFiles.Count > 0 ? erroredSceneFiles : null);

        var dependencyRuleStatus = !hasValidProject
            ? RuleEvaluationStatus.Skipped
            : isTruncatedOrLimited || erroredSourceFiles.Count > 0
                ? RuleEvaluationStatus.Partial
                : RuleEvaluationStatus.Completed;
        RecordRule("GODOT_RESOURCE_MISSING", dependencyRuleStatus, parseResult.Scenes.Count + parseResult.Scripts.Count + parseResult.Resources.Count, erroredSourceFiles.Count > 0 ? erroredSourceFiles : null);
        RecordRule("GODOT_RESOURCE_PATH_INVALID", dependencyRuleStatus, parseResult.Scenes.Count + parseResult.Scripts.Count + parseResult.Resources.Count, erroredSourceFiles.Count > 0 ? erroredSourceFiles : null);
        RecordRule("GODOT_CIRCULAR_DEPENDENCY", dependencyRuleStatus, parseResult.Scenes.Count + parseResult.Scripts.Count + parseResult.Resources.Count, erroredSourceFiles.Count > 0 ? erroredSourceFiles : null);

        var assetRuleStatus = !hasValidProject
            ? RuleEvaluationStatus.Skipped
            : isTruncatedOrLimited
                ? RuleEvaluationStatus.Partial
                : RuleEvaluationStatus.Completed;
        RecordRule("GODOT_ORPHAN_ASSET", assetRuleStatus, parseResult.Assets.Count);
        RecordRule("GODOT_ASSET_OVERSIZED", assetRuleStatus, parseResult.Assets.Count);
        RecordRule("GODOT_DUPLICATE_ASSET", assetRuleStatus, parseResult.Assets.Count);

        var knownCodes = ruleEvaluations.Select(r => r.RuleCode).ToHashSet(StringComparer.Ordinal);
        foreach (var extraCode in parseResult.Diagnostics.Select(d => d.Code).Where(c => !string.IsNullOrWhiteSpace(c) && !knownCodes.Contains(c)).Distinct(StringComparer.Ordinal))
        {
            var isUnsupported = extraCode.Contains("UNSUPPORTED", StringComparison.OrdinalIgnoreCase);
            RecordRule(extraCode, isUnsupported ? RuleEvaluationStatus.Unsupported : RuleEvaluationStatus.Failed, 0, incompleteOrErroredFiles.Count > 0 ? incompleteOrErroredFiles : null, "Diagnostic emitted outside completed rule evaluation.");
        }

        var evaluatedRules = ruleEvaluations
            .Where(r => string.Equals(r.Status, RuleEvaluationStatus.Completed, StringComparison.Ordinal))
            .Select(r => r.RuleCode)
            .ToHashSet(StringComparer.Ordinal);

        return new EvaluatedHealthResult(
            CurrentRuleSetVersion,
            Math.Clamp(overall, 0, 100),
            categories,
            active.Count(f => f.Severity == "critical"),
            active.Count(f => f.Severity == "warning"),
            active.Count(f => f.Severity == "info"),
            orderedFindings,
            evaluatedRules,
            ruleEvaluations,
            coveredFiles);
    }

    public static string ComputeStableKey(string ruleCode, string? filePath, string? nodePath, string message)
    {
        var raw = $"{ruleCode}|{filePath ?? ""}|{nodePath ?? ""}|{message}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16].ToLowerInvariant();
    }
}
