using GodForge.Application.Common.Models.Analysis;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace GodForge.UnitTests.Infrastructure.Analysis;

/// <summary>
/// End-to-end coverage of the canonical analysis pipeline: the Godot project
/// root discovery, the semantic symbol extraction and the deterministic
/// reference resolution, exercised through the real parser.
/// </summary>
public sealed class CodeIntelligencePipelineIntegrationTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"godforge-codeintel-{Guid.NewGuid():N}");

    public CodeIntelligencePipelineIntegrationTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true);
    }

    private static GodotParserEngine CreateParser()
        => new(Options.Create(new RepositoryProcessingSettings()));

    private void WriteFile(string relativePath, string content)
    {
        var full = Path.Combine(_tempRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    [Fact]
    public async Task ParseWorkspace_NestedGodotProject_ResolvesResPathsAgainstTheProjectRoot()
    {
        // The Git repository root is NOT the Godot project root. The project
        // lives in `game/`, so `res://` must resolve relative to `game/`.
        WriteFile("README.md", "# Documentation");
        WriteFile("game/project.godot", """
            config_version=5
            [application]
            config/name="Nested Game"
            run/main_scene="res://scenes/main.tscn"
            config/features=PackedStringArray("4.3")
            """);
        WriteFile("game/scripts/player.gd", """
            extends Node

            func run():
                pass
            """);
        WriteFile("game/scenes/main.tscn", """
            [gd_scene load_steps=2 format=3]
            [ext_resource type="Script" path="res://scripts/player.gd" id="1_abc"]
            [node name="Main" type="Node2D"]
            [node name="Player" type="Node" parent="."]
            script = ExtResource("1_abc")
            """);

        var result = await CreateParser().ParseWorkspaceAsync(_tempRoot);

        Assert.Equal("game", result.ProjectRootPath);
        Assert.Equal("Nested Game", result.ProjectName);
        Assert.True(result.HasProjectGodot);

        // A `res://` reference into the project must NOT be reported as
        // missing, because the path is resolved against the project root.
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "GODOT_RESOURCE_MISSING");

        // The scene script attachment must resolve to the real file.
        var scene = Assert.Single(result.Scenes);
        Assert.Equal("res://scripts/player.gd", scene.Nodes[1].ScriptPath);
    }

    [Fact]
    public async Task ParseWorkspace_MissingResourceInNestedProject_IsStillReported()
    {
        WriteFile("game/project.godot", "config_version=5\n[application]\nconfig/name=\"Nested\"\n");
        WriteFile("game/scenes/main.tscn", """
            [gd_scene load_steps=2 format=3]
            [ext_resource type="Script" path="res://scripts/missing.gd" id="1_abc"]
            [node name="Main" type="Node2D"]
            """);

        var result = await CreateParser().ParseWorkspaceAsync(_tempRoot);

        Assert.Contains(result.Diagnostics, d => d.Code == "GODOT_RESOURCE_MISSING");
    }

    [Fact]
    public async Task ParseWorkspace_ExtractsSymbolsWithExactSourceRanges()
    {
        WriteFile("project.godot", "config_version=5\n[application]\nconfig/name=\"Intel\"\n");
        WriteFile("scripts/player.gd", """
            class_name PlayerController
            extends CharacterBody2D

            signal health_changed(new_value: int)

            @export var max_health: int = 100

            func take_damage(amount: int) -> void:
                health_changed.emit(amount)
            """);

        var result = await CreateParser().ParseWorkspaceAsync(_tempRoot);

        var symbols = Assert.IsAssignableFrom<IReadOnlyList<ParsedCodeSymbol>>(result.Symbols);
        Assert.NotEmpty(symbols);

        var method = symbols.Single(s => s.Name == "take_damage");
        Assert.Equal(CodeSymbolKinds.Method, method.Kind);
        Assert.Equal("scripts/player.gd", method.FilePath);

        // The declaration range must point at the exact identifier in the file.
        Assert.Equal(8, method.IdentifierRange.StartLine);
        Assert.Equal(6, method.IdentifierRange.StartColumn);
        // "take_damage" is 11 UTF-16 code units, so the identifier ends at 17.
        Assert.Equal(17, method.IdentifierRange.EndColumn);

        // A file that declares a `class_name` defines that class, so its
        // members carry the class-qualified name.
        Assert.Equal("PlayerController.take_damage", method.QualifiedName);
    }

    [Fact]
    public async Task ParseWorkspace_ResolvesCrossFileMethodCallThroughDeclaredType()
    {
        WriteFile("project.godot", "config_version=5\n[application]\nconfig/name=\"Intel\"\n");
        WriteFile("scripts/player.gd", """
            extends Node

            var inventory: Inventory = null

            func collect_item(item):
                inventory.add_item(item)
            """);
        WriteFile("scripts/inventory.gd", """
            class_name Inventory

            func add_item(item):
                pass
            """);

        var result = await CreateParser().ParseWorkspaceAsync(_tempRoot);

        var references = Assert.IsAssignableFrom<IReadOnlyList<ParsedCodeReference>>(result.References);
        var call = references.Single(r => r.TargetName == "Inventory.add_item");
        Assert.Equal(CodeResolutionStatuses.Resolved, call.ResolutionStatus);
        Assert.Equal("scripts/inventory.gd", call.TargetFilePath);
        Assert.Contains("declared_type", call.EvidenceJson ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ParseWorkspace_DoesNotLinkIdenticallyNamedMethodsOfUnrelatedClasses()
    {
        WriteFile("project.godot", "config_version=5\n[application]\nconfig/name=\"Intel\"\n");
        WriteFile("scripts/player.gd", """
            extends Node

            func collect_item(item):
                other.add_item(item)
            """);
        WriteFile("scripts/inventory.gd", """
            class_name Inventory

            func add_item(item):
                pass
            """);

        var result = await CreateParser().ParseWorkspaceAsync(_tempRoot);

        var references = Assert.IsAssignableFrom<IReadOnlyList<ParsedCodeReference>>(result.References);
        var call = references.Single(r => r.TargetName == "add_item");

        // The receiver has no declared type, so the relationship cannot be
        // proven. It must not be reported as resolved, and it must not be
        // linked to the identically named method of the unrelated class.
        Assert.NotEqual(CodeResolutionStatuses.Resolved, call.ResolutionStatus);
        Assert.DoesNotContain(references, r => r.TargetName == "Inventory.add_item");
    }

    [Fact]
    public async Task ParseWorkspace_ProjectsModulesFromDirectoryStructure()
    {
        WriteFile("project.godot", "config_version=5\n[application]\nconfig/name=\"Intel\"\n");
        WriteFile("scripts/player.gd", "extends Node\n");
        WriteFile("scripts/enemy.gd", "extends Node\n");
        WriteFile("scenes/main.tscn", "[gd_scene format=3]\n");

        var result = await CreateParser().ParseWorkspaceAsync(_tempRoot);

        var modules = Assert.IsAssignableFrom<IReadOnlyList<ParsedCodeModule>>(result.Modules);
        Assert.Contains(modules, m => m.ModuleKey == "scripts");
        Assert.Contains(modules, m => m.ModuleKey == "scenes");
    }

    [Fact]
    public async Task ParseWorkspace_IncrementalAnalysis_MatchesFullAnalysisForSymbols()
    {
        WriteFile("project.godot", "config_version=5\n[application]\nconfig/name=\"Intel\"\n");
        WriteFile("scripts/player.gd", """
            extends Node

            var inventory: Inventory = null

            func collect_item(item):
                inventory.add_item(item)
            """);
        WriteFile("scripts/inventory.gd", """
            class_name Inventory

            func add_item(item):
                pass
            """);

        var parser = CreateParser();
        var full = await parser.ParseWorkspaceAsync(_tempRoot);

        // Change the declaration of the target method.
        WriteFile("scripts/inventory.gd", """
            class_name Inventory

            func add_item(item, count := 1):
                pass
            """);

        var incremental = await parser.ParseIncrementalAsync(
            _tempRoot,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "scripts/inventory.gd" },
            full);

        var incrementalResult = incremental.Result;

        // The symbol index must reflect the new revision, including the changed
        // signature of the target method.
        var symbol = incrementalResult.Symbols!.Single(s => s.Name == "add_item");
        Assert.Contains("count", symbol.Signature ?? string.Empty, StringComparison.Ordinal);

        // The reference must still resolve, because resolution is re-run over
        // the complete script set.
        var call = incrementalResult.References!.Single(r => r.TargetName == "Inventory.add_item");
        Assert.Equal(CodeResolutionStatuses.Resolved, call.ResolutionStatus);
    }
}
