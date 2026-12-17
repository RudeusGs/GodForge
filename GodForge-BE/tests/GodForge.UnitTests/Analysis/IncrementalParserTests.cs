using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GodForge.Application.Common.Models.Analysis;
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

    [Fact]
    public async Task ParseIncrementalAsync_RenameDeleteAndDependencyChange_MatchFullParseAndHealthScoreExactly()
    {
        var health = new DeterministicHealthEngine();
        WriteFile("project.godot", """
            config_version=5
            [application]
            config/name="Equivalence Suite"
            run/main_scene="res://scenes/main.tscn"
            config/features=PackedStringArray("4.3")
            """);
        WriteFile("scenes/main.tscn", """
            [gd_scene format=3]
            [ext_resource type="Script" path="res://scripts/main.gd" id="1"]
            [node name="Main" type="Node2D"]
            script = ExtResource("1")
            """);
        WriteFile("scripts/main.gd", "extends Node2D\nconst H = preload(\"res://scripts/helper_old.gd\")\nfunc _ready(): H.run()\n");
        WriteFile("scripts/helper_old.gd", "extends RefCounted\nstatic func run(): return 1\n");
        WriteFile("scripts/orphan_unused.gd", "extends Node\nfunc unused(): pass\n");

        var baseline = await _parser.ParseWorkspaceAsync(_workspace);

        // Rename helper_old.gd -> helper_new.gd, update main.gd reference, delete orphan_unused.gd.
        File.Delete(Path.Combine(_workspace, "scripts", "helper_old.gd"));
        File.Delete(Path.Combine(_workspace, "scripts", "orphan_unused.gd"));
        WriteFile("scripts/helper_new.gd", "extends RefCounted\nstatic func run(): return 2\n");
        WriteFile("scripts/main.gd", "extends Node2D\nconst H = preload(\"res://scripts/helper_new.gd\")\nfunc _ready(): H.run()\n");

        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "scripts/helper_old.gd",
            "scripts/helper_new.gd",
            "scripts/orphan_unused.gd",
            "scripts/main.gd"
        };

        var inc = await _parser.ParseIncrementalAsync(_workspace, changed, baseline);
        var full = await _parser.ParseWorkspaceAsync(_workspace);

        Assert.Equal(JsonSerializer.Serialize(full), JsonSerializer.Serialize(inc.Result));
        var fullHealth = health.Evaluate(full, 0, [], new HashSet<string>());
        var incHealth = health.Evaluate(inc.Result, 0, [], new HashSet<string>());
        Assert.Equal(JsonSerializer.Serialize(fullHealth), JsonSerializer.Serialize(incHealth));
    }

    [Fact]
    public async Task Benchmark_FullVsIncrementalAcrossSmallMediumLargeTiers_PreservesEquivalenceAndSpeedup()
    {
        var outPath = Environment.GetEnvironmentVariable("GODFORGE_BENCHMARK_OUT");
        var tiers = string.IsNullOrWhiteSpace(outPath)
            ? new[] { ("small", 20, 1) } // fast deterministic verification during ordinary unit test runs
            : new[] { ("small", 40, 5), ("medium", 250, 5), ("large", 800, 5) }; // 40*3=121, 250*3=751, 800*3=2401 files

        var health = new DeterministicHealthEngine();
        var records = new List<object>();

        foreach (var (tierName, moduleCount, measuredRuns) in tiers)
        {
            var dir = Path.Combine(Path.GetTempPath(), $"godforge-bench-{tierName}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                void Write(string rel, string content)
                {
                    var p = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                    File.WriteAllText(p, content);
                }

                Write("project.godot", $"""
                    config_version=5
                    [application]
                    config/name="GodForge Benchmark {tierName}"
                    run/main_scene="res://scenes/mod_0001.tscn"
                    config/features=PackedStringArray("4.3")
                    """);

                Write("scripts/core_events.gd", """
                    extends Node
                    signal global_tick(step: int)
                    var tick_count: int = 0
                    """);

                long repoBytes = 0;
                for (var i = 1; i <= moduleCount; i++)
                {
                    var groupIdx = ((i - 1) / 4) + 1;
                    var isGroupLead = (i - 1) % 4 == 0;
                    var preloadLine = isGroupLead
                        ? "const CORE = preload(\"res://scripts/core_events.gd\")"
                        : $"const LEAD = preload(\"res://scripts/mod_{((groupIdx - 1) * 4) + 1:D4}.gd\")";
                    var scene = $"""
                        [gd_scene format=3]
                        [ext_resource type="Script" path="res://scripts/mod_{i:D4}.gd" id="1"]
                        [ext_resource type="Texture2D" path="res://assets/tex_{i:D4}.png" id="2"]
                        [node name="Mod{i:D4}" type="Node2D"]
                        script = ExtResource("1")
                        [node name="Sprite" type="Sprite2D" parent="."]
                        texture = ExtResource("2")
                        """;
                    var script = $"""
                        extends Node2D
                        class_name Mod{i:D4}
                        signal updated_{i}(value: int)
                        var score_{i}: int = {i}
                        {preloadLine}
                        func tick_{i}(delta: float) -> int:
                            score_{i} += int(delta)
                            emit_signal("updated_{i}", score_{i})
                            return score_{i}
                        """;
                    Write($"scenes/mod_{i:D4}.tscn", scene);
                    Write($"scripts/mod_{i:D4}.gd", script);
                    // Minimal valid PNG header stub for asset inventory
                    var assetPath = Path.Combine(dir, "assets", $"tex_{i:D4}.png");
                    Directory.CreateDirectory(Path.GetDirectoryName(assetPath)!);
                    var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, (byte)(i & 0xFF), (byte)((i >> 8) & 0xFF) };
                    File.WriteAllBytes(assetPath, png);
                    repoBytes += Encoding.UTF8.GetByteCount(scene) + Encoding.UTF8.GetByteCount(script) + png.Length;
                }

                // Warm-up run (excluded from measured statistics): edit one feature leaf script
                var baseline = await _parser.ParseWorkspaceAsync(dir);
                var targetIndex = Math.Max(2, (moduleCount / 2) + 1);
                if ((targetIndex - 1) % 4 == 0) targetIndex++;
                var targetScript = $"scripts/mod_{targetIndex:D4}.gd";
                Write(targetScript, $"""
                    extends Node2D
                    class_name Mod{targetIndex:D4}
                    signal updated_mid(value: int)
                    var score_mid: int = 999
                    func tick_mid(delta: float) -> int:
                        score_mid += int(delta * 2.0)
                        emit_signal("updated_mid", score_mid)
                        return score_mid
                    """);
                var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { targetScript };
                _ = await _parser.ParseIncrementalAsync(dir, changed, baseline);

                var fullTimesMs = new List<double>(measuredRuns);
                var incTimesMs = new List<double>(measuredRuns);
                GodotParseResult? lastFull = null;
                IncrementalParseResult? lastInc = null;

                var memBefore = GC.GetTotalMemory(forceFullCollection: true);
                for (var run = 0; run < measuredRuns; run++)
                {
                    var swFull = Stopwatch.StartNew();
                    lastFull = await _parser.ParseWorkspaceAsync(dir);
                    swFull.Stop();
                    fullTimesMs.Add(swFull.Elapsed.TotalMilliseconds);

                    var swInc = Stopwatch.StartNew();
                    lastInc = await _parser.ParseIncrementalAsync(dir, changed, baseline);
                    swInc.Stop();
                    incTimesMs.Add(swInc.Elapsed.TotalMilliseconds);
                }
                var memAfter = GC.GetTotalMemory(forceFullCollection: false);

                // Strict normalized equivalence check (Full == Incremental) across parser + health engine
                var fullJson = JsonSerializer.Serialize(lastFull!);
                var incJson = JsonSerializer.Serialize(lastInc!.Result);
                Assert.Equal("incremental", lastInc.ExecutionMode);
                Assert.Equal(fullJson, incJson);

                var fullHealth = health.Evaluate(lastFull!, 0, [], new HashSet<string>());
                var incHealth = health.Evaluate(lastInc.Result, 0, [], new HashSet<string>());
                Assert.Equal(JsonSerializer.Serialize(fullHealth), JsonSerializer.Serialize(incHealth));

                fullTimesMs.Sort();
                incTimesMs.Sort();
                var fullMedian = fullTimesMs[fullTimesMs.Count / 2];
                var incMedian = incTimesMs[incTimesMs.Count / 2];
                var fullP95 = fullTimesMs[(int)Math.Ceiling(fullTimesMs.Count * 0.95) - 1];
                var incP95 = incTimesMs[(int)Math.Ceiling(incTimesMs.Count * 0.95) - 1];
                var durationReductionPct = fullMedian > 0 ? Math.Round((1.0 - (incMedian / fullMedian)) * 100.0, 2) : 0.0;
                var fileReductionPct = lastFull!.TotalFileCount > 0 ? Math.Round((1.0 - ((double)lastInc.ReparsedFileCount / lastFull.TotalFileCount)) * 100.0, 2) : 0.0;

                Assert.True(fileReductionPct >= 50.0, $"Expected >=50% file reduction, got {fileReductionPct}%");

                // Also measure scene-only incremental edit (e.g. level/UI .tscn tweak — zero .gd re-tokenization!)
                var targetScene = $"scenes/mod_{targetIndex:D4}.tscn";
                Write(targetScene, $"""
                    [gd_scene format=3]
                    [ext_resource type="Script" path="res://scripts/mod_{targetIndex:D4}.gd" id="1"]
                    [ext_resource type="Texture2D" path="res://assets/tex_{targetIndex:D4}.png" id="2"]
                    [node name="Mod{targetIndex:D4}" type="Node2D"]
                    script = ExtResource("1")
                    [node name="Sprite" type="Sprite2D" parent="."]
                    texture = ExtResource("2")
                    [node name="Hitbox" type="Area2D" parent="."]
                    """);
                var sceneBaseline = lastFull!;
                var sceneChanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { targetScene };
                _ = await _parser.ParseIncrementalAsync(dir, sceneChanged, sceneBaseline);
                var sceneIncTimesMs = new List<double>(measuredRuns);
                IncrementalParseResult? lastSceneInc = null;
                for (var run = 0; run < measuredRuns; run++)
                {
                    var swSceneInc = Stopwatch.StartNew();
                    lastSceneInc = await _parser.ParseIncrementalAsync(dir, sceneChanged, sceneBaseline);
                    swSceneInc.Stop();
                    sceneIncTimesMs.Add(swSceneInc.Elapsed.TotalMilliseconds);
                }
                var fullAfterScene = await _parser.ParseWorkspaceAsync(dir);
                Assert.Equal(JsonSerializer.Serialize(fullAfterScene), JsonSerializer.Serialize(lastSceneInc!.Result));
                sceneIncTimesMs.Sort();
                var sceneIncMedian = sceneIncTimesMs[sceneIncTimesMs.Count / 2];
                var sceneDurationReductionPct = fullMedian > 0 ? Math.Round((1.0 - (sceneIncMedian / fullMedian)) * 100.0, 2) : 0.0;

                records.Add(new
                {
                    tier = tierName,
                    totalFiles = lastFull.TotalFileCount,
                    scenes = lastFull.Scenes.Count,
                    scripts = lastFull.Scripts.Count,
                    assets = lastFull.Assets.Count,
                    symbols = lastFull.Symbols?.Count ?? 0,
                    references = lastFull.References?.Count ?? 0,
                    dependencies = lastFull.Dependencies.Count,
                    findings = fullHealth.Findings.Count,
                    healthScore = fullHealth.OverallScore,
                    repositoryBytes = repoBytes,
                    datasetHash = lastFull.InputHash,
                    parserVersion = lastFull.ParserVersion,
                    ruleSetVersion = fullHealth.RuleSetVersion,
                    measuredRuns,
                    reparsedFiles = lastInc.ReparsedFileCount,
                    reusedFiles = lastInc.ReusedFileCount,
                    fileReductionPct,
                    fullMedianMs = Math.Round(fullMedian, 2),
                    fullP95Ms = Math.Round(fullP95, 2),
                    incrementalScriptEditMedianMs = Math.Round(incMedian, 2),
                    incrementalScriptEditP95Ms = Math.Round(incP95, 2),
                    scriptEditDurationReductionPct = durationReductionPct,
                    incrementalSceneEditMedianMs = Math.Round(sceneIncMedian, 2),
                    sceneEditDurationReductionPct = sceneDurationReductionPct,
                    normalizedEquivalenceVerified = true,
                    managedHeapDeltaMb = Math.Round(Math.Max(0, memAfter - memBefore) / (1024.0 * 1024.0), 2)
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        if (!string.IsNullOrWhiteSpace(outPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(new
            {
                generatedAtUtc = DateTimeOffset.UtcNow,
                tiers = records
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private void WriteFile(string relativePath, string content)
    {
        var full = Path.Combine(_workspace, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }
}
