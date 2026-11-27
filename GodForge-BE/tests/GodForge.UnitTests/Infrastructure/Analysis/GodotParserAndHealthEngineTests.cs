using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace GodForge.UnitTests.Infrastructure.Analysis;

public sealed class GodotParserAndHealthEngineTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"godforge-parser-test-{Guid.NewGuid():N}");

    public GodotParserAndHealthEngineTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true);
    }

    private static GodotParserEngine CreateParser()
        => new(Options.Create(new RepositoryProcessingSettings()));

    [Fact]
    public async Task ParseWorkspace_ValidGodotProject_IsDeterministicAndExtractsScenesScriptsAssets()
    {
        File.WriteAllText(Path.Combine(_tempRoot, "project.godot"), """
            config_version=5
            [application]
            config/name="Emberfall RPG"
            run/main_scene="res://scenes/main.tscn"
            config/features=PackedStringArray("4.3", "Forward Plus")
            """);
        Directory.CreateDirectory(Path.Combine(_tempRoot, "scenes"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "scripts"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "assets"));

        File.WriteAllText(Path.Combine(_tempRoot, "scripts", "player.gd"), """
            class_name PlayerController
            extends CharacterBody2D
            signal health_changed(new_value)
            @export var max_health: int = 100
            func take_damage(amount: int) -> void:
                emit_signal("health_changed", max_health - amount)
            """);
        File.WriteAllBytes(Path.Combine(_tempRoot, "assets", "hero.png"), [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]);
        File.WriteAllBytes(Path.Combine(_tempRoot, "assets", "unused.png"), [0x89, 0x50, 0x4E, 0x47, 9, 8, 7, 6]);
        File.WriteAllText(Path.Combine(_tempRoot, "scenes", "main.tscn"), """
            [gd_scene load_steps=3 format=3 uid="uid://main123"]
            [ext_resource type="Script" path="res://scripts/player.gd" id="1_abc"]
            [ext_resource type="Texture2D" path="res://assets/hero.png" id="2_tex"]
            [node name="Main" type="Node2D"]
            [node name="Player" type="CharacterBody2D" parent="." groups=["players"]]
            script = ExtResource("1_abc")
            texture = ExtResource("2_tex")
            [connection signal="health_changed" from="Player" to="." method="_on_health_changed"]
            """);

        var parser = CreateParser();
        var run1 = await parser.ParseWorkspaceAsync(_tempRoot);
        var run2 = await parser.ParseWorkspaceAsync(_tempRoot);

        Assert.Equal("valid", run1.ValidationStatus);
        Assert.Equal("Emberfall RPG", run1.ProjectName);
        Assert.Equal("4.3", run1.GodotVersion);
        Assert.Equal(run1.InputHash, run2.InputHash);
        Assert.Single(run1.Scenes);
        Assert.Equal(2, run1.Scenes[0].Nodes.Count);
        Assert.Single(run1.Scenes[0].Connections);
        Assert.Equal("res://scripts/player.gd", run1.Scenes[0].Nodes[1].ScriptPath);
        Assert.Single(run1.Scripts);
        Assert.Equal("PlayerController", run1.Scripts[0].ClassName);
        Assert.Equal(1, run1.Scripts[0].SignalCount);
        Assert.Equal(1, run1.Scripts[0].ExportedPropertyCount);
        Assert.Equal(2, run1.Assets.Count);

        var healthEngine = new DeterministicHealthEngine();
        var health = healthEngine.Evaluate(run1, 0, [], new HashSet<string>());
        Assert.Contains(health.Findings, f => f.RuleCode == "GODOT_ORPHAN_ASSET" && f.FilePath == "assets/unused.png");
        Assert.True(health.OverallScore >= 90);
    }

    [Fact]
    public async Task ParseWorkspace_MalformedFileAndMissingRefAndDuplicates_PreservesValidMetadata()
    {
        File.WriteAllText(Path.Combine(_tempRoot, "project.godot"), "config_version=5\n[application]\nconfig/name=\"Broken\"\n");
        Directory.CreateDirectory(Path.Combine(_tempRoot, "scenes"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "assets"));
        File.WriteAllText(Path.Combine(_tempRoot, "scenes", "bad.tscn"), "not a valid header\n[ext_resource type=\"Texture2D\" path=\"res://assets/missing.png\" id=\"1\"]\n");
        File.WriteAllBytes(Path.Combine(_tempRoot, "assets", "dup1.png"), [1, 2, 3, 4, 5]);
        File.WriteAllBytes(Path.Combine(_tempRoot, "assets", "dup2.png"), [1, 2, 3, 4, 5]);

        var parser = CreateParser();
        var result = await parser.ParseWorkspaceAsync(_tempRoot);

        Assert.Contains(result.Diagnostics, d => d.Code == "PARSER_MALFORMED_SCENE");
        Assert.Contains(result.Diagnostics, d => d.Code == "GODOT_RESOURCE_MISSING");

        var health = new DeterministicHealthEngine().Evaluate(result, 1, [["res://a.gd", "res://b.gd"]], new HashSet<string>());
        Assert.Contains(health.Findings, f => f.RuleCode == "GODOT_DUPLICATE_ASSET");
        Assert.Contains(health.Findings, f => f.RuleCode == "GODOT_CIRCULAR_DEPENDENCY");
        Assert.True(health.OverallScore < 95);
    }

    [Fact]
    public void DependencyGraphBuilder_TarjanDetectCycles_FindsRealStronglyConnectedComponents()
    {
        var nodes = new[] { "res://a.gd", "res://b.gd", "res://c.gd", "res://leaf.png" };
        var adj = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["res://a.gd"] = ["res://b.gd"],
            ["res://b.gd"] = ["res://c.gd"],
            ["res://c.gd"] = ["res://a.gd", "res://leaf.png"]
        };

        var cycles = DependencyGraphBuilder.DetectCycles(nodes, adj);
        Assert.Single(cycles);
        Assert.Equal(3, cycles[0].Count);
    }
}
