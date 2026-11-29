using GodForge.Infrastructure.Analysis;

namespace GodForge.UnitTests.Infrastructure.Analysis;

public sealed class GodotProjectRootDiscoveryTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"godforge-root-test-{Guid.NewGuid():N}");

    public GodotProjectRootDiscoveryTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true);
    }

    private void WriteFile(string relativePath, string content = "")
    {
        var full = Path.Combine(_tempRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    [Fact]
    public void Discover_ProjectAtRepositoryRoot_IsFound()
    {
        WriteFile("project.godot", """
            config_version=5
            [application]
            config/name="Root Game"
            run/main_scene="res://main.tscn"
            config/features=PackedStringArray("4.3")
            """);

        var result = GodotProjectRootDiscovery.Discover(_tempRoot);

        Assert.True(result.HasProject);
        Assert.Equal(string.Empty, result.ProjectRootPath);
        Assert.Equal("project.godot", result.ProjectFilePath);
        Assert.Equal("Root Game", result.ProjectName);
        Assert.Equal("4.3", result.GodotVersion);
        Assert.Equal("res://main.tscn", result.MainScene);
        Assert.False(result.IsAmbiguous);
    }

    [Fact]
    public void Discover_NestedProject_IsFoundRelativeToRepositoryRoot()
    {
        WriteFile("README.md", "# readme");
        WriteFile("game/project.godot", """
            config_version=5
            [application]
            config/name="Nested Game"
            """);

        var result = GodotProjectRootDiscovery.Discover(_tempRoot);

        Assert.True(result.HasProject);
        Assert.Equal("game", result.ProjectRootPath);
        Assert.Equal("game/project.godot", result.ProjectFilePath);
        Assert.Equal("Nested Game", result.ProjectName);
    }

    [Fact]
    public void Discover_MultipleProjectsAtSameDepth_IsAmbiguousAndListsCandidates()
    {
        WriteFile("alpha/project.godot", "config_version=5\n");
        WriteFile("beta/project.godot", "config_version=5\n");

        var result = GodotProjectRootDiscovery.Discover(_tempRoot);

        Assert.True(result.HasProject);
        Assert.True(result.IsAmbiguous);
        Assert.Equal(2, result.CandidateRoots.Count);
        Assert.Contains("alpha", result.CandidateRoots);
        Assert.Contains("beta", result.CandidateRoots);
    }

    [Fact]
    public void Discover_MultipleProjectsAtDifferentDepth_PrefersShallowestWithoutAmbiguity()
    {
        WriteFile("game/project.godot", "config_version=5\n");
        WriteFile("game/examples/demo/project.godot", "config_version=5\n");

        var result = GodotProjectRootDiscovery.Discover(_tempRoot);

        Assert.Equal("game", result.ProjectRootPath);
        Assert.False(result.IsAmbiguous);
        Assert.Equal(2, result.CandidateRoots.Count);
    }

    [Fact]
    public void Discover_NoProject_ReturnsEmptyResult()
    {
        WriteFile("README.md", "# readme");

        var result = GodotProjectRootDiscovery.Discover(_tempRoot);

        Assert.False(result.HasProject);
        Assert.Null(result.ProjectRootPath);
        Assert.Empty(result.CandidateRoots);
    }

    [Fact]
    public void Discover_IgnoresGeneratedAndVendorDirectories()
    {
        WriteFile(".godot/project.godot", "config_version=5\n");
        WriteFile("addons/plugin/project.godot", "config_version=5\n");
        WriteFile("node_modules/pkg/project.godot", "config_version=5\n");

        var result = GodotProjectRootDiscovery.Discover(_tempRoot);

        Assert.False(result.HasProject);
    }

    [Fact]
    public void Discover_ReadsAutoloadNames()
    {
        WriteFile("project.godot", """
            config_version=5
            [autoload]
            GameState="*res://scripts/game_state.gd"
            Audio="*res://scripts/audio.gd"
            """);

        var result = GodotProjectRootDiscovery.Discover(_tempRoot);

        Assert.Contains("GameState", result.AutoloadNames);
        Assert.Contains("Audio", result.AutoloadNames);
    }

    [Fact]
    public void ResolveResPath_RelativeToProjectRoot()
    {
        var resolved = GodotProjectRootDiscovery.ResolveResPath("res://scripts/player.gd", "game");

        Assert.Equal("game/scripts/player.gd", resolved);
    }

    [Fact]
    public void ResolveResPath_RejectsPathEscape()
    {
        Assert.Null(GodotProjectRootDiscovery.ResolveResPath("res://../outside.gd", "game"));
        Assert.Null(GodotProjectRootDiscovery.ResolveResPath("not-res", "game"));
    }

    [Fact]
    public void ToResPath_StripsProjectRootPrefix()
    {
        var res = GodotProjectRootDiscovery.ToResPath("game/scripts/player.gd", "game");

        Assert.Equal("res://scripts/player.gd", res);
    }

    [Fact]
    public void ToResPath_KeepsPathWhenOutsideProjectRoot()
    {
        var res = GodotProjectRootDiscovery.ToResPath("docs/readme.md", "game");

        Assert.Equal("res://docs/readme.md", res);
    }
}
