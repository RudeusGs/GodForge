using System.Diagnostics;
using System.Net;
using System.Text;
using GodForge.Application.Common.Interfaces;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Configuration;
using GodForge.Infrastructure.Git;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace GodForge.UnitTests.Infrastructure.Git;

public sealed class GitWorkspaceServiceTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("169.254.10.20")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("198.18.0.1")]
    [InlineData("203.0.113.10")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("2001:db8::1")]
    public void IsRestrictedAddress_RejectsNonPublicRanges(string value)
    {
        Assert.True(GitWorkspaceService.IsRestrictedAddress(IPAddress.Parse(value)));
    }

    [Theory]
    [InlineData("1.1.1.1")]
    [InlineData("8.8.8.8")]
    [InlineData("2606:4700:4700::1111")]
    public void IsRestrictedAddress_AllowsPublicAddresses(string value)
    {
        Assert.False(GitWorkspaceService.IsRestrictedAddress(IPAddress.Parse(value)));
    }

    [Fact]
    public void IsRestrictedAddress_NormalizesIpv4MappedIpv6()
    {
        Assert.True(GitWorkspaceService.IsRestrictedAddress(IPAddress.Parse("::ffff:127.0.0.1")));
    }

    [Fact]
    public async Task ExceedsNullDelimitedEntryLimitAsync_StopsAfterLimitIsExceeded()
    {
        await using var stream = new MemoryStream("one\0two\0three\0"u8.ToArray());

        var exceeded = await GitWorkspaceService.ExceedsNullDelimitedEntryLimitAsync(stream, 2);

        Assert.True(exceeded);
    }

    [Fact]
    public async Task ExceedsNullDelimitedEntryLimitAsync_AllowsEntriesAtConfiguredLimit()
    {
        await using var stream = new MemoryStream("one\0two\0"u8.ToArray());

        var exceeded = await GitWorkspaceService.ExceedsNullDelimitedEntryLimitAsync(stream, 2);

        Assert.False(exceeded);
    }

    [Fact]
    public void GetNextLimitMonitorInterval_UsesBoundedExponentialBackoff()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), GitWorkspaceService.GetNextLimitMonitorInterval(TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.FromSeconds(20), GitWorkspaceService.GetNextLimitMonitorInterval(TimeSpan.FromSeconds(10)));
        Assert.Equal(TimeSpan.FromSeconds(30), GitWorkspaceService.GetNextLimitMonitorInterval(TimeSpan.FromSeconds(20)));
        Assert.Equal(TimeSpan.FromSeconds(30), GitWorkspaceService.GetNextLimitMonitorInterval(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task SyncAsync_WhenDistributedLockFails_ReleasesRepositoryLockEntry()
    {
        var repositoryLockProvider = new Mock<IRepositoryLockProvider>();
        repositoryLockProvider
            .Setup(provider => provider.AcquireAsync(
                It.IsAny<Guid>(),
                It.IsAny<TimeSpan>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());
        var settings = Options.Create(new RepositoryProcessingSettings
        {
            WorkspaceRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            GitCommandTimeoutSeconds = 30
        });
        var service = new GitWorkspaceService(
            settings,
            repositoryLockProvider.Object,
            NullLogger<GitWorkspaceService>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SyncAsync(
            Guid.NewGuid(),
            "https://github.com/example/repository.git",
            "main",
            CancellationToken.None));

        Assert.Equal(0, GitWorkspaceService.RepositoryLockCount);
        repositoryLockProvider.Verify(
            provider => provider.AcquireAsync(It.IsAny<Guid>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData("http://evil.example.com/repo.git")]
    [InlineData("http://user:pass@localhost:13000/org/repo.git")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    public async Task SyncHostedAsync_RejectsUnpinnedOrCredentialedUrls(string cloneUrl)
    {
        var repositoryLockProvider = new Mock<IRepositoryLockProvider>();
        var settings = Options.Create(new RepositoryProcessingSettings
        {
            WorkspaceRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            GitCommandTimeoutSeconds = 30
        });
        var forgejo = Options.Create(new ForgejoSettings
        {
            Enabled = true,
            BaseUrl = "http://forgejo:3000",
            PublicUrl = "http://localhost:13000",
            AllowLocalHttp = true,
            ApiToken = "test-token"
        });
        var service = new GitWorkspaceService(
            settings,
            repositoryLockProvider.Object,
            NullLogger<GitWorkspaceService>.Instance,
            forgejo);

        await Assert.ThrowsAsync<ArgumentException>(() => service.SyncHostedAsync(
            Guid.NewGuid(),
            cloneUrl,
            "main",
            CancellationToken.None));
    }

    [Theory]
    [InlineData("ref: refs/heads/master\tHEAD\n0123456789abcdef0123456789abcdef01234567\tHEAD\n", "master")]
    [InlineData("ref: refs/heads/release/4.3\tHEAD\r\n", "release/4.3")]
    [InlineData("0123456789abcdef0123456789abcdef01234567\tHEAD\n", null)]
    [InlineData("ref: refs/heads/../escape\tHEAD\n", null)]
    [InlineData("", null)]
    public void ParseRemoteHeadBranch_ResolvesValidSymrefOnly(string lsRemoteOutput, string? expected)
    {
        var actual = GitWorkspaceService.ParseRemoteHeadBranch(lsRemoteOutput);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task CheckLsTreeLongLimitsAsync_RejectsOversizedBlobsAndExcessiveFilesPreCheckout()
    {
        var treeBytes = Encoding.UTF8.GetBytes(
            "100644 blob 0123456789abcdef0123456789abcdef01234567    600\tassets/hero.png\0" +
            "100644 blob 1123456789abcdef0123456789abcdef01234567    500\tassets/boss.png\0");

        await using var withinStream = new MemoryStream(treeBytes);
        Assert.Null(await GitWorkspaceService.CheckLsTreeLongLimitsAsync(withinStream, maximumEntries: 2, maximumBytes: 1100));

        await using var oversizedBytesStream = new MemoryStream(treeBytes);
        var sizeViolation = await GitWorkspaceService.CheckLsTreeLongLimitsAsync(oversizedBytesStream, maximumEntries: 10, maximumBytes: 1000);
        Assert.NotNull(sizeViolation);
        Assert.Contains("size limit", sizeViolation, StringComparison.OrdinalIgnoreCase);

        await using var tooManyFilesStream = new MemoryStream(treeBytes);
        var countViolation = await GitWorkspaceService.CheckLsTreeLongLimitsAsync(tooManyFilesStream, maximumEntries: 1, maximumBytes: 10000);
        Assert.NotNull(countViolation);
        Assert.Contains("file-count limit", countViolation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ParseNullDelimitedChangedPathsAsync_PreservesExactIdentityAndRejectsAmbiguousOrOverflowingInput()
    {
        var validBytes = Encoding.UTF8.GetBytes(
            "scripts/Nhân_Vật.gd\0" +
            "scenes/Màn_Chơi.tscn\0" +
            "scripts/Player.gd\0" +
            "scripts/player.gd\0" +
            " notes/ leading_and_trailing .txt \0");

        await using (var validStream = new MemoryStream(validBytes))
        {
            var paths = await GitWorkspaceService.ParseNullDelimitedChangedPathsAsync(validStream, 100, 1024 * 1024);
            Assert.NotNull(paths);
            Assert.Equal(
                new[]
                {
                    "scripts/Nhân_Vật.gd",
                    "scenes/Màn_Chơi.tscn",
                    "scripts/Player.gd",
                    "scripts/player.gd",
                    " notes/ leading_and_trailing .txt "
                },
                paths);
        }

        // Byte overflow -> null (force full parse)
        await using (var overflowStream = new MemoryStream(validBytes))
        {
            Assert.Null(await GitWorkspaceService.ParseNullDelimitedChangedPathsAsync(overflowStream, 100, validBytes.Length - 1));
        }

        // Path count overflow -> null
        await using (var countOverflowStream = new MemoryStream(validBytes))
        {
            Assert.Null(await GitWorkspaceService.ParseNullDelimitedChangedPathsAsync(countOverflowStream, 2, 1024 * 1024));
        }

        // Incomplete output without trailing NUL -> null
        await using (var truncatedStream = new MemoryStream(Encoding.UTF8.GetBytes("scripts/a.gd\0scripts/b.gd")))
        {
            Assert.Null(await GitWorkspaceService.ParseNullDelimitedChangedPathsAsync(truncatedStream, 100, 1024));
        }

        // Invalid UTF-8 bytes -> null
        await using (var invalidUtf8Stream = new MemoryStream(new byte[] { 0x61, 0xFF, 0xFE, 0x00 }))
        {
            Assert.Null(await GitWorkspaceService.ParseNullDelimitedChangedPathsAsync(invalidUtf8Stream, 100, 1024));
        }

        // Consecutive NULs (empty entry) -> null
        await using (var emptyEntryStream = new MemoryStream(Encoding.UTF8.GetBytes("scripts/a.gd\0\0")))
        {
            Assert.Null(await GitWorkspaceService.ParseNullDelimitedChangedPathsAsync(emptyEntryStream, 100, 1024));
        }

        // Cancellation propagates
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await using var cancelStream = new MemoryStream(validBytes);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            GitWorkspaceService.ParseNullDelimitedChangedPathsAsync(cancelStream, 100, 1024, cts.Token));
    }

    [Fact]
    public async Task RealGit_IncrementalParseMatchesFullParse_WithAccentedNamesRenameDeleteCaseChangeAndOver64KiBPaths()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "godforge-git-inc-" + Guid.NewGuid().ToString("N"));
        var repoDir = Path.Combine(tempRoot, "repo");
        var workspaceRoot = Path.Combine(tempRoot, "workspaces");
        Directory.CreateDirectory(repoDir);
        Directory.CreateDirectory(workspaceRoot);

        try
        {
            await RunRealGitAsync(repoDir, "init", "-b", "main");
            await RunRealGitAsync(repoDir, "config", "user.name", "GodForge Test");
            await RunRealGitAsync(repoDir, "config", "user.email", "test@godforge.local");

            WriteRepoFile(repoDir, "project.godot", """
                config_version=5

                [application]
                config/name="AccentedDefense"
                run/main_scene="res://scenes/Màn_Chơi.tscn"
                """);
            WriteRepoFile(repoDir, "scripts/Nhân_Vật.gd", """
                extends Node2D
                class_name NhanVat
                const HELPER = preload("res://scripts/Helper.gd")
                var hp: int = 100
                func move_hero() -> void:
                    hp -= 1
                """);
            WriteRepoFile(repoDir, "scripts/Helper.gd", """
                extends Node
                func ping() -> int:
                    return 1
                """);
            WriteRepoFile(repoDir, "scripts/Obsolete.gd", """
                extends Node
                func old_fn() -> void:
                    pass
                """);
            WriteRepoFile(repoDir, "scenes/Màn_Chơi.tscn", """
                [gd_scene load_steps=2 format=3]
                [ext_resource type="Script" path="res://scripts/Nhân_Vật.gd" id="1"]
                [node name="Root" type="Node2D"]
                script = ExtResource("1")
                """);
            WriteRepoFile(repoDir, "scenes/Arena.tscn", """
                [gd_scene load_steps=2 format=3]
                [ext_resource type="Script" path="res://scripts/Helper.gd" id="1"]
                [node name="Arena" type="Node2D"]
                script = ExtResource("1")
                """);

            await RunRealGitAsync(repoDir, "add", "-A");
            await RunRealGitAsync(repoDir, "commit", "-m", "Commit 1");
            var sha1 = (await RunRealGitAsync(repoDir, "rev-parse", "HEAD")).Trim();

            var settings = Options.Create(new RepositoryProcessingSettings
            {
                WorkspaceRoot = workspaceRoot,
                GitCommandTimeoutSeconds = 30,
                MaxFiles = 5000,
                MaxRepositoryBytes = 50 * 1024 * 1024,
                MaxTextFileBytes = 512 * 1024
            });
            var parser = new GodotParserEngine(settings);
            var healthEngine = new DeterministicHealthEngine();
            var clock = new FixedClock();
            var graphBuilder = new DependencyGraphBuilder(settings, clock);
            var lockProvider = CreateNoopLockProvider();
            var service = new GitWorkspaceService(settings, lockProvider.Object, NullLogger<GitWorkspaceService>.Instance);

            var baseline = await parser.ParseWorkspaceAsync(repoDir);

            // Commit 2: modify Nhân_Vật.gd, rename Arena.tscn -> Đấu_Trường.tscn, delete Obsolete.gd, case-change Helper.gd -> helper.gd
            WriteRepoFile(repoDir, "scripts/Nhân_Vật.gd", """
                extends Node2D
                class_name NhanVat
                const HELPER = preload("res://scripts/helper.gd")
                var hp: int = 200
                func move_hero() -> void:
                    hp -= 2
                """);
            await RunRealGitAsync(repoDir, "mv", "scenes/Arena.tscn", "scenes/Đấu_Trường.tscn");
            await RunRealGitAsync(repoDir, "rm", "scripts/Obsolete.gd");
            await RunRealGitAsync(repoDir, "mv", "scripts/Helper.gd", "scripts/helper_tmp.gd");
            await RunRealGitAsync(repoDir, "mv", "scripts/helper_tmp.gd", "scripts/helper.gd");
            WriteRepoFile(repoDir, "scenes/Đấu_Trường.tscn", """
                [gd_scene load_steps=2 format=3]
                [ext_resource type="Script" path="res://scripts/helper.gd" id="1"]
                [node name="DauTruong" type="Node2D"]
                script = ExtResource("1")
                """);

            await RunRealGitAsync(repoDir, "add", "-A");
            await RunRealGitAsync(repoDir, "commit", "-m", "Commit 2");
            var sha2 = (await RunRealGitAsync(repoDir, "rev-parse", "HEAD")).Trim();

            var changedPaths = await service.ReadChangedPathsAsync(repoDir, sha1, sha2, CancellationToken.None);
            Assert.NotNull(changedPaths);
            Assert.Contains("scripts/Nhân_Vật.gd", changedPaths);
            Assert.Contains("scenes/Arena.tscn", changedPaths);
            Assert.Contains("scenes/Đấu_Trường.tscn", changedPaths);
            Assert.Contains("scripts/Obsolete.gd", changedPaths);
            Assert.Contains("scripts/Helper.gd", changedPaths);
            Assert.Contains("scripts/helper.gd", changedPaths);

            var incremental = await parser.ParseIncrementalAsync(repoDir, changedPaths.ToHashSet(StringComparer.Ordinal), baseline);
            var full = await parser.ParseWorkspaceAsync(repoDir);

            Assert.Equal("incremental", incremental.ExecutionMode);
            AssertEquivalentParseResults(full, incremental.Result, healthEngine, graphBuilder, repoDir);

            // Commit 3: >64 KiB of changed paths in a single Git diff
            const int bulkCount = 1100;
            for (var i = 0; i < bulkCount; i++)
            {
                WriteRepoFile(repoDir, $"notes/very_long_directory_segment_for_overflow_verification/item_{i:D4}_Nhân_Vật.txt", $"v{i}");
            }
            await RunRealGitAsync(repoDir, "add", "-A");
            await RunRealGitAsync(repoDir, "commit", "-m", "Commit 3 >64KiB paths");
            var sha3 = (await RunRealGitAsync(repoDir, "rev-parse", "HEAD")).Trim();

            var largeChangedPaths = await service.ReadChangedPathsAsync(repoDir, sha2, sha3, CancellationToken.None);
            Assert.NotNull(largeChangedPaths);
            Assert.Equal(bulkCount, largeChangedPaths.Count);
            Assert.True(largeChangedPaths.Sum(p => Encoding.UTF8.GetByteCount(p) + 1) > 64 * 1024);

            var largeInc = await parser.ParseIncrementalAsync(repoDir, largeChangedPaths.ToHashSet(StringComparer.Ordinal), full);
            var largeFull = await parser.ParseWorkspaceAsync(repoDir);
            Assert.Equal("incremental", largeInc.ExecutionMode);
            AssertEquivalentParseResults(largeFull, largeInc.Result, healthEngine, graphBuilder, repoDir);

            // Overflow beyond explicit cap returns null so caller forces full parse
            var overflowed = await service.ReadChangedPathsAsync(repoDir, sha2, sha3, CancellationToken.None, maximumBytesOverride: 32 * 1024);
            Assert.Null(overflowed);
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task PrepareLocalWorktreeAsync_KeepsOverlappingShasIsolatedThroughAllReadersAndCleansUp()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "godforge-git-wt-" + Guid.NewGuid().ToString("N"));
        var repoDir = Path.Combine(tempRoot, "repo");
        var workspaceRoot = Path.Combine(tempRoot, "workspaces");
        Directory.CreateDirectory(repoDir);
        Directory.CreateDirectory(workspaceRoot);

        try
        {
            await RunRealGitAsync(repoDir, "init", "-b", "main");
            await RunRealGitAsync(repoDir, "config", "user.name", "GodForge Test");
            await RunRealGitAsync(repoDir, "config", "user.email", "test@godforge.local");

            WriteRepoFile(repoDir, "project.godot", "config_version=5\n\n[application]\nconfig/name=\"OverlapA\"\n");
            WriteRepoFile(repoDir, "scripts/OnlyInA.gd", "extends Node\nfunc alpha() -> void:\n\tpass\n");
            WriteRepoFile(repoDir, "scenes/Main.tscn", "[gd_scene load_steps=2 format=3]\n[ext_resource type=\"Script\" path=\"res://scripts/OnlyInA.gd\" id=\"1\"]\n[node name=\"Root\" type=\"Node\"]\nscript = ExtResource(\"1\")\n");
            await RunRealGitAsync(repoDir, "add", "-A");
            await RunRealGitAsync(repoDir, "commit", "-m", "Commit A");
            var shaA = (await RunRealGitAsync(repoDir, "rev-parse", "HEAD")).Trim();

            await RunRealGitAsync(repoDir, "rm", "scripts/OnlyInA.gd");
            WriteRepoFile(repoDir, "project.godot", "config_version=5\n\n[application]\nconfig/name=\"OverlapB\"\n");
            WriteRepoFile(repoDir, "scripts/OnlyInB.gd", "extends Node\nfunc beta() -> void:\n\tpass\n");
            WriteRepoFile(repoDir, "scenes/Main.tscn", "[gd_scene load_steps=2 format=3]\n[ext_resource type=\"Script\" path=\"res://scripts/OnlyInB.gd\" id=\"1\"]\n[node name=\"Root\" type=\"Node\"]\nscript = ExtResource(\"1\")\n");
            await RunRealGitAsync(repoDir, "add", "-A");
            await RunRealGitAsync(repoDir, "commit", "-m", "Commit B");
            var shaB = (await RunRealGitAsync(repoDir, "rev-parse", "HEAD")).Trim();

            var settings = Options.Create(new RepositoryProcessingSettings
            {
                WorkspaceRoot = workspaceRoot,
                GitCommandTimeoutSeconds = 30,
                MaxFiles = 1000,
                MaxRepositoryBytes = 50 * 1024 * 1024,
                MaxTextFileBytes = 512 * 1024
            });
            var service = new GitWorkspaceService(settings, CreateNoopLockProvider().Object, NullLogger<GitWorkspaceService>.Instance);
            var deterministicAnalyzer = new DeterministicProjectAnalyzer(settings);
            var redactor = new Mock<ISecretRedactor>();
            redactor.Setup(r => r.Redact(It.IsAny<string>())).Returns<string>(s => s);
            var contextBuilder = new RepositoryContextBuilder(settings, redactor.Object);
            var parser = new GodotParserEngine(settings);
            var graphBuilder = new DependencyGraphBuilder(settings, new FixedClock());

            var repoId = Guid.NewGuid();
            string pathA;
            string pathB;

            await using (var syncA = await service.PrepareLocalWorktreeAsync(repoId, repoDir, "main", shaA, null, CancellationToken.None))
            {
                pathA = syncA.WorkspacePath;
                // Overlapping second sync for SHA B on the same repository while SHA A is mid-analysis!
                await using (var syncB = await service.PrepareLocalWorktreeAsync(repoId, repoDir, "main", shaB, shaA, CancellationToken.None))
                {
                    pathB = syncB.WorkspacePath;
                    Assert.NotEqual(pathA, pathB);

                    // Run all readers across BOTH worktrees concurrently
                    var taskA = Task.Run(async () =>
                    {
                        var head = (await RunRealGitAsync(syncA.WorkspacePath, "rev-parse", "HEAD")).Trim();
                        var det = await deterministicAnalyzer.AnalyzeAsync(syncA.WorkspacePath);
                        var ctx = await contextBuilder.BuildAsync(syncA.WorkspacePath);
                        var parsed = await parser.ParseWorkspaceAsync(syncA.WorkspacePath);
                        var graph = await graphBuilder.BuildAsync(Guid.NewGuid(), repoId, Guid.NewGuid(), Guid.NewGuid(), syncA.WorkspacePath);
                        return (head, det, ctx, parsed, graph);
                    });

                    var taskB = Task.Run(async () =>
                    {
                        var head = (await RunRealGitAsync(syncB.WorkspacePath, "rev-parse", "HEAD")).Trim();
                        var det = await deterministicAnalyzer.AnalyzeAsync(syncB.WorkspacePath);
                        var ctx = await contextBuilder.BuildAsync(syncB.WorkspacePath);
                        var parsed = await parser.ParseWorkspaceAsync(syncB.WorkspacePath);
                        var graph = await graphBuilder.BuildAsync(Guid.NewGuid(), repoId, Guid.NewGuid(), Guid.NewGuid(), syncB.WorkspacePath);
                        return (head, det, ctx, parsed, graph);
                    });

                    var resA = await taskA;
                    var resB = await taskB;

                    Assert.Equal(shaA, resA.head);
                    Assert.Equal("OverlapA", resA.parsed.ProjectName);
                    Assert.Contains("scripts/OnlyInA.gd", resA.ctx.IncludedPaths);
                    Assert.DoesNotContain("scripts/OnlyInB.gd", resA.ctx.IncludedPaths);
                    Assert.Single(resA.parsed.Scripts, s => s.FilePath == "scripts/OnlyInA.gd");
                    Assert.Contains(resA.graph.Nodes, n => n.NodeKey == "res://scripts/OnlyInA.gd");

                    Assert.Equal(shaB, resB.head);
                    Assert.Equal("OverlapB", resB.parsed.ProjectName);
                    Assert.Contains("scripts/OnlyInB.gd", resB.ctx.IncludedPaths);
                    Assert.DoesNotContain("scripts/OnlyInA.gd", resB.ctx.IncludedPaths);
                    Assert.Single(resB.parsed.Scripts, s => s.FilePath == "scripts/OnlyInB.gd");
                    Assert.Contains(resB.graph.Nodes, n => n.NodeKey == "res://scripts/OnlyInB.gd");
                }

                Assert.False(Directory.Exists(pathB));
                Assert.True(Directory.Exists(pathA));
            }

            Assert.False(Directory.Exists(pathA));
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    private static void AssertEquivalentParseResults(
        GodForge.Application.Common.Models.Analysis.GodotParseResult full,
        GodForge.Application.Common.Models.Analysis.GodotParseResult inc,
        DeterministicHealthEngine healthEngine,
        DependencyGraphBuilder graphBuilder,
        string workspacePath)
    {
        Assert.Equal(full.InputHash, inc.InputHash);
        Assert.Equal(full.TotalFileCount, inc.TotalFileCount);
        Assert.Equal(full.ValidationStatus, inc.ValidationStatus);
        Assert.Equal(
            full.Scenes.Select(s => $"{s.FilePath}|{s.FileHash}|{s.RootNodeName}|{s.Nodes.Count}|{s.Connections.Count}"),
            inc.Scenes.Select(s => $"{s.FilePath}|{s.FileHash}|{s.RootNodeName}|{s.Nodes.Count}|{s.Connections.Count}"));
        Assert.Equal(
            full.Scripts.Select(s => $"{s.FilePath}|{s.FileHash}|{s.ClassName}"),
            inc.Scripts.Select(s => $"{s.FilePath}|{s.FileHash}|{s.ClassName}"));
        Assert.Equal(
            full.Dependencies.Select(d => $"{d.SourcePath}|{d.TargetPath}|{d.Relation}|{d.IsMissing}"),
            inc.Dependencies.Select(d => $"{d.SourcePath}|{d.TargetPath}|{d.Relation}|{d.IsMissing}"));
        Assert.Equal(
            (full.References ?? []).Select(r => $"{r.SourceFilePath}|{r.Range}|{r.ReferenceKind}|{r.ResolutionStatus}|{r.TargetFilePath}|{r.TargetName}").OrderBy(x => x, StringComparer.Ordinal),
            (inc.References ?? []).Select(r => $"{r.SourceFilePath}|{r.Range}|{r.ReferenceKind}|{r.ResolutionStatus}|{r.TargetFilePath}|{r.TargetName}").OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(
            full.Diagnostics.Select(d => $"{d.Code}|{d.FilePath}|{d.Severity}|{d.Message}"),
            inc.Diagnostics.Select(d => $"{d.Code}|{d.FilePath}|{d.Severity}|{d.Message}"));

        var graph = graphBuilder.BuildAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), workspacePath).GetAwaiter().GetResult();
        var adjacency = graph.Edges
            .GroupBy(e => e.SourceNodeKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.TargetNodeKey).ToList(), StringComparer.OrdinalIgnoreCase);
        var cycles = DependencyGraphBuilder.DetectCycles(graph.Nodes.Select(n => n.NodeKey).ToList(), adjacency);
        var fullHealth = healthEngine.Evaluate(full, graph.Snapshot.CycleCount, cycles, new HashSet<string>(StringComparer.Ordinal));
        var incHealth = healthEngine.Evaluate(inc, graph.Snapshot.CycleCount, cycles, new HashSet<string>(StringComparer.Ordinal));
        Assert.Equal(fullHealth.OverallScore, incHealth.OverallScore);
        Assert.Equal(
            fullHealth.Findings.Select(f => $"{f.RuleCode}|{f.FilePath}|{f.Severity}|{f.StableFindingKey}").OrderBy(x => x, StringComparer.Ordinal),
            incHealth.Findings.Select(f => $"{f.RuleCode}|{f.FilePath}|{f.Severity}|{f.StableFindingKey}").OrderBy(x => x, StringComparer.Ordinal));
    }

    private static Mock<IRepositoryLockProvider> CreateNoopLockProvider()
    {
        var mock = new Mock<IRepositoryLockProvider>();
        mock.Setup(p => p.AcquireAsync(It.IsAny<Guid>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NoopAsyncDisposable());
        return mock;
    }

    private static void WriteRepoFile(string repoDir, string relativePath, string content)
    {
        var fullPath = Path.Combine(repoDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static async Task<string> RunRealGitAsync(string workingDir, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Unable to start git.");
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed ({process.ExitCode}): {stderr}");
        return stdout;
    }

    private static void CleanupDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            }
            Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    private sealed class NoopAsyncDisposable : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    }
}
