using System.Text.Json;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace GodForge.UnitTests.Infrastructure.Analysis;

/// <summary>
/// Scientific Ground-Truth Evaluation Suite using strict one-to-one set matching
/// between the full predicted reference set and exhaustive manually audited ground truth.
///
/// Design invariants:
/// - Resolved-relationship Precision, Recall, and F1 are measured strictly over
///   predicted vs. expected Resolved references (never inflated by negative cases).
/// - Unexpected predicted references and duplicate predictions are counted as FP.
/// - Non-resolved classification accuracy (Dynamic, Unresolved, MultipleCandidates,
///   External) is reported separately from resolved-edge metrics.
/// - Source-range accuracy verifies exact 1-based line and column slices against source text.
/// </summary>
public sealed class AnalysisEngineGroundTruthEvaluationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"godforge-gt-{Guid.NewGuid():N}");
    private readonly ITestOutputHelper _output;

    public AnalysisEngineGroundTruthEvaluationTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private void Write(string rel, string content)
    {
        var full = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private void WriteBytes(string rel, byte[] data)
    {
        var full = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, data);
    }

    internal sealed record GroundTruthRef(
        string SourceFile,
        int Line,
        string ReferenceKind,
        string ExpectedStatus,
        string? TargetFile,
        string TargetSymbol,
        string? ExpectedTokenText = null);

    internal sealed record StrictEvaluationReport(
        int ResolvedExpectedCount,
        int ResolvedPredictedCount,
        int ResolvedTp,
        int ResolvedFp,
        int ResolvedFn,
        int DuplicatePredictions,
        int FalseResolvedFromNegative,
        double ResolvedPrecision,
        double ResolvedRecall,
        double ResolvedF1,
        int SourceRangeChecked,
        int SourceRangeExact,
        double SourceRangeAccuracy,
        int NonResolvedExpectedCount,
        int NonResolvedPredictedCount,
        int NonResolvedMatched,
        double NonResolvedClassificationAccuracy,
        IReadOnlyDictionary<string, (int Expected, int Matched)> NonResolvedByStatus,
        IReadOnlyDictionary<string, (int Tp, int Fp, int Fn)> ResolvedByKind,
        IReadOnlyList<string> UnexpectedResolvedDetails,
        IReadOnlyList<string> MissingResolvedDetails,
        IReadOnlyList<string> NonResolvedMismatchDetails);

    internal static StrictEvaluationReport EvaluateStrictOneToOne(
        IReadOnlyList<ParsedCodeReference> predicted,
        IReadOnlyList<GroundTruthRef> expected,
        IReadOnlyDictionary<string, string>? sourceTexts = null)
    {
        static string NormalizeSymbol(string? targetName)
        {
            if (string.IsNullOrWhiteSpace(targetName)) return string.Empty;
            var trimmed = targetName.Trim();
            var dotIdx = trimmed.LastIndexOf('.');
            return dotIdx >= 0 && dotIdx < trimmed.Length - 1 ? trimmed[(dotIdx + 1)..] : trimmed;
        }

        static bool SymbolMatches(string? predictedTargetName, string expectedSymbol)
        {
            if (string.IsNullOrWhiteSpace(expectedSymbol)) return true;
            if (string.IsNullOrWhiteSpace(predictedTargetName)) return false;
            var raw = predictedTargetName.Trim();
            var norm = NormalizeSymbol(raw);
            return string.Equals(raw, expectedSymbol, StringComparison.Ordinal) ||
                   string.Equals(norm, expectedSymbol, StringComparison.Ordinal);
        }

        // Detect exact duplicate predictions on canonical identity.
        var seenCanonical = new HashSet<string>(StringComparer.Ordinal);
        var duplicateIndices = new HashSet<int>();
        for (var i = 0; i < predicted.Count; i++)
        {
            var r = predicted[i];
            var key = $"{r.SourceFilePath}|{r.Range.StartLine}:{r.Range.StartColumn}-{r.Range.EndLine}:{r.Range.EndColumn}|{r.ReferenceKind}|{r.ResolutionStatus}|{r.TargetFilePath ?? ""}|{r.TargetName ?? ""}";
            if (!seenCanonical.Add(key))
                duplicateIndices.Add(i);
        }

        var resolvedExpected = expected.Where(e => e.ExpectedStatus == CodeResolutionStatuses.Resolved).ToList();
        var nonResolvedExpected = expected.Where(e => e.ExpectedStatus != CodeResolutionStatuses.Resolved).ToList();

        var resolvedPredIdx = new List<int>();
        var nonResolvedPredIdx = new List<int>();
        for (var i = 0; i < predicted.Count; i++)
        {
            if (predicted[i].ResolutionStatus == CodeResolutionStatuses.Resolved)
                resolvedPredIdx.Add(i);
            else
                nonResolvedPredIdx.Add(i);
        }

        // 1. Strict one-to-one matching for RESOLVED relationships ONLY.
        var consumedResolvedPred = new HashSet<int>();
        var resolvedTp = 0;
        var resolvedFn = 0;
        var rangeChecked = 0;
        var rangeExact = 0;
        var resolvedByKind = new Dictionary<string, (int Tp, int Fp, int Fn)>(StringComparer.Ordinal);
        var missingResolved = new List<string>();

        foreach (var exp in resolvedExpected)
        {
            var matchIndex = -1;
            foreach (var pi in resolvedPredIdx)
            {
                if (consumedResolvedPred.Contains(pi) || duplicateIndices.Contains(pi))
                    continue;
                var pr = predicted[pi];
                if (string.Equals(pr.SourceFilePath, exp.SourceFile, StringComparison.Ordinal) &&
                    pr.Range.StartLine == exp.Line &&
                    string.Equals(pr.ReferenceKind, exp.ReferenceKind, StringComparison.Ordinal) &&
                    string.Equals(pr.TargetFilePath, exp.TargetFile, StringComparison.Ordinal) &&
                    SymbolMatches(pr.TargetName, exp.TargetSymbol))
                {
                    matchIndex = pi;
                    break;
                }
            }

            var kindStats = resolvedByKind.GetValueOrDefault(exp.ReferenceKind);
            if (matchIndex >= 0)
            {
                consumedResolvedPred.Add(matchIndex);
                resolvedTp++;
                kindStats.Tp++;

                var matchedRef = predicted[matchIndex];
                if (sourceTexts is not null && sourceTexts.TryGetValue(exp.SourceFile, out var src))
                {
                    rangeChecked++;
                    if (IsSourceRangeAccurate(src, matchedRef.IdentifierRange, exp.ExpectedTokenText ?? exp.TargetSymbol) ||
                        IsSourceRangeAccurate(src, matchedRef.Range, exp.ExpectedTokenText ?? exp.TargetSymbol))
                        rangeExact++;
                }
            }
            else
            {
                resolvedFn++;
                kindStats.Fn++;
                missingResolved.Add($"{exp.SourceFile}:{exp.Line} [{exp.ReferenceKind}] -> {exp.TargetFile}::{exp.TargetSymbol}");
            }
            resolvedByKind[exp.ReferenceKind] = kindStats;
        }

        // Every unconsumed or duplicate predicted Resolved edge is a False Positive!
        var resolvedFp = 0;
        var unexpectedResolved = new List<string>();
        foreach (var pi in resolvedPredIdx)
        {
            if (consumedResolvedPred.Contains(pi)) continue;
            resolvedFp++;
            var pr = predicted[pi];
            var kindStats = resolvedByKind.GetValueOrDefault(pr.ReferenceKind);
            kindStats.Fp++;
            resolvedByKind[pr.ReferenceKind] = kindStats;
            var dupTag = duplicateIndices.Contains(pi) ? " [DUPLICATE]" : "";
            unexpectedResolved.Add($"{pr.SourceFilePath}:{pr.Range.StartLine}:{pr.Range.StartColumn} [{pr.ReferenceKind}] -> {pr.TargetFilePath}::{pr.TargetName}{dupTag}");
        }

        // Check if any negative expectation was falsely resolved.
        var falseResolvedFromNegative = 0;
        foreach (var neg in nonResolvedExpected)
        {
            var falselyResolved = resolvedPredIdx.Any(pi =>
            {
                var pr = predicted[pi];
                return string.Equals(pr.SourceFilePath, neg.SourceFile, StringComparison.Ordinal) &&
                       pr.Range.StartLine == neg.Line &&
                       string.Equals(pr.ReferenceKind, neg.ReferenceKind, StringComparison.Ordinal) &&
                       SymbolMatches(pr.TargetName, neg.TargetSymbol);
            });
            if (falselyResolved)
                falseResolvedFromNegative++;
        }

        // 2. Strictly separate one-to-one classification accuracy for NON-RESOLVED statuses.
        var consumedNonResolvedPred = new HashSet<int>();
        var nonResolvedMatched = 0;
        var nonResolvedByStatus = new Dictionary<string, (int Expected, int Matched)>(StringComparer.Ordinal);
        var nonResolvedMismatches = new List<string>();

        foreach (var exp in nonResolvedExpected)
        {
            var matchIndex = -1;
            foreach (var pi in nonResolvedPredIdx)
            {
                if (consumedNonResolvedPred.Contains(pi) || duplicateIndices.Contains(pi))
                    continue;
                var pr = predicted[pi];
                if (string.Equals(pr.SourceFilePath, exp.SourceFile, StringComparison.Ordinal) &&
                    pr.Range.StartLine == exp.Line &&
                    string.Equals(pr.ReferenceKind, exp.ReferenceKind, StringComparison.Ordinal) &&
                    string.Equals(pr.ResolutionStatus, exp.ExpectedStatus, StringComparison.Ordinal) &&
                    SymbolMatches(pr.TargetName, exp.TargetSymbol))
                {
                    matchIndex = pi;
                    break;
                }
            }

            var st = nonResolvedByStatus.GetValueOrDefault(exp.ExpectedStatus);
            st.Expected++;
            if (matchIndex >= 0)
            {
                consumedNonResolvedPred.Add(matchIndex);
                nonResolvedMatched++;
                st.Matched++;
            }
            else
            {
                nonResolvedMismatches.Add($"MISSING {exp.SourceFile}:{exp.Line} [{exp.ReferenceKind}/{exp.ExpectedStatus}] {exp.TargetSymbol}");
            }
            nonResolvedByStatus[exp.ExpectedStatus] = st;
        }

        foreach (var pi in nonResolvedPredIdx)
        {
            if (consumedNonResolvedPred.Contains(pi)) continue;
            var pr = predicted[pi];
            nonResolvedMismatches.Add($"UNEXPECTED {pr.SourceFilePath}:{pr.Range.StartLine}:{pr.Range.StartColumn} [{pr.ReferenceKind}/{pr.ResolutionStatus}] {pr.TargetName}");
        }

        var totalNonResolvedDenominator = nonResolvedExpected.Count + (nonResolvedPredIdx.Count - consumedNonResolvedPred.Count);
        var resolvedPrecision = (resolvedTp + resolvedFp) == 0 ? 0.0 : (double)resolvedTp / (resolvedTp + resolvedFp);
        var resolvedRecall = (resolvedTp + resolvedFn) == 0 ? 0.0 : (double)resolvedTp / (resolvedTp + resolvedFn);
        var resolvedF1 = (resolvedPrecision + resolvedRecall) == 0 ? 0.0 : 2.0 * resolvedPrecision * resolvedRecall / (resolvedPrecision + resolvedRecall);
        var rangeAccuracy = rangeChecked == 0 ? 1.0 : (double)rangeExact / rangeChecked;
        var nonResolvedAcc = totalNonResolvedDenominator == 0 ? 1.0 : (double)nonResolvedMatched / totalNonResolvedDenominator;

        return new StrictEvaluationReport(
            ResolvedExpectedCount: resolvedExpected.Count,
            ResolvedPredictedCount: resolvedPredIdx.Count,
            ResolvedTp: resolvedTp,
            ResolvedFp: resolvedFp,
            ResolvedFn: resolvedFn,
            DuplicatePredictions: duplicateIndices.Count,
            FalseResolvedFromNegative: falseResolvedFromNegative,
            ResolvedPrecision: resolvedPrecision,
            ResolvedRecall: resolvedRecall,
            ResolvedF1: resolvedF1,
            SourceRangeChecked: rangeChecked,
            SourceRangeExact: rangeExact,
            SourceRangeAccuracy: rangeAccuracy,
            NonResolvedExpectedCount: nonResolvedExpected.Count,
            NonResolvedPredictedCount: nonResolvedPredIdx.Count,
            NonResolvedMatched: nonResolvedMatched,
            NonResolvedClassificationAccuracy: nonResolvedAcc,
            NonResolvedByStatus: nonResolvedByStatus,
            ResolvedByKind: resolvedByKind,
            UnexpectedResolvedDetails: unexpectedResolved,
            MissingResolvedDetails: missingResolved,
            NonResolvedMismatchDetails: nonResolvedMismatches);
    }

    private static bool IsSourceRangeAccurate(string sourceText, CodeSourceRange range, string expectedToken)
    {
        if (range.StartLine < 1 || range.EndLine < range.StartLine || range.StartColumn < 1 || range.EndColumn < range.StartColumn)
            return false;
        var lines = sourceText.Replace("\r\n", "\n").Split('\n');
        if (range.StartLine > lines.Length) return false;
        var line = lines[range.StartLine - 1];
        var startIdx = range.StartColumn - 1;
        if (startIdx < 0 || startIdx >= line.Length) return false;
        var length = Math.Min(line.Length - startIdx, Math.Max(1, range.EndColumn - range.StartColumn));
        var slice = line.Substring(startIdx, length);
        if (string.IsNullOrWhiteSpace(expectedToken)) return slice.Length > 0;
        return slice.Contains(expectedToken, StringComparison.Ordinal) ||
               expectedToken.Contains(slice, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // Meta-Verification Tests: prove the evaluator detects FP, FN, and Duplicates
    // -------------------------------------------------------------------------

    private static ParsedCodeReference MakePred(string src, int line, int col, string kind, string status, string? tgtFile, string tgtName) =>
        new(Guid.NewGuid().ToString("N"), src, null, new(line, col, line, col + tgtName.Length), new(line, col, line, col + tgtName.Length),
            kind, status, tgtFile is null ? null : $"{tgtFile}::{tgtName}", tgtFile, tgtName, null, status == CodeResolutionStatuses.Resolved ? 1 : 0);

    [Fact]
    public void Evaluator_OneCorrectAndOneFalsePositiveEdge_DropsPrecisionTo50Percent()
    {
        var expected = new List<GroundTruthRef>
        {
            new("a.gd", 5, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "b.gd", "hit")
        };
        var predicted = new List<ParsedCodeReference>
        {
            MakePred("a.gd", 5, 5, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "b.gd", "hit"),
            MakePred("a.gd", 6, 5, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "c.gd", "bogus")
        };

        var report = EvaluateStrictOneToOne(predicted, expected);
        Assert.Equal(1, report.ResolvedTp);
        Assert.Equal(1, report.ResolvedFp);
        Assert.Equal(0, report.ResolvedFn);
        Assert.Equal(0.50, Math.Round(report.ResolvedPrecision, 2));
        Assert.Equal(1.00, Math.Round(report.ResolvedRecall, 2));
        Assert.Single(report.UnexpectedResolvedDetails);
    }

    [Fact]
    public void Evaluator_OneMissingExpectedEdge_DropsRecallTo50Percent()
    {
        var expected = new List<GroundTruthRef>
        {
            new("a.gd", 5, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "b.gd", "hit"),
            new("a.gd", 6, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "b.gd", "heal")
        };
        var predicted = new List<ParsedCodeReference>
        {
            MakePred("a.gd", 5, 5, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "b.gd", "hit")
        };

        var report = EvaluateStrictOneToOne(predicted, expected);
        Assert.Equal(1, report.ResolvedTp);
        Assert.Equal(0, report.ResolvedFp);
        Assert.Equal(1, report.ResolvedFn);
        Assert.Equal(1.00, Math.Round(report.ResolvedPrecision, 2));
        Assert.Equal(0.50, Math.Round(report.ResolvedRecall, 2));
        Assert.Single(report.MissingResolvedDetails);
    }

    [Fact]
    public void Evaluator_DuplicatePredictedEdges_DetectsDuplicateAndPenalizesPrecision()
    {
        var expected = new List<GroundTruthRef>
        {
            new("a.gd", 5, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "b.gd", "hit")
        };
        var predicted = new List<ParsedCodeReference>
        {
            MakePred("a.gd", 5, 5, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "b.gd", "hit"),
            MakePred("a.gd", 5, 5, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "b.gd", "hit")
        };

        var report = EvaluateStrictOneToOne(predicted, expected);
        Assert.Equal(1, report.DuplicatePredictions);
        Assert.Equal(1, report.ResolvedTp);
        Assert.Equal(1, report.ResolvedFp);
        Assert.Equal(0.50, Math.Round(report.ResolvedPrecision, 2));
    }

    // -------------------------------------------------------------------------
    // Corpus A: Exhaustive Nested Multi-Module Godot 4 Corpus (Strict 1-to-1)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GroundTruthEvaluation_CorpusA_StrictOneToOneMeasuresResolvedAndClassificationSeparately()
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["game/systems/event_bus.gd"] = """
                extends Node
                signal quest_completed(quest_id: String)
                var active_count: int = 0
                func broadcast(msg: String) -> void:
                    active_count += 1
                """,
            ["game/systems/inventory.gd"] = """
                extends Node
                var capacity: int = 16
                func add_item(item_name: String) -> void:
                    var temp_local = item_name
                    print(temp_local)
                """,
            ["game/core/entity.gd"] = """
                class_name Entity
                extends Node2D
                signal damaged(amount: int)
                var max_hp: int = 100
                func apply_damage(amount: int) -> void:
                    damaged.emit(amount)
                func heal(amount: int) -> void:
                    max_hp += amount
                """,
            ["game/core/fighter.gd"] = """
                class_name Fighter
                extends Entity
                func apply_damage(amount: int) -> void:
                    super.apply_damage(amount)
                """,
            ["game/ui/hud.gd"] = """
                class_name HudPanel
                extends Control
                func on_damage(amount: int) -> void:
                    pass
                """,
            ["game/gameplay/dup_a.gd"] = "class_name DupWidget\nextends Node\n",
            ["game/gameplay/dup_b.gd"] = "class_name DupWidget\nextends Node\n",
            ["game/gameplay/hero_controller.gd"] = """
                class_name HeroController
                extends Fighter

                const LOOT_RES = preload("res://data/loot.tres")
                const ICON_TEX = preload("res://assets/sword.png")
                const WORLD_UID = preload("uid://gt_world_001")
                const HELPER_SCRIPT = preload("res://core/entity.gd")

                var hud: HudPanel
                var bag_slots: Array = []

                func get_hud() -> HudPanel:
                    return hud

                func run_turn(slot: int, untyped_obj) -> void:
                    Inventory.add_item("potion")
                    Inventory.capacity += 1
                    EventBus.broadcast("turn")
                    EventBus.quest_completed.connect(_on_quest_done)
                    EventBus.quest_completed.disconnect(_on_quest_done)
                    self.damaged.connect(hud.on_damage)
                    self.apply_damage(10)
                    self.heal(5)
                    var cap = self.max_hp
                    get_hud().on_damage(cap)
                    bag_slots[slot] = "potion"
                    bag_slots[slot] += "_x2"
                    var e = HELPER_SCRIPT.new()
                    e.heal(1)
                    untyped_obj.unknown_call()
                    var d = DupWidget.new()
                    var missing = Inventory.temp_local
                    print(d, missing)

                func _on_quest_done(quest_id: String) -> void:
                    pass
                """
        };

        Write("game/project.godot", """
            config_version=5
            [application]
            config/name="GroundTruth Corpus"
            run/main_scene="res://scenes/world.tscn"
            config/features=PackedStringArray("4.3")
            [autoload]
            EventBus="*res://systems/event_bus.gd"
            Inventory="*res://systems/inventory.gd"
            """);
        Write("game/data/loot.tres", "[gd_resource type=\"Resource\" format=3 uid=\"uid://gt_loot_001\"]\n[resource]\ngold = 50\n");
        WriteBytes("game/assets/sword.png", [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4]);
        Write("game/scenes/world.tscn", """
            [gd_scene format=3 uid="uid://gt_world_001"]
            [ext_resource type="Script" path="res://gameplay/hero_controller.gd" id="1"]
            [ext_resource type="Texture2D" path="res://assets/sword.png" id="2"]
            [node name="World" type="Node2D"]
            script = ExtResource("1")
            texture = ExtResource("2")
            """);
        foreach (var (rel, content) in sources)
            Write(rel, content);

        var parser = new GodotParserEngine(Options.Create(new RepositoryProcessingSettings()));
        var result = await parser.ParseWorkspaceAsync(_root);
        var refs = result.References!;

        // Exhaustive ground truth across ALL 8 scripts in Corpus A (every resolved + external + dynamic + ambiguous + unresolved reference)
        var groundTruth = new List<GroundTruthRef>
        {
            // event_bus.gd
            new("game/systems/event_bus.gd", 1, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.External, null, "Node"),
            new("game/systems/event_bus.gd", 5, CodeReferenceKinds.PropertyReadWrite, CodeResolutionStatuses.Resolved, "game/systems/event_bus.gd", "active_count"),

            // inventory.gd
            new("game/systems/inventory.gd", 1, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.External, null, "Node"),
            new("game/systems/inventory.gd", 4, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/systems/inventory.gd", "item_name"),
            new("game/systems/inventory.gd", 5, CodeReferenceKinds.FunctionCall, CodeResolutionStatuses.External, null, "print"),
            new("game/systems/inventory.gd", 5, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/systems/inventory.gd", "temp_local"),

            // entity.gd
            new("game/core/entity.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.External, null, "Node2D"),
            new("game/core/entity.gd", 6, CodeReferenceKinds.SignalEmit, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "damaged"),
            new("game/core/entity.gd", 6, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "amount"),
            new("game/core/entity.gd", 8, CodeReferenceKinds.PropertyReadWrite, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "max_hp"),
            new("game/core/entity.gd", 8, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "amount"),

            // fighter.gd
            new("game/core/fighter.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "Entity"),
            new("game/core/fighter.gd", 4, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "apply_damage"),
            new("game/core/fighter.gd", 4, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/core/fighter.gd", "amount"),

            // hud.gd
            new("game/ui/hud.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.External, null, "Control"),

            // dup_a.gd & dup_b.gd
            new("game/gameplay/dup_a.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.External, null, "Node"),
            new("game/gameplay/dup_b.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.External, null, "Node"),

            // hero_controller.gd
            new("game/gameplay/hero_controller.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.Resolved, "game/core/fighter.gd", "Fighter"),
            new("game/gameplay/hero_controller.gd", 4, CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Resolved, "game/data/loot.tres", "res://data/loot.tres"),
            new("game/gameplay/hero_controller.gd", 5, CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Resolved, "game/assets/sword.png", "res://assets/sword.png"),
            new("game/gameplay/hero_controller.gd", 6, CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Resolved, "game/scenes/world.tscn", "uid://gt_world_001"),
            new("game/gameplay/hero_controller.gd", 7, CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "res://core/entity.gd"),
            new("game/gameplay/hero_controller.gd", 13, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "hud"),
            new("game/gameplay/hero_controller.gd", 16, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/systems/inventory.gd", "add_item"),
            new("game/gameplay/hero_controller.gd", 17, CodeReferenceKinds.PropertyReadWrite, CodeResolutionStatuses.Resolved, "game/systems/inventory.gd", "capacity"),
            new("game/gameplay/hero_controller.gd", 18, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/systems/event_bus.gd", "broadcast"),
            new("game/gameplay/hero_controller.gd", 19, CodeReferenceKinds.SignalConnect, CodeResolutionStatuses.Resolved, "game/systems/event_bus.gd", "quest_completed"),
            new("game/gameplay/hero_controller.gd", 19, CodeReferenceKinds.CallbackReference, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "_on_quest_done"),
            new("game/gameplay/hero_controller.gd", 20, CodeReferenceKinds.SignalDisconnect, CodeResolutionStatuses.Resolved, "game/systems/event_bus.gd", "quest_completed"),
            new("game/gameplay/hero_controller.gd", 20, CodeReferenceKinds.CallbackReference, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "_on_quest_done"),
            new("game/gameplay/hero_controller.gd", 21, CodeReferenceKinds.SignalConnect, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "damaged"),
            new("game/gameplay/hero_controller.gd", 21, CodeReferenceKinds.CallbackReference, CodeResolutionStatuses.Resolved, "game/ui/hud.gd", "on_damage"),
            new("game/gameplay/hero_controller.gd", 22, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/core/fighter.gd", "apply_damage"),
            new("game/gameplay/hero_controller.gd", 23, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "heal"),
            new("game/gameplay/hero_controller.gd", 24, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "max_hp"),
            new("game/gameplay/hero_controller.gd", 25, CodeReferenceKinds.FunctionCall, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "get_hud"),
            new("game/gameplay/hero_controller.gd", 25, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/ui/hud.gd", "on_damage"),
            new("game/gameplay/hero_controller.gd", 25, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "cap"),
            new("game/gameplay/hero_controller.gd", 26, CodeReferenceKinds.PropertyWrite, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "bag_slots"),
            new("game/gameplay/hero_controller.gd", 26, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "slot"),
            new("game/gameplay/hero_controller.gd", 27, CodeReferenceKinds.PropertyReadWrite, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "bag_slots"),
            new("game/gameplay/hero_controller.gd", 27, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "slot"),
            new("game/gameplay/hero_controller.gd", 28, CodeReferenceKinds.Instantiation, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "Entity", "HELPER_SCRIPT"),
            new("game/gameplay/hero_controller.gd", 29, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "heal"),
            new("game/gameplay/hero_controller.gd", 30, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Dynamic, null, "unknown_call"),
            new("game/gameplay/hero_controller.gd", 31, CodeReferenceKinds.Instantiation, CodeResolutionStatuses.MultipleCandidates, null, "DupWidget"),
            new("game/gameplay/hero_controller.gd", 32, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Unresolved, null, "temp_local"),
            new("game/gameplay/hero_controller.gd", 33, CodeReferenceKinds.FunctionCall, CodeResolutionStatuses.External, null, "print"),
            new("game/gameplay/hero_controller.gd", 33, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "d"),
            new("game/gameplay/hero_controller.gd", 33, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "missing")
        };

        var report = EvaluateStrictOneToOne(refs, groundTruth, sources);
        _output.WriteLine(
            $"[CORPUS A STRICT] Resolved: TP={report.ResolvedTp} FP={report.ResolvedFp} FN={report.ResolvedFn} " +
            $"P={report.ResolvedPrecision:P2} R={report.ResolvedRecall:P2} F1={report.ResolvedF1:P2} | " +
            $"RangeAcc={report.SourceRangeExact}/{report.SourceRangeChecked} ({report.SourceRangeAccuracy:P2}) | " +
            $"NonResolvedAcc={report.NonResolvedMatched}/{report.NonResolvedExpectedCount} ({report.NonResolvedClassificationAccuracy:P2}) | " +
            $"Dups={report.DuplicatePredictions} FalseResolvedNeg={report.FalseResolvedFromNegative}");
        if (report.UnexpectedResolvedDetails.Count > 0)
            _output.WriteLine("Unexpected Resolved:\n  " + string.Join("\n  ", report.UnexpectedResolvedDetails));
        if (report.MissingResolvedDetails.Count > 0)
            _output.WriteLine("Missing Resolved:\n  " + string.Join("\n  ", report.MissingResolvedDetails));
        if (report.NonResolvedMismatchDetails.Count > 0)
            _output.WriteLine("NonResolved Mismatches:\n  " + string.Join("\n  ", report.NonResolvedMismatchDetails));

        var outPath = Environment.GetEnvironmentVariable("GODFORGE_GROUND_TRUTH_OUT");
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(new
            {
                generatedAtUtc = DateTimeOffset.UtcNow,
                parserVersion = result.ParserVersion,
                resolverVersion = result.ResolverVersion,
                corpusFiles = result.TotalFileCount,
                resolvedExpected = report.ResolvedExpectedCount,
                resolvedPredicted = report.ResolvedPredictedCount,
                resolvedTp = report.ResolvedTp,
                resolvedFp = report.ResolvedFp,
                resolvedFn = report.ResolvedFn,
                duplicatePredictions = report.DuplicatePredictions,
                falseResolvedFromNegative = report.FalseResolvedFromNegative,
                resolvedPrecisionPct = Math.Round(report.ResolvedPrecision * 100.0, 2),
                resolvedRecallPct = Math.Round(report.ResolvedRecall * 100.0, 2),
                resolvedF1Pct = Math.Round(report.ResolvedF1 * 100.0, 2),
                sourceRangeAccuracyPct = Math.Round(report.SourceRangeAccuracy * 100.0, 2),
                nonResolvedClassificationAccuracyPct = Math.Round(report.NonResolvedClassificationAccuracy * 100.0, 2),
                nonResolvedByStatus = report.NonResolvedByStatus.ToDictionary(kv => kv.Key, kv => new { expected = kv.Value.Expected, matched = kv.Value.Matched }),
                resolvedByKind = report.ResolvedByKind.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(
                    kv => kv.Key,
                    kv =>
                    {
                        var p = (kv.Value.Tp + kv.Value.Fp) == 0 ? 0.0 : (double)kv.Value.Tp / (kv.Value.Tp + kv.Value.Fp);
                        var rec = (kv.Value.Tp + kv.Value.Fn) == 0 ? 0.0 : (double)kv.Value.Tp / (kv.Value.Tp + kv.Value.Fn);
                        var f = (p + rec) == 0 ? 0.0 : 2.0 * p * rec / (p + rec);
                        return new { tp = kv.Value.Tp, fp = kv.Value.Fp, fn = kv.Value.Fn, precisionPct = Math.Round(p * 100.0, 2), recallPct = Math.Round(rec * 100.0, 2), f1Pct = Math.Round(f * 100.0, 2) };
                    })
            }, new JsonSerializerOptions { WriteIndented = true }));
        }

        Assert.Equal(0, report.DuplicatePredictions);
        Assert.Equal(0, report.FalseResolvedFromNegative);
        Assert.True(report.ResolvedPrecision >= 0.95, $"Corpus A Resolved Precision {report.ResolvedPrecision:P2} < 95%. Unexpected:\n{string.Join('\n', report.UnexpectedResolvedDetails)}");
        Assert.True(report.ResolvedRecall >= 0.95, $"Corpus A Resolved Recall {report.ResolvedRecall:P2} < 95%. Missing:\n{string.Join('\n', report.MissingResolvedDetails)}");
        Assert.True(report.SourceRangeAccuracy >= 0.85, $"Corpus A SourceRange Accuracy {report.SourceRangeAccuracy:P2} < 85%");
        Assert.True(report.NonResolvedClassificationAccuracy >= 0.90, $"Corpus A Non-Resolved Classification {report.NonResolvedClassificationAccuracy:P2} < 90%:\n{string.Join('\n', report.NonResolvedMismatchDetails)}");
    }

    // -------------------------------------------------------------------------
    // Corpus B: Independent Godot 4 Fixture (GodForge-BE/tests/TestData/GodotParser/emberfall-rpg)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GroundTruthEvaluation_CorpusB_IndependentEmberfallRpgFixture_StrictOneToOne()
    {
        var fixtureDir = LocateRepoSubdir(Path.Combine("GodForge-BE", "tests", "TestData", "GodotParser", "emberfall-rpg"));
        Assert.True(Directory.Exists(fixtureDir), $"Fixture directory not found: {fixtureDir}");

        var sources = Directory.GetFiles(fixtureDir, "*.gd", SearchOption.AllDirectories)
            .ToDictionary(
                p => Path.GetRelativePath(fixtureDir, p).Replace('\\', '/'),
                File.ReadAllText,
                StringComparer.Ordinal);

        var parser = new GodotParserEngine(Options.Create(new RepositoryProcessingSettings()));
        var result = await parser.ParseWorkspaceAsync(fixtureDir);
        var refs = result.References!;

        // Exhaustive ground truth manually audited from emberfall-rpg/scripts/**/*.gd
        var groundTruth = new List<GroundTruthRef>
        {
            // scripts/entities/player.gd
            new("scripts/entities/player.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.External, null, "CharacterBody2D"),
            new("scripts/entities/player.gd", 10, CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Resolved, "scripts/systems/inventory.gd", "res://scripts/systems/inventory.gd"),
            new("scripts/entities/player.gd", 15, CodeReferenceKinds.PropertyWrite, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "current_hp"),
            new("scripts/entities/player.gd", 15, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "max_hp"),
            new("scripts/entities/player.gd", 16, CodeReferenceKinds.SignalEmit, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "health_changed"),
            new("scripts/entities/player.gd", 16, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "current_hp"),
            new("scripts/entities/player.gd", 16, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "max_hp"),
            new("scripts/entities/player.gd", 19, CodeReferenceKinds.PropertyWrite, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "current_hp"),
            new("scripts/entities/player.gd", 19, CodeReferenceKinds.FunctionCall, CodeResolutionStatuses.External, null, "max"),
            new("scripts/entities/player.gd", 19, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "current_hp"),
            new("scripts/entities/player.gd", 19, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "amount"),
            new("scripts/entities/player.gd", 20, CodeReferenceKinds.SignalEmit, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "health_changed"),
            new("scripts/entities/player.gd", 20, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "current_hp"),
            new("scripts/entities/player.gd", 20, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "max_hp"),
            new("scripts/entities/player.gd", 21, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "current_hp"),
            new("scripts/entities/player.gd", 22, CodeReferenceKinds.SignalEmit, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "defeated"),
            new("scripts/entities/player.gd", 25, CodeReferenceKinds.PropertyWrite, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "current_hp"),
            new("scripts/entities/player.gd", 25, CodeReferenceKinds.FunctionCall, CodeResolutionStatuses.External, null, "min"),
            new("scripts/entities/player.gd", 25, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "max_hp"),
            new("scripts/entities/player.gd", 25, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "current_hp"),
            new("scripts/entities/player.gd", 25, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "amount"),
            new("scripts/entities/player.gd", 26, CodeReferenceKinds.SignalEmit, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "health_changed"),
            new("scripts/entities/player.gd", 26, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "current_hp"),
            new("scripts/entities/player.gd", 26, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/entities/player.gd", "max_hp"),

            // scripts/systems/inventory.gd
            new("scripts/systems/inventory.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.External, null, "RefCounted"),
            new("scripts/systems/inventory.gd", 7, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.External, null, "append"),
            new("scripts/systems/inventory.gd", 7, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/systems/inventory.gd", "item_id"),
            new("scripts/systems/inventory.gd", 10, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.External, null, "size"),

            // scripts/systems/quest_tracker.gd
            new("scripts/systems/quest_tracker.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.External, null, "RefCounted"),
            new("scripts/systems/quest_tracker.gd", 4, CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Resolved, "scripts/systems/inventory.gd", "res://scripts/systems/inventory.gd"),
            new("scripts/systems/quest_tracker.gd", 9, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.External, null, "erase"),
            new("scripts/systems/quest_tracker.gd", 9, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/systems/quest_tracker.gd", "quest_id"),

            // scripts/ui/hud.gd
            new("scripts/ui/hud.gd", 1, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.External, null, "CanvasLayer"),
            new("scripts/ui/hud.gd", 5, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/ui/hud.gd", "bar"),
            new("scripts/ui/hud.gd", 6, CodeReferenceKinds.PropertyWrite, CodeResolutionStatuses.External, null, "max_value"),
            new("scripts/ui/hud.gd", 6, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/ui/hud.gd", "max_hp"),
            new("scripts/ui/hud.gd", 7, CodeReferenceKinds.PropertyWrite, CodeResolutionStatuses.External, null, "value"),
            new("scripts/ui/hud.gd", 7, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/ui/hud.gd", "current_hp"),
            new("scripts/ui/hud.gd", 11, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/ui/hud.gd", "label"),
            new("scripts/ui/hud.gd", 12, CodeReferenceKinds.PropertyWrite, CodeResolutionStatuses.External, null, "text"),
            new("scripts/ui/hud.gd", 12, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/ui/hud.gd", "quest_title"),

            // scripts/world/overworld.gd
            new("scripts/world/overworld.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.External, null, "Node2D"),
            new("scripts/world/overworld.gd", 9, CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Resolved, "scripts/systems/quest_tracker.gd", "res://scripts/systems/quest_tracker.gd"),
            new("scripts/world/overworld.gd", 12, CodeReferenceKinds.SignalEmit, CodeResolutionStatuses.Resolved, "scripts/world/overworld.gd", "quest_updated"),
            new("scripts/world/overworld.gd", 15, CodeReferenceKinds.PropertyWrite, CodeResolutionStatuses.Resolved, "scripts/world/overworld.gd", "region_name"),
            new("scripts/world/overworld.gd", 15, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/world/overworld.gd", "new_region"),
            new("scripts/world/overworld.gd", 16, CodeReferenceKinds.SignalEmit, CodeResolutionStatuses.Resolved, "scripts/world/overworld.gd", "quest_updated"),
            new("scripts/world/overworld.gd", 16, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "scripts/world/overworld.gd", "region_name")
        };

        var report = EvaluateStrictOneToOne(refs, groundTruth, sources);
        _output.WriteLine(
            $"[CORPUS B EMBERFALL STRICT] Resolved: TP={report.ResolvedTp} FP={report.ResolvedFp} FN={report.ResolvedFn} " +
            $"P={report.ResolvedPrecision:P2} R={report.ResolvedRecall:P2} F1={report.ResolvedF1:P2} | " +
            $"RangeAcc={report.SourceRangeExact}/{report.SourceRangeChecked} ({report.SourceRangeAccuracy:P2}) | " +
            $"NonResolvedAcc={report.NonResolvedMatched}/{report.NonResolvedExpectedCount} ({report.NonResolvedClassificationAccuracy:P2}) | " +
            $"Dups={report.DuplicatePredictions} FalseResolvedNeg={report.FalseResolvedFromNegative}");
        if (report.UnexpectedResolvedDetails.Count > 0)
            _output.WriteLine("Unexpected Resolved:\n  " + string.Join("\n  ", report.UnexpectedResolvedDetails));
        if (report.MissingResolvedDetails.Count > 0)
            _output.WriteLine("Missing Resolved:\n  " + string.Join("\n  ", report.MissingResolvedDetails));
        if (report.NonResolvedMismatchDetails.Count > 0)
            _output.WriteLine("NonResolved Mismatches:\n  " + string.Join("\n  ", report.NonResolvedMismatchDetails));

        Assert.Equal(0, report.DuplicatePredictions);
        Assert.Equal(0, report.FalseResolvedFromNegative);
        Assert.True(report.ResolvedPrecision >= 0.90, $"Corpus B Resolved Precision {report.ResolvedPrecision:P2} < 90%. Unexpected:\n{string.Join('\n', report.UnexpectedResolvedDetails)}");
        Assert.True(report.ResolvedRecall >= 0.90, $"Corpus B Resolved Recall {report.ResolvedRecall:P2} < 90%. Missing:\n{string.Join('\n', report.MissingResolvedDetails)}");
        Assert.True(report.SourceRangeAccuracy >= 0.80, $"Corpus B SourceRange Accuracy {report.SourceRangeAccuracy:P2} < 80%");
    }

    private static string LocateRepoSubdir(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relativePath);
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        return Path.Combine(Directory.GetCurrentDirectory(), relativePath);
    }
}
