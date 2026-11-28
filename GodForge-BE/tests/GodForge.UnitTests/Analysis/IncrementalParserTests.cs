using System.Text.Json;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace GodForge.UnitTests.Analysis;

public sealed class IncrementalParserTests : IDisposable
{
    private readonly string _workspace;
    private readonly GodotParserEngine _parser;

    public IncrementalParserTests()
    {
        _workspace = Path.Combine(Path.GetTempPath(), $"godforge-inc-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspace);
        _parser = new GodotParserEngine(Options.Create(new RepositoryProcessingSettings()));
    }

    public void Dispose()
    {
        if (Directory.Exists(_workspace))
            Directory.Delete(_workspace, recursive: true);
    }

    [Fact]
    public async Task ParseIncrementalAsync_ProducesIdenticalCanonicalOutputToFullParse_AndReducesReparsedFiles()
    {
        // Arrange: create a multi-scene Godot 4 project with 12 scenes & scripts
        WriteFile("project.godot", """
            config_version=5
            [application]
            config/name="Incremental Bench"
            run/main_scene="res://scenes/main.tscn"
            config/features=PackedStringArray("4.3")
            """);

        WriteFile("scenes/main.tscn", """
            [gd_scene format=3]
            [ext_resource type="Script" path="res://scripts/main.gd" id="1"]
            [node name="Main" type="Node2D"]
            script = ExtResource("1")
            """);
        WriteFile("scripts/main.gd", "extends Node2D\nfunc _ready(): pass\n");

        for (var i = 1; i <= 10; i++)
        {
            WriteFile($"scenes/level_{i:D2}.tscn", $"""
                [gd_scene format=3]
                [ext_resource type="Script" path="res://scripts/level_{i:D2}.gd" id="1"]
                [node name="Level{i:D2}" type="Node2D"]
                script = ExtResource("1")
                """);
            WriteFile($"scripts/level_{i:D2}.gd", $"extends Node2D\nfunc start_{i}(): pass\n");
        }

        // Baseline full parse
        var baseline = await _parser.ParseWorkspaceAsync(_workspace);

        // Act 1: modify only scripts/level_05.gd (and break a reference inside it)
        WriteFile("scripts/level_05.gd", """
            extends Node2D
            const MISSING = preload("res://scripts/missing_helper.gd")
            func start_5(): pass
            """);

        var incResult = await _parser.ParseIncrementalAsync(
            _workspace,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "scripts/level_05.gd" },
            baseline);

        var fullResult = await _parser.ParseWorkspaceAsync(_workspace);

        // Assert: AC-FR-26-01 equivalence & reduced work
        Assert.Equal("incremental", incResult.ExecutionMode);
        Assert.True(incResult.ReparsedFileCount < fullResult.TotalFileCount, $"Expected reparsed ({incResult.ReparsedFileCount}) < total ({fullResult.TotalFileCount})");
        Assert.True(incResult.ReusedFileCount >= 18);
        Assert.Equal(fullResult.InputHash, incResult.Result.InputHash);
        Assert.Equal(fullResult.ValidationStatus, incResult.Result.ValidationStatus);
        Assert.Equal(JsonSerializer.Serialize(fullResult), JsonSerializer.Serialize(incResult.Result));

        // Act 2: add the missing helper -> reverse dependency expansion should clear missing diagnostic in scripts/level_05.gd
        WriteFile("scripts/missing_helper.gd", "extends RefCounted\nfunc help(): return 1\n");

        var incFix = await _parser.ParseIncrementalAsync(
            _workspace,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "scripts/missing_helper.gd" },
            incResult.Result);

        var fullFix = await _parser.ParseWorkspaceAsync(_workspace);

        Assert.Equal("incremental", incFix.ExecutionMode);
        Assert.DoesNotContain(incFix.Result.Diagnostics, d => d.Code == "GODOT_RESOURCE_MISSING");
        Assert.Equal(JsonSerializer.Serialize(fullFix), JsonSerializer.Serialize(incFix.Result));
    }

    [Fact]
    public async Task ParseIncrementalAsync_FallsBackToFull_WhenParserVersionChangesOrProjectGodotChanges()
    {
        WriteFile("project.godot", "config_version=5\n[application]\nconfig/name=\"FallbackTest\"\n");
        WriteFile("scenes/main.tscn", "[gd_scene format=3]\n[node name=\"Main\" type=\"Node\"]\n");

        var baseline = await _parser.ParseWorkspaceAsync(_workspace);
        var outdatedBaseline = baseline with { ParserVersion = "0.9.0" };

        var fallbackVersion = await _parser.ParseIncrementalAsync(
            _workspace,
            new HashSet<string> { "scenes/main.tscn" },
            outdatedBaseline);
        Assert.Equal("full", fallbackVersion.ExecutionMode);

        var fallbackProject = await _parser.ParseIncrementalAsync(
            _workspace,
            new HashSet<string> { "project.godot" },
            baseline);
        Assert.Equal("full", fallbackProject.ExecutionMode);
    }

    private void WriteFile(string relativePath, string content)
    {
        var full = Path.Combine(_workspace, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }
}
