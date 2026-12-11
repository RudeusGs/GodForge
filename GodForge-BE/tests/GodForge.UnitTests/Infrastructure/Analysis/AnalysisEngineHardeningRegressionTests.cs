using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Analysis.Gdscript;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;
using Moq;

namespace GodForge.UnitTests.Infrastructure.Analysis;

public sealed class AnalysisEngineHardeningRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"godforge-hardening-{Guid.NewGuid():N}");

    public AnalysisEngineHardeningRegressionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private void Write(string relativePath, string content)
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private void WriteBytes(string relativePath, byte[] bytes)
    {
        var full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    private static GodotParserEngine CreateParser(RepositoryProcessingSettings? settings = null)
        => new(Options.Create(settings ?? new RepositoryProcessingSettings()));

    // -----------------------------------------------------------------------
    // 1. P1 — Autoload Resolution & Section-Aware Manifest Parsing
    // -----------------------------------------------------------------------

    [Fact]
    public async Task P1_Autoload_ResolvesCallsPropertiesSignals_IgnoresOtherSections_AndBlocksLocalLeakage()
    {
        Write("project.godot", """
            config_version=5

            [application]
            config/name="Autoload Test"
            run/main_scene="res://scenes/main.tscn"
            FakeEntry="*res://systems/inventory.gd"

            [autoload]
            ; comment line
            Inventory="*res://systems/inventory.gd"
            GameManager="*res://systems/game_manager.gd"
            HudAutoload="*res://scenes/hud_autoload.tscn"
            MissingAutoload="*res://systems/does_not_exist.gd"
            """);

        Write("scenes/main.tscn", """
            [gd_scene format=3]
            [node name="Main" type="Node"]
            """);

        Write("scenes/hud_autoload.tscn", """
            [gd_scene format=3]
            [ext_resource type="Script" path="res://systems/hud_autoload.gd" id="1"]
            [node name="HudRoot" type="CanvasLayer"]
            script = ExtResource("1")
            """);

        Write("systems/hud_autoload.gd", """
            extends CanvasLayer
            func show_banner(msg: String) -> void:
                pass
            """);

        Write("systems/inventory.gd", """
            extends Node
            var capacity: int = 20

            func add_item(item_param: String) -> void:
                var local_secret = item_param
                print(local_secret)
            """);

        Write("systems/game_manager.gd", """
            extends Node
            signal game_started

            func save_game() -> void:
                pass
            """);

        Write("scripts/player.gd", """
            extends Node

            func _ready() -> void:
                var item = "sword"
                Inventory.add_item(item)
                Inventory.capacity += 1
                GameManager.save_game()
                GameManager.game_started.connect(_on_game_started)
                HudAutoload.show_banner("ready")
                var leaked = Inventory.local_secret
                var param_leak = Inventory.item_param
                print(leaked, param_leak)

            func shadowed_test() -> void:
                var Inventory = null
                Inventory.add_item("x")

            func _on_game_started() -> void:
                pass
            """);

        var result = await CreateParser().ParseWorkspaceAsync(_root);

        Assert.Contains("Inventory", result.AutoloadNames!);
        Assert.Contains("GameManager", result.AutoloadNames!);
        Assert.DoesNotContain("FakeEntry", result.AutoloadNames!);

        var refs = result.References!;

        // 1. Inventory.add_item(item) -> Resolved to systems/inventory.gd MethodCall
        var addCall = refs.Single(r =>
            r.SourceFilePath == "scripts/player.gd" &&
            r.Range.StartLine == 5 &&
            r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, addCall.ResolutionStatus);
        Assert.Equal("systems/inventory.gd", addCall.TargetFilePath);
        Assert.Equal(1, addCall.CandidateCount);

        // 2. Inventory.capacity += 1 -> Resolved PropertyReadWrite
        var capMut = refs.Single(r =>
            r.SourceFilePath == "scripts/player.gd" &&
            r.Range.StartLine == 6 &&
            r.ReferenceKind == CodeReferenceKinds.PropertyReadWrite);
        Assert.Equal(CodeResolutionStatuses.Resolved, capMut.ResolutionStatus);
        Assert.Equal("systems/inventory.gd", capMut.TargetFilePath);

        // 3. GameManager.save_game() -> Resolved MethodCall
        var saveCall = refs.Single(r =>
            r.SourceFilePath == "scripts/player.gd" &&
            r.Range.StartLine == 7 &&
            r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, saveCall.ResolutionStatus);
        Assert.Equal("systems/game_manager.gd", saveCall.TargetFilePath);

        // 4. GameManager.game_started.connect(_on_game_started) -> Signal resolved on GameManager, Callback resolved on player.gd
        var sigConnect = refs.Single(r =>
            r.SourceFilePath == "scripts/player.gd" &&
            r.Range.StartLine == 8 &&
            r.ReferenceKind == CodeReferenceKinds.SignalConnect);
        Assert.Equal(CodeResolutionStatuses.Resolved, sigConnect.ResolutionStatus);
        Assert.Equal("systems/game_manager.gd", sigConnect.TargetFilePath);

        var cbRef = refs.Single(r =>
            r.SourceFilePath == "scripts/player.gd" &&
            r.Range.StartLine == 8 &&
            r.ReferenceKind == CodeReferenceKinds.CallbackReference);
        Assert.Equal(CodeResolutionStatuses.Resolved, cbRef.ResolutionStatus);
        Assert.Equal("scripts/player.gd", cbRef.TargetFilePath);

        // 5. Scene autoload -> resolved via root script attachment
        var hudCall = refs.Single(r =>
            r.SourceFilePath == "scripts/player.gd" &&
            r.Range.StartLine == 9 &&
            r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, hudCall.ResolutionStatus);
        Assert.Equal("systems/hud_autoload.gd", hudCall.TargetFilePath);

        // 6. Local variable & parameter of target autoload script MUST NOT leak as public members
        var localLeak = refs.Single(r =>
            r.SourceFilePath == "scripts/player.gd" &&
            r.Range.StartLine == 10 &&
            r.TargetName == "local_secret");
        Assert.Equal(CodeResolutionStatuses.Unresolved, localLeak.ResolutionStatus);
        Assert.Equal(0, localLeak.CandidateCount);

        var paramLeak = refs.Single(r =>
            r.SourceFilePath == "scripts/player.gd" &&
            r.Range.StartLine == 11 &&
            r.TargetName == "item_param");
        Assert.Equal(CodeResolutionStatuses.Unresolved, paramLeak.ResolutionStatus);
        Assert.Equal(0, paramLeak.CandidateCount);

        // 7. Shadowed singleton stays Dynamic
        var shadowedCall = refs.Single(r =>
            r.SourceFilePath == "scripts/player.gd" &&
            r.Range.StartLine == 16 &&
            r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Dynamic, shadowedCall.ResolutionStatus);
    }

    // -----------------------------------------------------------------------
    // 2. P1 — Inheritance Graph (multi-level, extends path, override, self, super, cycles)
    // -----------------------------------------------------------------------

    [Fact]
    public void P1_Inheritance_ResolvesMultiLevelOverrideSelfSuperPathAndDetectsCycles()
    {
        var files = new Dictionary<string, string>
        {
            ["scripts/entity.gd"] = """
                class_name Entity
                extends Node

                signal damaged(amount: int)
                var max_hp: int = 100

                func take_damage(amount: int) -> void:
                    damaged.emit(amount)

                func base_only() -> void:
                    pass
                """,
            ["scripts/character.gd"] = """
                class_name GameCharacter
                extends Entity

                func take_damage(amount: int) -> void:
                    super.take_damage(amount)
                """,
            ["scripts/hero.gd"] = """
                class_name Hero
                extends GameCharacter

                func fight() -> void:
                    self.take_damage(10)
                    self.base_only()
                    var hp = self.max_hp
                    self.damaged.emit(5)
                    print(hp)
                """,
            ["scripts/path_child.gd"] = """
                extends "res://scripts/entity.gd"

                func test_path_base() -> void:
                    base_only()
                """,
            ["scripts/caller.gd"] = """
                extends Node

                func hit(h: Hero) -> void:
                    h.take_damage(15)
                    h.base_only()
                """,
            ["scripts/cycle_a.gd"] = """
                class_name CycleA
                extends CycleB
                """,
            ["scripts/cycle_b.gd"] = """
                class_name CycleB
                extends CycleA
                """
        };

        var result = new GdscriptCodeIntelligencePipeline().Analyze(files, null, null, null);

        // 1. h.take_damage(15) -> nearest override is GameCharacter.take_damage (NOT MultipleCandidates with Entity.take_damage!)
        var callOverride = result.References.Single(r =>
            r.SourceFilePath == "scripts/caller.gd" && r.Range.StartLine == 4 && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, callOverride.ResolutionStatus);
        Assert.Equal("scripts/character.gd", callOverride.TargetFilePath);
        Assert.Equal(1, callOverride.CandidateCount);

        // 2. h.base_only() -> inherited 2 levels up from Entity
        var callBase = result.References.Single(r =>
            r.SourceFilePath == "scripts/caller.gd" && r.Range.StartLine == 5 && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, callBase.ResolutionStatus);
        Assert.Equal("scripts/entity.gd", callBase.TargetFilePath);

        // 3. super.take_damage(amount) in GameCharacter -> resolves to Entity.take_damage!
        var superCall = result.References.Single(r =>
            r.SourceFilePath == "scripts/character.gd" && r.Range.StartLine == 5 && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, superCall.ResolutionStatus);
        Assert.Equal("scripts/entity.gd", superCall.TargetFilePath);

        // 4. self.take_damage, self.base_only, self.max_hp, self.damaged.emit in Hero
        var selfOverride = result.References.Single(r =>
            r.SourceFilePath == "scripts/hero.gd" && r.Range.StartLine == 5 && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, selfOverride.ResolutionStatus);
        Assert.Equal("scripts/character.gd", selfOverride.TargetFilePath);

        var selfBase = result.References.Single(r =>
            r.SourceFilePath == "scripts/hero.gd" && r.Range.StartLine == 6 && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, selfBase.ResolutionStatus);
        Assert.Equal("scripts/entity.gd", selfBase.TargetFilePath);

        var selfProp = result.References.Single(r =>
            r.SourceFilePath == "scripts/hero.gd" && r.Range.StartLine == 7 && r.ReferenceKind == CodeReferenceKinds.PropertyRead);
        Assert.Equal(CodeResolutionStatuses.Resolved, selfProp.ResolutionStatus);
        Assert.Equal("scripts/entity.gd", selfProp.TargetFilePath);

        var selfSig = result.References.Single(r =>
            r.SourceFilePath == "scripts/hero.gd" && r.Range.StartLine == 8 && r.ReferenceKind == CodeReferenceKinds.SignalEmit);
        Assert.Equal(CodeResolutionStatuses.Resolved, selfSig.ResolutionStatus);
        Assert.Equal("scripts/entity.gd", selfSig.TargetFilePath);

        // 5. extends "res://scripts/entity.gd" on unnamed script resolves both Inheritance and inherited call!
        var pathInherit = result.References.Single(r =>
            r.SourceFilePath == "scripts/path_child.gd" && r.ReferenceKind == CodeReferenceKinds.Inheritance);
        Assert.Equal(CodeResolutionStatuses.Resolved, pathInherit.ResolutionStatus);
        Assert.Equal("scripts/entity.gd", pathInherit.TargetFilePath);

        var inheritedCall = result.References.Single(r =>
            r.SourceFilePath == "scripts/path_child.gd" && r.Range.StartLine == 4 && r.ReferenceKind == CodeReferenceKinds.FunctionCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, inheritedCall.ResolutionStatus);
        Assert.Equal("scripts/entity.gd", inheritedCall.TargetFilePath);

        // 6. Cyclic inheritance must emit a warning and terminate cleanly
        Assert.Contains(result.Warnings, w => w.Contains("CycleA", StringComparison.Ordinal) || w.Contains("cycle", StringComparison.OrdinalIgnoreCase));
    }

    // -----------------------------------------------------------------------
    // 3. P1 — Parameterless Signal Boundary & Signal/Callback Semantics
    // -----------------------------------------------------------------------

    [Fact]
    public void P1_ParameterlessSignal_DoesNotSwallowFollowingCode_AndDistinguishesDisconnectAndCallbacks()
    {
        var files = new Dictionary<string, string>
        {
            ["scripts/player.gd"] = """
                class_name Player
                extends Node

                signal player_died
                signal health_changed(value: int)

                var health: int = 100

                func take_damage(amount: int) -> void:
                    health -= amount
                    if health <= 0:
                        player_died.emit()
                """,
            ["scripts/hud.gd"] = """
                class_name Hud
                extends Control

                func update_health(value: int) -> void:
                    pass
                """,
            ["scripts/controller.gd"] = """
                extends Node

                func bind(player: Player, hud: Hud) -> void:
                    player.health_changed.connect(hud.update_health)
                    player.health_changed.disconnect(hud.update_health)
                """
        };

        var result = new GdscriptCodeIntelligencePipeline().Analyze(files, null, null, null);

        // Parameterless `signal player_died` MUST NOT eat `health -= amount` or `player_died.emit()`!
        var healthMut = result.References.Single(r =>
            r.SourceFilePath == "scripts/player.gd" && r.Range.StartLine == 10 && r.ReferenceKind == CodeReferenceKinds.PropertyReadWrite);
        Assert.Equal(CodeResolutionStatuses.Resolved, healthMut.ResolutionStatus);

        var diedEmit = result.References.Single(r =>
            r.SourceFilePath == "scripts/player.gd" && r.Range.StartLine == 12 && r.ReferenceKind == CodeReferenceKinds.SignalEmit);
        Assert.Equal(CodeResolutionStatuses.Resolved, diedEmit.ResolutionStatus);

        // Signal connect vs disconnect & callback target
        var connectRef = result.References.Single(r =>
            r.SourceFilePath == "scripts/controller.gd" && r.Range.StartLine == 4 && r.ReferenceKind == CodeReferenceKinds.SignalConnect);
        Assert.Equal(CodeResolutionStatuses.Resolved, connectRef.ResolutionStatus);
        Assert.Equal("scripts/player.gd", connectRef.TargetFilePath);

        var cbConnect = result.References.Single(r =>
            r.SourceFilePath == "scripts/controller.gd" && r.Range.StartLine == 4 && r.ReferenceKind == CodeReferenceKinds.CallbackReference);
        Assert.Equal(CodeResolutionStatuses.Resolved, cbConnect.ResolutionStatus);
        Assert.Equal("scripts/hud.gd", cbConnect.TargetFilePath);

        // Disconnect MUST NOT be reported as SignalConnect!
        Assert.DoesNotContain(result.References, r =>
            r.SourceFilePath == "scripts/controller.gd" && r.Range.StartLine == 5 && r.ReferenceKind == CodeReferenceKinds.SignalConnect);
        var disconnectRef = result.References.Single(r =>
            r.SourceFilePath == "scripts/controller.gd" && r.Range.StartLine == 5 && r.ReferenceKind == CodeReferenceKinds.SignalDisconnect);
        Assert.Equal(CodeResolutionStatuses.Resolved, disconnectRef.ResolutionStatus);
        Assert.Equal("scripts/player.gd", disconnectRef.TargetFilePath);
    }

    // -----------------------------------------------------------------------
    // 4. P1 — Expression-Aware Chains, Read/Write/Index, Type Inference & Reassignment
    // -----------------------------------------------------------------------

    [Fact]
    public void P1_ExpressionChains_TypeInference_AndReassignmentInvalidation()
    {
        var files = new Dictionary<string, string>
        {
            ["scripts/stats.gd"] = """
                class_name Stats
                var health: int = 100
                """,
            ["scripts/inventory.gd"] = """
                class_name Inventory
                var capacity: int = 10
                func add_item(item: String) -> void:
                    pass
                """,
            ["scripts/enemy.gd"] = """
                extends Node
                func attack() -> void:
                    pass
                """,
            ["scripts/player.gd"] = """
                class_name Player
                var stats: Stats
                var inventory: Inventory
                var items: Array = []

                func get_inventory() -> Inventory:
                    return inventory

                func run(index: int, value: String) -> void:
                    self.inventory.add_item(value)
                    var h = self.stats.health
                    self.inventory.capacity += 1
                    get_inventory().add_item(value)
                    items[index] = value
                    items[index] += value
                    var p = create_unknown()
                    p.attack()
                    var e = EnemyScript.new()
                    e.attack()
                    e = create_unknown()
                    e.attack()

                const EnemyScript = preload("res://scripts/enemy.gd")

                func create_unknown():
                    return null
                """
        };

        var result = new GdscriptCodeIntelligencePipeline().Analyze(files, null, null, null);
        var pRefs = result.References.Where(r => r.SourceFilePath == "scripts/player.gd").ToList();

        // self.inventory.add_item(value)
        var chainCall = pRefs.Single(r => r.Range.StartLine == 10 && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, chainCall.ResolutionStatus);
        Assert.Equal("scripts/inventory.gd", chainCall.TargetFilePath);

        // self.stats.health
        var chainProp = pRefs.Single(r => r.Range.StartLine == 11 && r.ReferenceKind == CodeReferenceKinds.PropertyRead && r.TargetFilePath == "scripts/stats.gd");
        Assert.Equal(CodeResolutionStatuses.Resolved, chainProp.ResolutionStatus);

        // self.inventory.capacity += 1
        var chainWrite = pRefs.Single(r => r.Range.StartLine == 12 && r.ReferenceKind == CodeReferenceKinds.PropertyReadWrite);
        Assert.Equal(CodeResolutionStatuses.Resolved, chainWrite.ResolutionStatus);
        Assert.Equal("scripts/inventory.gd", chainWrite.TargetFilePath);

        // get_inventory().add_item(value) via declared return type `-> Inventory`
        var returnChainCall = pRefs.Single(r => r.Range.StartLine == 13 && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, returnChainCall.ResolutionStatus);
        Assert.Equal("scripts/inventory.gd", returnChainCall.TargetFilePath);

        // items[index] = value -> items is PropertyWrite, items[index] += value -> items is PropertyReadWrite
        var idxWrite = pRefs.Single(r => r.Range.StartLine == 14 && r.TargetName == "Player.items");
        Assert.Equal(CodeReferenceKinds.PropertyWrite, idxWrite.ReferenceKind);

        var idxReadWrite = pRefs.Single(r => r.Range.StartLine == 15 && r.TargetName == "Player.items");
        Assert.Equal(CodeReferenceKinds.PropertyReadWrite, idxReadWrite.ReferenceKind);

        // var p = create_unknown() MUST NOT infer type "create_unknown" -> p.attack() is Dynamic!
        var unknownCall = pRefs.Single(r => r.Range.StartLine == 17 && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Dynamic, unknownCall.ResolutionStatus);

        // const EnemyScript = preload("res://scripts/enemy.gd"); var e = EnemyScript.new(); e.attack() -> Resolved!
        var preloadCall = pRefs.Single(r => r.Range.StartLine == 19 && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, preloadCall.ResolutionStatus);
        Assert.Equal("scripts/enemy.gd", preloadCall.TargetFilePath);

        // After `e = create_unknown()`, `e.attack()` MUST become Dynamic (inferred type invalidated)!
        var reassignedCall = pRefs.Single(r => r.Range.StartLine == 21 && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Dynamic, reassignedCall.ResolutionStatus);
    }

    // -----------------------------------------------------------------------
    // 5. P1 — Canonical Resource Target Index, UID Resolution & Comment Safety
    // -----------------------------------------------------------------------

    [Fact]
    public async Task P1_ResourceTargetIndex_ResolvesNonScriptResourcesUids_AndIgnoresComments()
    {
        Write("project.godot", """
            config_version=5
            [application]
            config/name="Resources"
            run/main_scene="res://scenes/bullet.tscn"
            """);
        Write("scenes/bullet.tscn", """
            [gd_scene format=3 uid="uid://bullet_uid_001"]
            [node name="Bullet" type="Area2D"]
            """);
        WriteBytes("assets/icon.png", [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4]);
        Write("data/player_stats.tres", """
            [gd_resource type="Resource" format=3 uid="uid://stats_uid_002"]
            [resource]
            max_hp = 100
            """);
        Write("scripts/loader.gd", """
            extends Node
            # preload("res://scripts/fake_in_comment.gd")
            const BULLET = preload("res://scenes/bullet.tscn")
            const ICON = preload("res://assets/icon.png")
            const BULLET_BY_UID = preload("uid://bullet_uid_001")
            const FAKE_TEXT = "preload(\"res://scripts/fake_in_string.gd\")"

            func load_stats():
                return load("res://data/player_stats.tres")
            """);

        var result = await CreateParser().ParseWorkspaceAsync(_root);

        var loads = result.References!.Where(r => r.ReferenceKind == CodeReferenceKinds.ResourceLoad).ToList();
        Assert.Contains(loads, r => r.ResolutionStatus == CodeResolutionStatuses.Resolved && r.TargetFilePath == "scenes/bullet.tscn" && r.TargetName == "res://scenes/bullet.tscn");
        Assert.Contains(loads, r => r.ResolutionStatus == CodeResolutionStatuses.Resolved && r.TargetFilePath == "assets/icon.png");
        Assert.Contains(loads, r => r.ResolutionStatus == CodeResolutionStatuses.Resolved && r.TargetFilePath == "data/player_stats.tres");
        Assert.Contains(loads, r => r.ResolutionStatus == CodeResolutionStatuses.Resolved && r.TargetFilePath == "scenes/bullet.tscn" && r.TargetName == "uid://bullet_uid_001");

        // Comments & ordinary strings MUST NEVER create dependencies or missing-resource diagnostics!
        Assert.DoesNotContain(result.Dependencies, d => d.TargetPath.Contains("fake_in_comment", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Dependencies, d => d.TargetPath.Contains("fake_in_string", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "GODOT_RESOURCE_MISSING");
    }

    // -----------------------------------------------------------------------
    // 6. P1 — Multi-Project Namespace Isolation, Root Depth & Filename Dots
    // -----------------------------------------------------------------------

    [Fact]
    public async Task P1_MultiProjectIsolation_DepthBySegment_AndDoubleDotFilenameAllowed()
    {
        // Root project at depth 0 MUST win over nested project at depth 1 (not tie at depth 0!)
        Write("project.godot", "config_version=5\n[application]\nconfig/name=\"RootGame\"\n");
        Write("scripts/player.gd", "class_name Player\nfunc root_fn(): pass\n");
        Write("scripts/v1..v2.gd", "extends Node\nconst P = preload(\"res://scripts/player.gd\")\n");
        Write("subgame/project.godot", "config_version=5\n[application]\nconfig/name=\"SubGame\"\n");
        Write("subgame/scripts/player.gd", "class_name Player\nfunc sub_fn(): pass\n");

        var discovery = GodotProjectRootDiscovery.Discover(_root);
        Assert.Equal("", discovery.ProjectRootPath);
        Assert.False(discovery.IsAmbiguous); // Root (depth 0) is strictly shallower than subgame (depth 1)!

        var parsed = await CreateParser().ParseWorkspaceAsync(_root);
        // Subgame's `class_name Player` MUST NOT leak into RootGame's symbol table and cause duplicate class_name!
        var playerClasses = parsed.Symbols!.Where(s => s.Kind == CodeSymbolKinds.Class && s.Name == "Player").ToList();
        Assert.Single(playerClasses);
        Assert.Equal("scripts/player.gd", playerClasses[0].FilePath);

        // Filename containing `..` inside a segment (`v1..v2.gd`) is NOT path traversal!
        Assert.Contains(parsed.Scripts, s => s.FilePath == "scripts/v1..v2.gd");
        Assert.DoesNotContain(parsed.Diagnostics, d => d.Code == "GODOT_RESOURCE_PATH_INVALID");
    }

    // -----------------------------------------------------------------------
    // 7. P1 — Incremental Correctness: Nested Project, Quota Bypass, Manifest Invalidation
    // -----------------------------------------------------------------------

    [Fact]
    public async Task P1_Incremental_NestedProjectReverseDeps_QuotaEnforcement_AndProtectedManifestInvalidation()
    {
        Write("game/project.godot", "config_version=5\n[application]\nconfig/name=\"NestedInc\"\nrun/main_scene=\"res://scenes/main.tscn\"\n");
        Write("game/scenes/main.tscn", """
            [gd_scene format=3]
            [ext_resource type="Script" path="res://scripts/a.gd" id="1"]
            [node name="Main" type="Node"]
            script = ExtResource("1")
            """);
        Write("game/scripts/a.gd", "extends Node\nconst B = preload(\"res://scripts/missing_b.gd\")\n");

        var parser = CreateParser();
        var baseline = await parser.ParseWorkspaceAsync(_root);
        Assert.Contains(baseline.Diagnostics, d => d.Code == "GODOT_RESOURCE_MISSING");

        // Add missing file inside nested project -> incremental MUST invalidate game/scripts/a.gd and clear missing diagnostic!
        Write("game/scripts/missing_b.gd", "extends RefCounted\n");
        var inc = await parser.ParseIncrementalAsync(
            _root,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "game/scripts/missing_b.gd" },
            baseline);
        var full = await parser.ParseWorkspaceAsync(_root);
        Assert.DoesNotContain(inc.Result.Diagnostics, d => d.Code == "GODOT_RESOURCE_MISSING");
        Assert.Equal(JsonSerializer.Serialize(full), JsonSerializer.Serialize(inc.Result));

        // Quota exceeded MUST NOT bypass into incremental mode even when project.godot exists!
        var tinyParser = CreateParser(new RepositoryProcessingSettings { MaxRepositoryBytes = 10 });
        var quotaInc = await tinyParser.ParseIncrementalAsync(
            _root,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "game/scripts/missing_b.gd" },
            inc.Result);
        Assert.Equal("full", quotaInc.ExecutionMode);
        Assert.Contains(quotaInc.Result.Diagnostics, d => d.Code == "REPOSITORY_SIZE_LIMIT_EXCEEDED");

        // `.godforge/assets.json` change MUST invalidate missing protected asset status!
        Write("game/scenes/main.tscn", """
            [gd_scene format=3]
            [ext_resource type="Script" path="res://scripts/a.gd" id="1"]
            [ext_resource type="Texture2D" path="res://art/vault_hero.png" id="2"]
            [node name="Main" type="Node"]
            script = ExtResource("1")
            """);
        var beforeManifest = await parser.ParseWorkspaceAsync(_root);
        Assert.Contains(beforeManifest.Diagnostics, d => d.Code == "GODOT_RESOURCE_MISSING");

        Write(".godforge/assets.json", """
            {
              "schemaVersion": 1,
              "repositoryId": "11111111-1111-1111-1111-111111111111",
              "assets": [{ "path": "game/art/vault_hero.png", "assetId": "22222222-2222-2222-2222-222222222222", "versionNumber": 1 }]
            }
            """);
        var afterManifestInc = await parser.ParseIncrementalAsync(
            _root,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".godforge/assets.json" },
            beforeManifest);
        var afterManifestFull = await parser.ParseWorkspaceAsync(_root);
        Assert.DoesNotContain(afterManifestInc.Result.Diagnostics, d => d.Code == "GODOT_RESOURCE_MISSING");
        Assert.Equal(JsonSerializer.Serialize(afterManifestFull), JsonSerializer.Serialize(afterManifestInc.Result));
    }

    // -----------------------------------------------------------------------
    // 8. P1 — Module Projection, Iterative Tarjan Stress & Health Coverage
    // -----------------------------------------------------------------------

    [Fact]
    public async Task P1_ModuleAssetClassification_DeepTarjanGraph_AndNestedOrphanAssetCoverage()
    {
        // README.md and LICENSE must NOT be counted as assets!
        var modules = CodeModuleProjection.Project(
            ["README.md", "LICENSE", ".gitignore", "assets/hero.png", "scripts/player.gd"],
            [], []);
        var rootMod = modules.Single(m => m.ModuleKey == "root");
        Assert.Equal(1, rootMod.AssetCount); // ONLY hero.png!

        // Deep 2,500-node cycle MUST NOT StackOverflow!
        var deepNodes = Enumerable.Range(0, 2500).Select(i => $"res://n_{i:D4}.gd").ToList();
        var deepAdj = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var i = 0; i < deepNodes.Count; i++)
            deepAdj[deepNodes[i]] = [deepNodes[(i + 1) % deepNodes.Count]];
        var deepCycles = DependencyGraphBuilder.DetectCycles(deepNodes, deepAdj);
        Assert.Single(deepCycles);
        Assert.Equal(2500, deepCycles[0].Count);

        // Nested project referenced texture MUST NOT be reported as GODOT_ORPHAN_ASSET!
        Write("game/project.godot", """
            config_version=5
            [application]
            config/name="NestedHealth"
            config/icon="res://assets/app_icon.png"
            run/main_scene="res://scenes/main.tscn"
            """);
        Write("game/scenes/main.tscn", """
            [gd_scene format=3]
            [ext_resource type="Texture2D" path="res://assets/used.png" id="1"]
            [node name="Main" type="Sprite2D"]
            texture = ExtResource("1")
            """);
        WriteBytes("game/assets/used.png", [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4]);
        WriteBytes("game/assets/app_icon.png", [0x89, 0x50, 0x4E, 0x47, 5, 6, 7, 8]);
        WriteBytes("game/assets/unused.png", [0x89, 0x50, 0x4E, 0x47, 9, 10, 11, 12]);

        var parsed = await CreateParser().ParseWorkspaceAsync(_root);
        var health = new DeterministicHealthEngine().Evaluate(parsed, 0, [], new HashSet<string>());
        Assert.DoesNotContain(health.Findings, f => f.RuleCode == "GODOT_ORPHAN_ASSET" && f.FilePath == "game/assets/used.png");
        Assert.DoesNotContain(health.Findings, f => f.RuleCode == "GODOT_ORPHAN_ASSET" && f.FilePath == "game/assets/app_icon.png");
        Assert.Contains(health.Findings, f => f.RuleCode == "GODOT_ORPHAN_ASSET" && f.FilePath == "game/assets/unused.png");

        // Skipped oversized script MUST mark dependency rules Partial (NOT Completed)
        Write("game/scripts/huge.gd", new string('a', 4096));
        var smallLimitParsed = await CreateParser(new RepositoryProcessingSettings { MaxTextFileBytes = 512 }).ParseWorkspaceAsync(_root);
        var partialHealth = new DeterministicHealthEngine().Evaluate(smallLimitParsed, 0, [], new HashSet<string>());
        Assert.Contains(partialHealth.RuleEvaluations!, r => r.RuleCode == "GODOT_RESOURCE_MISSING" && r.Status == RuleEvaluationStatus.Partial);
        Assert.DoesNotContain("GODOT_RESOURCE_MISSING", partialHealth.EvaluatedRuleCodes!);
    }
}
