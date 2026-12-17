using System.Text;
using System.Text.Json;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Analysis.Gdscript;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace GodForge.UnitTests.Infrastructure.Analysis;

/// <summary>
/// Comprehensive differential Full-vs-Incremental mutation matrix, GDScript syntax matrix,
/// graph algorithm hardening, and seeded fuzz resilience tests.
/// </summary>
public sealed class AnalysisEngineDifferentialAndFuzzTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"godforge-diff-{Guid.NewGuid():N}");

    public AnalysisEngineDifferentialAndFuzzTests() => Directory.CreateDirectory(_root);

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

    private void Delete(string rel)
    {
        var full = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(full)) File.Delete(full);
    }

    private static GodotParserEngine CreateParser()
        => new(Options.Create(new RepositoryProcessingSettings()));

    private static void AssertFullEqualsIncremental(GodotParseResult full, GodotParseResult inc, string mutationLabel)
    {
        var health = new DeterministicHealthEngine();
        Assert.Equal(full.InputHash, inc.InputHash);
        Assert.Equal(full.ValidationStatus, inc.ValidationStatus);
        Assert.Equal(JsonSerializer.Serialize(full), JsonSerializer.Serialize(inc));

        var fullHealth = health.Evaluate(full, 0, [], new HashSet<string>());
        var incHealth = health.Evaluate(inc, 0, [], new HashSet<string>());
        Assert.True(
            JsonSerializer.Serialize(fullHealth) == JsonSerializer.Serialize(incHealth),
            $"Health mismatch for mutation '{mutationLabel}'");
    }

    [Fact]
    public async Task DifferentialMatrix_AllMutationKinds_Produce100PercentFullIncrementalEquivalence()
    {
        Write("project.godot", """
            config_version=5
            [application]
            config/name="DiffMatrix"
            run/main_scene="res://scenes/main.tscn"
            config/features=PackedStringArray("4.3")
            [autoload]
            GlobalBus="*res://systems/bus.gd"
            """);
        Write("systems/bus.gd", "extends Node\nsignal ping(code: int)\nfunc notify(c: int) -> void:\n\tping.emit(c)\n");
        Write("scripts/base_actor.gd", "class_name BaseActor\nextends Node2D\nvar hp: int = 100\nfunc damage(v: int) -> void:\n\thp -= v\n");
        Write("scripts/hero.gd", "class_name Hero\nextends BaseActor\n@export var speed: float = 200.0\nfunc hit() -> void:\n\tdamage(5)\n\tGlobalBus.notify(1)\n");
        Write("scenes/main.tscn", """
            [gd_scene format=3 uid="uid://main_scene_diff"]
            [ext_resource type="Script" path="res://scripts/hero.gd" id="1"]
            [ext_resource type="Texture2D" path="res://assets/hero.png" id="2"]
            [node name="Main" type="Node2D"]
            script = ExtResource("1")
            texture = ExtResource("2")
            """);
        WriteBytes("assets/hero.png", [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4]);
        Write("assets/hero.png.import", "importer=\"texture\"\ntype=\"CompressedTexture2D\"\nuid=\"uid://hero_tex_1\"\nsource_file=\"res://assets/hero.png\"\n");

        var parser = CreateParser();
        var current = await parser.ParseWorkspaceAsync(_root);

        async Task ApplyAndVerify(string label, Action mutate, params string[] changedPaths)
        {
            mutate();
            var inc = await parser.ParseIncrementalAsync(
                _root,
                new HashSet<string>(changedPaths, StringComparer.OrdinalIgnoreCase),
                current);
            var full = await parser.ParseWorkspaceAsync(_root);
            AssertFullEqualsIncremental(full, inc.Result, label);
            current = full;
        }

        // 1. Add script
        await ApplyAndVerify("add_script",
            () => Write("scripts/extra.gd", "extends Node\nfunc extra_fn() -> int:\n\treturn 42\n"),
            "scripts/extra.gd");

        // 2. Modify function signature
        await ApplyAndVerify("modify_signature",
            () => Write("scripts/base_actor.gd", "class_name BaseActor\nextends Node2D\nvar hp: int = 100\nfunc damage(v: int, crit: bool = false) -> void:\n\thp -= v\n"),
            "scripts/base_actor.gd");

        // 3. Change class_name
        await ApplyAndVerify("change_class_name",
            () => Write("scripts/base_actor.gd", "class_name ActorRoot\nextends Node2D\nvar hp: int = 100\nfunc damage(v: int) -> void:\n\thp -= v\n"),
            "scripts/base_actor.gd");

        // 4. Update inheritance target
        await ApplyAndVerify("change_inheritance",
            () => Write("scripts/hero.gd", "class_name Hero\nextends ActorRoot\n@export var speed: int = 250\nfunc hit() -> void:\n\tdamage(5)\n\tGlobalBus.notify(1)\n"),
            "scripts/hero.gd");

        // 5. Missing resource -> Existing resource
        await ApplyAndVerify("introduce_missing",
            () => Write("scripts/extra.gd", "extends Node\nconst T = preload(\"res://data/missing.tres\")\n"),
            "scripts/extra.gd");
        await ApplyAndVerify("missing_to_existing",
            () => Write("data/missing.tres", "[gd_resource type=\"Resource\" format=3]\n[resource]\n"),
            "data/missing.tres");

        // 6. Existing -> Missing (delete)
        await ApplyAndVerify("delete_resource",
            () => Delete("data/missing.tres"),
            "data/missing.tres");

        // 7. Rename / move file
        await ApplyAndVerify("rename_move",
            () =>
            {
                Delete("scripts/extra.gd");
                Write("modules/extra_moved.gd", "extends Node\nfunc moved_fn(): pass\n");
            },
            "scripts/extra.gd", "modules/extra_moved.gd");

        // 8. Change `.uid` sidecar
        await ApplyAndVerify("uid_sidecar_change",
            () => Write("scripts/hero.gd.uid", "uid://hero_script_uid_99\n"),
            "scripts/hero.gd.uid");

        // 9. Change `.import` metadata
        await ApplyAndVerify("import_metadata_change",
            () => Write("assets/hero.png.import", "importer=\"texture\"\ntype=\"CompressedTexture2D\"\nuid=\"uid://hero_tex_2\"\nsource_file=\"res://assets/hero.png\"\n"),
            "assets/hero.png.import");

        // 10. Change `project.godot` autoload
        await ApplyAndVerify("manifest_autoload_change",
            () => Write("project.godot", """
                config_version=5
                [application]
                config/name="DiffMatrix"
                run/main_scene="res://scenes/main.tscn"
                config/features=PackedStringArray("4.3")
                [autoload]
                GlobalBus="*res://systems/bus.gd"
                ExtraBus="*res://modules/extra_moved.gd"
                """),
            "project.godot");

        // 11. Empty change set falls back safely
        var emptyInc = await parser.ParseIncrementalAsync(_root, new HashSet<string>(), current);
        Assert.Equal("full", emptyInc.ExecutionMode);
        AssertFullEqualsIncremental(current, emptyInc.Result, "empty_change_set");

        // 12. Resolver version mismatch forces full fallback
        var staleResolver = current with { ResolverVersion = "1.0.0" };
        var versionFallback = await parser.ParseIncrementalAsync(_root, new HashSet<string> { "scripts/hero.gd" }, staleResolver);
        Assert.Equal("full", versionFallback.ExecutionMode);
        AssertFullEqualsIncremental(current, versionFallback.Result, "resolver_version_mismatch");
    }

    [Fact]
    public async Task SyntaxCoverage_SupportedGdscriptConstructs_AndMultiSceneNodeAmbiguity()
    {
        Write("project.godot", "config_version=5\n[application]\nconfig/name=\"Syntax\"\nrun/main_scene=\"res://scenes/scene_a.tscn\"\n");
        Write("scripts/hud_a.gd", "class_name HudA\nextends Control\nfunc refresh(): pass\n");
        Write("scripts/hud_b.gd", "class_name HudB\nextends Control\nfunc refresh(): pass\n");
        Write("scripts/unit.gd", "class_name Unit\nextends Node\nfunc take_damage(n: int) -> void:\n\tpass\n");
        Write("scripts/syntax_showcase.gd", """
            class_name SyntaxShowcase
            extends Node

            enum State { IDLE = 0, RUN = 1, JUMP = 2 }

            const DEFAULT_DMG := 10
            @export_range(0, 100) var hp: int = 100
            @onready var hud_typed: HudA = $Hud
            @onready var hud_ambiguous = $SharedHud

            var units: Array[Unit] = []

            var computed: int:
                get:
                    return hp
                set(v):
                    hp = v

            func compute_default() -> int:
                return DEFAULT_DMG

            func exercise(target: Unit, bonus: int = compute_default()) -> int:
                var state := State.IDLE
                for u in units:
                    print(u)
                var i := 0
                while i < units.size():
                    units[i].take_damage(bonus)
                    i += 1
                match state:
                    State.IDLE:
                        hud_typed.refresh()
                    State.RUN:
                        hud_ambiguous.refresh()
                    _:
                        pass
                var fn = func(x: int) -> int:
                    return x + 1
                await get_tree().process_frame
                var multi = (
                    hp +
                    DEFAULT_DMG
                )
                return multi + fn.call(1)
            """);

        // Attach syntax_showcase.gd to TWO scenes where $SharedHud points to DIFFERENT scripts (HudA vs HudB)!
        Write("scenes/scene_a.tscn", """
            [gd_scene format=3]
            [ext_resource type="Script" path="res://scripts/syntax_showcase.gd" id="1"]
            [ext_resource type="Script" path="res://scripts/hud_a.gd" id="2"]
            [node name="Root" type="Node"]
            script = ExtResource("1")
            [node name="SharedHud" type="Control" parent="."]
            script = ExtResource("2")
            """);
        Write("scenes/scene_b.tscn", """
            [gd_scene format=3]
            [ext_resource type="Script" path="res://scripts/syntax_showcase.gd" id="1"]
            [ext_resource type="Script" path="res://scripts/hud_b.gd" id="2"]
            [node name="Root" type="Node"]
            script = ExtResource("1")
            [node name="SharedHud" type="Control" parent="."]
            script = ExtResource("2")
            """);

        var result = await CreateParser().ParseWorkspaceAsync(_root);
        var syms = result.Symbols!.Where(s => s.FilePath == "scripts/syntax_showcase.gd").ToList();
        var refs = result.References!.Where(r => r.SourceFilePath == "scripts/syntax_showcase.gd").ToList();

        // Enum & EnumMembers extracted
        Assert.Contains(syms, s => s.Kind == CodeSymbolKinds.Enum && s.Name == "State");
        Assert.Contains(syms, s => s.Kind == CodeSymbolKinds.EnumMember && s.Name == "IDLE");
        Assert.Contains(syms, s => s.Kind == CodeSymbolKinds.ExportedProperty && s.Name == "hp");
        Assert.Contains(syms, s => s.Kind == CodeSymbolKinds.LocalVariable && s.Name == "u");

        // Default parameter expression `compute_default()` MUST be extracted & resolved!
        var defaultCall = refs.Single(r => r.TargetName == "SyntaxShowcase.compute_default" && r.ReferenceKind == CodeReferenceKinds.FunctionCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, defaultCall.ResolutionStatus);

        // Typed Array element access `units[i].take_damage(bonus)` resolves to `Unit.take_damage`!
        var arrElemCall = refs.Single(r => r.TargetName == "Unit.take_damage" && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.Resolved, arrElemCall.ResolutionStatus);
        Assert.Equal("scripts/unit.gd", arrElemCall.TargetFilePath);

        // Typed `@onready var hud_typed: HudA = $Hud` resolves to HudA.refresh!
        var typedHudCall = refs.Single(r => r.TargetName == "HudA.refresh");
        Assert.Equal(CodeResolutionStatuses.Resolved, typedHudCall.ResolutionStatus);

        // Untyped `@onready var hud_ambiguous = $SharedHud` across TWO scenes with conflicting scripts -> MultipleCandidates!
        var ambigHudCall = refs.Single(r => r.Range.StartLine == 34 && r.ReferenceKind == CodeReferenceKinds.MethodCall);
        Assert.Equal(CodeResolutionStatuses.MultipleCandidates, ambigHudCall.ResolutionStatus);
        Assert.Equal(2, ambigHudCall.CandidateCount);
    }

    [Fact]
    public void GraphAlgorithmHardening_CycleWitness_SelfLoop_Empty_AndDisconnectedSccs()
    {
        var nodes = new[] { "res://iso.gd", "res://self.gd", "res://a.gd", "res://b.gd", "res://c.gd", "res://d.gd", "res://e.gd" };
        var adj = new Dictionary<string, List<string>>(StringComparer.Ordinal)
        {
            ["res://self.gd"] = ["res://self.gd"],
            ["res://a.gd"] = ["res://b.gd"],
            ["res://b.gd"] = ["res://c.gd"],
            ["res://c.gd"] = ["res://a.gd"],
            ["res://d.gd"] = ["res://e.gd"],
            ["res://e.gd"] = ["res://d.gd"]
        };

        var sccs = DependencyGraphBuilder.DetectCycles(nodes, adj);
        Assert.Equal(3, sccs.Count);

        foreach (var scc in sccs)
        {
            var witness = DependencyGraphBuilder.ExtractCycleWitness(scc, adj);
            Assert.True(witness.Count >= 2);
            Assert.Equal(witness[0], witness[^1]);
            // Verify EVERY step in the witness is a real edge in adj!
            for (var i = 0; i < witness.Count - 1; i++)
            {
                Assert.Contains(witness[i + 1], adj[witness[i]]);
            }
        }
    }

    [Fact]
    public void SeededFuzzTest_TokenizerAndExtractors_NeverCrashOnMalformedOrHostileInputs()
    {
        var rng = new Random(20261211);
        var alphabet = new[]
        {
            "func ", "signal ", "var ", "const ", "class ", "class_name ", "extends ", "enum ",
            "self.", "super.", "preload(\"res://x.gd\")", "load(x)", "\"\"\"", "'", "\"", "\\",
            "(", ")", "[", "]", "{", "}", ":", ":=", "->", "+=", "=", ".", ",", "#", "\n", "\r\n", "\t", "    ",
            "foo", "bar", "123", "@export", "$Node/Path", "\U0001F600", "tiếng_việt", ";", "match", "for", "await"
        };

        var tokenizer = new GdscriptTokenizer();
        var pipeline = new GdscriptCodeIntelligencePipeline();

        for (var seed = 0; seed < 150; seed++)
        {
            var sb = new StringBuilder();
            var len = rng.Next(5, 80);
            for (var j = 0; j < len; j++)
                sb.Append(alphabet[rng.Next(alphabet.Length)]);

            var source = sb.ToString();
            var tokens = tokenizer.Tokenize(source, maxTokens: 2000);
            Assert.NotEmpty(tokens);
            Assert.Equal(GdTokenKind.EndOfFile, tokens[^1].Kind);

            var res = pipeline.Analyze(new Dictionary<string, string> { [$"fuzz_{seed}.gd"] = source }, null, null, null);
            Assert.NotNull(res.Symbols);
            Assert.NotNull(res.References);
        }
    }
}
