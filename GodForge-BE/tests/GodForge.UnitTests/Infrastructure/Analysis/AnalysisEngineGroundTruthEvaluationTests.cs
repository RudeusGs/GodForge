using System.Text.Json;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Analysis.Gdscript;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace GodForge.UnitTests.Infrastructure.Analysis;

/// <summary>
/// Scientific Ground-Truth Evaluation Suite (Precision, Recall, F1 per relation kind)
/// against a manually audited multi-module Godot 4 corpus containing positive, inherited,
/// autoload, signal/callback, chained, resource-load, UID, dynamic, ambiguous, and external cases.
/// </summary>
public sealed class AnalysisEngineGroundTruthEvaluationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"godforge-gt-{Guid.NewGuid():N}");

    public AnalysisEngineGroundTruthEvaluationTests() => Directory.CreateDirectory(_root);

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

    private sealed record ExpectedEdge(
        string SourceFile,
        int Line,
        string ReferenceKind,
        string ExpectedStatus,
        string? ExpectedTargetFile,
        string? ExpectedTargetContains = null);

    [Fact]
    public async Task GroundTruthEvaluation_MeasuresPrecisionRecallF1AcrossAllSupportedRelationKinds()
    {
        // Build a manually verified multi-module Godot 4 corpus (nested under `game/` to test canonical path identity too!)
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

        Write("game/systems/event_bus.gd", """
            extends Node
            signal quest_completed(quest_id: String)
            var active_count: int = 0
            func broadcast(msg: String) -> void:
                active_count += 1
            """);

        Write("game/systems/inventory.gd", """
            extends Node
            var capacity: int = 16
            func add_item(item_name: String) -> void:
                var temp_local = item_name
                print(temp_local)
            """);

        Write("game/core/entity.gd", """
            class_name Entity
            extends Node2D
            signal damaged(amount: int)
            var max_hp: int = 100
            func apply_damage(amount: int) -> void:
                damaged.emit(amount)
            func heal(amount: int) -> void:
                max_hp += amount
            """);

        Write("game/core/fighter.gd", """
            class_name Fighter
            extends Entity
            func apply_damage(amount: int) -> void:
                super.apply_damage(amount)
            """);

        Write("game/ui/hud.gd", """
            class_name HudPanel
            extends Control
            func on_damage(amount: int) -> void:
                pass
            """);

        Write("game/data/loot.tres", """
            [gd_resource type="Resource" format=3 uid="uid://gt_loot_001"]
            [resource]
            gold = 50
            """);

        WriteBytes("game/assets/sword.png", [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4]);

        Write("game/scenes/world.tscn", """
            [gd_scene format=3 uid="uid://gt_world_001"]
            [ext_resource type="Script" path="res://gameplay/hero_controller.gd" id="1"]
            [ext_resource type="Texture2D" path="res://assets/sword.png" id="2"]
            [node name="World" type="Node2D"]
            script = ExtResource("1")
            texture = ExtResource("2")
            """);

        Write("game/gameplay/dup_a.gd", "class_name DupWidget\nextends Node\n");
        Write("game/gameplay/dup_b.gd", "class_name DupWidget\nextends Node\n");

        Write("game/gameplay/hero_controller.gd", """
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
            """);

        var parser = new GodotParserEngine(Options.Create(new RepositoryProcessingSettings()));
        var result = await parser.ParseWorkspaceAsync(_root);
        var refs = result.References!;

        // Manually audited ground truth (24 verified expectations across every relation kind + negative/dynamic/ambiguous cases)
        var groundTruth = new List<ExpectedEdge>
        {
            // Inheritance & super
            new("game/core/fighter.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.Resolved, "game/core/entity.gd"),
            new("game/core/fighter.gd", 4, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "apply_damage"),
            new("game/gameplay/hero_controller.gd", 2, CodeReferenceKinds.Inheritance, CodeResolutionStatuses.Resolved, "game/core/fighter.gd"),

            // Resource loads (res:// .tres, .png, .gd, uid:// .tscn)
            new("game/gameplay/hero_controller.gd", 4, CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Resolved, "game/data/loot.tres"),
            new("game/gameplay/hero_controller.gd", 5, CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Resolved, "game/assets/sword.png"),
            new("game/gameplay/hero_controller.gd", 6, CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Resolved, "game/scenes/world.tscn"),
            new("game/gameplay/hero_controller.gd", 7, CodeReferenceKinds.ResourceLoad, CodeResolutionStatuses.Resolved, "game/core/entity.gd"),

            // Autoloads (MethodCall, PropertyReadWrite, SignalConnect, SignalDisconnect, CallbackReference)
            new("game/gameplay/hero_controller.gd", 16, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/systems/inventory.gd", "add_item"),
            new("game/gameplay/hero_controller.gd", 17, CodeReferenceKinds.PropertyReadWrite, CodeResolutionStatuses.Resolved, "game/systems/inventory.gd", "capacity"),
            new("game/gameplay/hero_controller.gd", 18, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/systems/event_bus.gd", "broadcast"),
            new("game/gameplay/hero_controller.gd", 19, CodeReferenceKinds.SignalConnect, CodeResolutionStatuses.Resolved, "game/systems/event_bus.gd", "quest_completed"),
            new("game/gameplay/hero_controller.gd", 19, CodeReferenceKinds.CallbackReference, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "_on_quest_done"),
            new("game/gameplay/hero_controller.gd", 20, CodeReferenceKinds.SignalDisconnect, CodeResolutionStatuses.Resolved, "game/systems/event_bus.gd", "quest_completed"),
            new("game/gameplay/hero_controller.gd", 20, CodeReferenceKinds.CallbackReference, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "_on_quest_done"),

            // Inherited signal + external callback target + self/inherited method/property
            new("game/gameplay/hero_controller.gd", 21, CodeReferenceKinds.SignalConnect, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "damaged"),
            new("game/gameplay/hero_controller.gd", 21, CodeReferenceKinds.CallbackReference, CodeResolutionStatuses.Resolved, "game/ui/hud.gd", "on_damage"),
            new("game/gameplay/hero_controller.gd", 22, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/core/fighter.gd", "apply_damage"),
            new("game/gameplay/hero_controller.gd", 23, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "heal"),
            new("game/gameplay/hero_controller.gd", 24, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "max_hp"),

            // Return-type chain, indexed write & read-write, preload alias instantiation + call
            new("game/gameplay/hero_controller.gd", 25, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/ui/hud.gd", "on_damage"),
            new("game/gameplay/hero_controller.gd", 26, CodeReferenceKinds.PropertyWrite, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "bag_slots"),
            new("game/gameplay/hero_controller.gd", 27, CodeReferenceKinds.PropertyReadWrite, CodeResolutionStatuses.Resolved, "game/gameplay/hero_controller.gd", "bag_slots"),
            new("game/gameplay/hero_controller.gd", 28, CodeReferenceKinds.Instantiation, CodeResolutionStatuses.Resolved, "game/core/entity.gd"),
            new("game/gameplay/hero_controller.gd", 29, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "heal"),

            // Negative / Non-resolved truth cases (must NEVER be falsely Resolved!)
            new("game/gameplay/hero_controller.gd", 30, CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Dynamic, null, "unknown_call"),
            new("game/gameplay/hero_controller.gd", 31, CodeReferenceKinds.Instantiation, CodeResolutionStatuses.MultipleCandidates, null, "DupWidget"),
            new("game/gameplay/hero_controller.gd", 32, CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Unresolved, "game/systems/inventory.gd", "temp_local"),

            // SignalEmit & PropertyReadWrite in core/systems
            new("game/core/entity.gd", 6, CodeReferenceKinds.SignalEmit, CodeResolutionStatuses.Resolved, "game/core/entity.gd", "damaged"),
            new("game/systems/event_bus.gd", 5, CodeReferenceKinds.PropertyReadWrite, CodeResolutionStatuses.Resolved, "game/systems/event_bus.gd", "active_count")
        };

        var tp = 0;
        var fp = 0;
        var fn = 0;
        var falseResolvedEdges = 0;
        var byKind = new Dictionary<string, (int Tp, int Fp, int Fn)>(StringComparer.Ordinal);

        foreach (var exp in groundTruth)
        {
            var matched = refs.Where(r =>
                r.SourceFilePath == exp.SourceFile &&
                r.Range.StartLine == exp.Line &&
                r.ReferenceKind == exp.ReferenceKind &&
                (exp.ExpectedTargetContains is null || (r.TargetName?.Contains(exp.ExpectedTargetContains, StringComparison.Ordinal) == true)))
                .ToList();

            var stats = byKind.GetValueOrDefault(exp.ReferenceKind);
            if (exp.ExpectedStatus == CodeResolutionStatuses.Resolved)
            {
                var exactHit = matched.Any(r =>
                    r.ResolutionStatus == CodeResolutionStatuses.Resolved &&
                    r.TargetFilePath == exp.ExpectedTargetFile);
                if (exactHit)
                {
                    tp++;
                    stats.Tp++;
                }
                else
                {
                    fn++;
                    stats.Fn++;
                    if (matched.Any(r => r.ResolutionStatus == CodeResolutionStatuses.Resolved))
                    {
                        fp++;
                        falseResolvedEdges++;
                        stats.Fp++;
                    }
                }
            }
            else
            {
                // Negative ground truth: MUST match expected non-resolved status and MUST NOT be falsely Resolved!
                var falselyResolved = matched.Any(r => r.ResolutionStatus == CodeResolutionStatuses.Resolved);
                var statusExact = matched.Any(r => r.ResolutionStatus == exp.ExpectedStatus);
                if (falselyResolved)
                {
                    fp++;
                    falseResolvedEdges++;
                    stats.Fp++;
                }
                else if (statusExact)
                {
                    tp++;
                    stats.Tp++;
                }
                else
                {
                    fn++;
                    stats.Fn++;
                }
            }
            byKind[exp.ReferenceKind] = stats;
        }

        var precision = (tp + fp) == 0 ? 0.0 : (double)tp / (tp + fp);
        var recall = (tp + fn) == 0 ? 0.0 : (double)tp / (tp + fn);
        var f1 = (precision + recall) == 0 ? 0.0 : 2.0 * precision * recall / (precision + recall);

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
                groundTruthExpectations = groundTruth.Count,
                tp,
                fp,
                fn,
                falseResolvedEdges,
                precisionPct = Math.Round(precision * 100.0, 2),
                recallPct = Math.Round(recall * 100.0, 2),
                f1Pct = Math.Round(f1 * 100.0, 2),
                statusBreakdown = refs.GroupBy(r => r.ResolutionStatus).ToDictionary(g => g.Key, g => g.Count()),
                byRelationKind = byKind.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(
                    kv => kv.Key,
                    kv =>
                    {
                        var p = (kv.Value.Tp + kv.Value.Fp) == 0 ? 0.0 : (double)kv.Value.Tp / (kv.Value.Tp + kv.Value.Fp);
                        var rec = (kv.Value.Tp + kv.Value.Fn) == 0 ? 0.0 : (double)kv.Value.Tp / (kv.Value.Tp + kv.Value.Fn);
                        var f = (p + rec) == 0 ? 0.0 : 2.0 * p * rec / (p + rec);
                        return new
                        {
                            tp = kv.Value.Tp,
                            fp = kv.Value.Fp,
                            fn = kv.Value.Fn,
                            precisionPct = Math.Round(p * 100.0, 2),
                            recallPct = Math.Round(rec * 100.0, 2),
                            f1Pct = Math.Round(f * 100.0, 2)
                        };
                    })
            }, new JsonSerializerOptions { WriteIndented = true }));
        }

        Assert.Equal(0, falseResolvedEdges);
        Assert.True(precision >= 0.98, $"Expected Precision >= 98%, got {precision:P2} (TP={tp}, FP={fp}, FN={fn})");
        Assert.True(recall >= 0.95, $"Expected Recall >= 95%, got {recall:P2} (TP={tp}, FP={fp}, FN={fn})");
    }
}
