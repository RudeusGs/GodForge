using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Application.Features.Intelligence.Queries;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Metadata;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Auditing;
using GodForge.Infrastructure.Persistence;
using GodForge.Infrastructure.Persistence.Repositories;
using GodForge.Infrastructure.Reports;
using GodForge.Infrastructure.Security;
using GodForge.IntegrationTests.Persistence;
using GodForge.Worker.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace GodForge.IntegrationTests.Intelligence;

[Collection(PostgresPersistenceCollection.CollectionName)]
public sealed class ExplorationAndAiExportPostgresTests(
    PostgresPersistenceFixture fixture,
    ITestOutputHelper output)
{
    private readonly DateTimeOffset _now = new(2026, 12, 1, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task QueryFilteredGraph_IndependentSourceTargetTypes_PreservesSceneAndGdScriptAcross1050Nodes()
    {
        var env = await SeedProjectAsync();
        var sha = new string('a', 40);

        await using var ctx = fixture.CreateContext();
        var (repo, snap, run, meta, graph) = SeedAnalysisScaffold(ctx, env.ProjectId, sha, 1052, 502, 0);

        // 1,050 alphabetical distractors ("a/Noise/...") that would bury late items if pagination happened BEFORE filtering!
        for (var i = 0; i < 1050; i++)
        {
            var p = $"a/Noise/script_{i:D4}.gd";
            ctx.Add(DependencyGraphNode.Create(graph.Id, $"res://{p}", "script", p, $"script_{i:D4}.gd", "{\"inDegree\":0,\"outDegree\":0}"));
        }

        // Target pair sorting LAST ("z/Target/...")
        const string scenePath = "z/Target/main.tscn";
        const string scriptPath = "z/Target/hero.gd";
        ctx.Add(DependencyGraphNode.Create(graph.Id, $"res://{scenePath}", "scene", scenePath, "main.tscn", "{\"inDegree\":0,\"outDegree\":1}"));
        ctx.Add(DependencyGraphNode.Create(graph.Id, $"res://{scriptPath}", "script", scriptPath, "hero.gd", "{\"inDegree\":1,\"outDegree\":0}"));
        ctx.Add(DependencyGraphEdge.Create(graph.Id, $"res://{scenePath}", $"res://{scriptPath}", "attaches", 1m));

        // Additional noise edges between scripts (should NOT match Source=scene, Target=gdscript, Relation=attaches)
        for (var i = 0; i < 500; i++)
        {
            ctx.Add(DependencyGraphEdge.Create(graph.Id, $"res://a/Noise/script_{i:D4}.gd", $"res://a/Noise/script_{(i + 1):D4}.gd", "preload", 1m));
        }

        await ctx.SaveChangesAsync();

        var store = new ProjectIntelligenceStore(ctx);
        var result = await store.QueryFilteredGraphAsync(env.ProjectId, new FilteredGraphFilterSpec
        {
            CommitSha = sha,
            SourceNodeTypes = [GraphNodeSubtypes.Scene],
            TargetNodeTypes = [GraphNodeSubtypes.GdScript],
            FileRelationKinds = ["attaches"],
            Page = 1,
            PageSize = 50
        });

        Assert.NotNull(result);
        Assert.Equal(1052, result!.TotalIndexedNodes);
        Assert.Equal(1, result.TotalMatchingRelationships);
        Assert.Equal(1, result.DisplayedRelationships);
        Assert.Equal(0, result.HiddenMatchingRelationships);
        Assert.Equal(2, result.TotalMatchingNodes);
        Assert.Contains(result.Nodes, n => n.NodeSubtype == GraphNodeSubtypes.Scene && n.FilePath == scenePath);
        Assert.Contains(result.Nodes, n => n.NodeSubtype == GraphNodeSubtypes.GdScript && n.FilePath == scriptPath);
        var edge = Assert.Single(result.Edges);
        Assert.Equal($"res://{scenePath}", edge.SourceNodeKey);
        Assert.Equal($"res://{scriptPath}", edge.TargetNodeKey);
        Assert.Equal("attaches", edge.RelationKind);
    }

    [Fact]
    public async Task MatrixAndPathFinder_StrictlySeparateMetricsAndHandleCyclesAndReversePaths()
    {
        var env = await SeedProjectAsync();
        var sha = new string('b', 40);

        await using var ctx = fixture.CreateContext();
        var (repo, snap, _, meta, graph) = SeedAnalysisScaffold(ctx, env.ProjectId, sha, 4, 4, 1);

        // Modules: combat -> player -> inventory -> combat (cycle) + isolated ui
        const string combatFile = "combat/attack.gd";
        const string playerFile = "player/hero.gd";
        const string invFile = "inventory/bag.gd";
        const string uiFile = "ui/hud.tscn";

        ctx.AddRange(
            DependencyGraphNode.Create(graph.Id, $"res://{combatFile}", "script", combatFile, "attack.gd", "{\"inDegree\":1,\"outDegree\":1,\"inCycle\":true}"),
            DependencyGraphNode.Create(graph.Id, $"res://{playerFile}", "script", playerFile, "hero.gd", "{\"inDegree\":1,\"outDegree\":1,\"inCycle\":true}"),
            DependencyGraphNode.Create(graph.Id, $"res://{invFile}", "script", invFile, "bag.gd", "{\"inDegree\":1,\"outDegree\":1,\"inCycle\":true}"),
            DependencyGraphNode.Create(graph.Id, $"res://{uiFile}", "scene", uiFile, "hud.tscn", "{\"inDegree\":0,\"outDegree\":0,\"inCycle\":false}"));

        ctx.AddRange(
            DependencyGraphEdge.Create(graph.Id, $"res://{combatFile}", $"res://{playerFile}", "references", 1m),
            DependencyGraphEdge.Create(graph.Id, $"res://{playerFile}", $"res://{invFile}", "references", 1m),
            DependencyGraphEdge.Create(graph.Id, $"res://{invFile}", $"res://{combatFile}", "references", 1m));

        ctx.AddRange(
            CodeModule.Create(repo.Id, snap.Id, meta.Id, "combat", "Combat", "directory_structure", 1, 0, 1, 0, 0, 1, 4, ""),
            CodeModule.Create(repo.Id, snap.Id, meta.Id, "player", "Player", "directory_structure", 1, 0, 1, 0, 0, 2, 1, ""),
            CodeModule.Create(repo.Id, snap.Id, meta.Id, "inventory", "Inventory", "directory_structure", 1, 0, 1, 0, 0, 1, 1, ""),
            CodeModule.Create(repo.Id, snap.Id, meta.Id, "ui", "UI", "directory_structure", 1, 1, 0, 0, 0, 0, 0, ""));

        ctx.AddRange(
            CodeSymbol.Create(repo.Id, snap.Id, meta.Id, "sym-atk", combatFile, "", CodeSymbolKinds.Method, "strike", "attack.strike", null, "root", null, null, 1, 1, 1, 7, 1, 1, 1, 7, true, null, "combat", "1.0"),
            CodeSymbol.Create(repo.Id, snap.Id, meta.Id, "sym-hp", playerFile, "", CodeSymbolKinds.MemberVariable, "hp", "hero.hp", null, "root", null, null, 2, 1, 2, 3, 2, 1, 2, 3, true, null, "player", "1.0"),
            CodeSymbol.Create(repo.Id, snap.Id, meta.Id, "sym-hit", playerFile, "", CodeSymbolKinds.Method, "take_hit", "hero.take_hit", null, "root", null, null, 5, 1, 5, 9, 5, 1, 5, 9, true, null, "player", "1.0"),
            CodeSymbol.Create(repo.Id, snap.Id, meta.Id, "sym-use", invFile, "", CodeSymbolKinds.Method, "use_item", "bag.use_item", null, "root", null, null, 3, 1, 3, 9, 3, 1, 3, 9, true, null, "inventory", "1.0"));

        // Distinct symbol ref kinds: 1 method_call, 1 property_read, 1 property_write, 1 property_read_write (MUST NOT double-count!)
        ctx.AddRange(
            CodeReference.Create(repo.Id, snap.Id, meta.Id, "r1", combatFile, "sym-atk", "sym-hit", playerFile, "take_hit", CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, null, 1, 10, 1, 10, 9, 10, 1, 10, 9, "combat", "1.0"),
            CodeReference.Create(repo.Id, snap.Id, meta.Id, "r2", combatFile, "sym-atk", "sym-hp", playerFile, "hp", CodeReferenceKinds.PropertyRead, CodeResolutionStatuses.Resolved, null, 1, 11, 1, 11, 3, 11, 1, 11, 3, "combat", "1.0"),
            CodeReference.Create(repo.Id, snap.Id, meta.Id, "r3", combatFile, "sym-atk", "sym-hp", playerFile, "hp", CodeReferenceKinds.PropertyWrite, CodeResolutionStatuses.Resolved, null, 1, 12, 1, 12, 3, 12, 1, 12, 3, "combat", "1.0"),
            CodeReference.Create(repo.Id, snap.Id, meta.Id, "r4", combatFile, "sym-atk", "sym-hp", playerFile, "hp", CodeReferenceKinds.PropertyReadWrite, CodeResolutionStatuses.Resolved, null, 1, 13, 1, 13, 3, 13, 1, 13, 3, "combat", "1.0"));

        await ctx.SaveChangesAsync();
        var store = new ProjectIntelligenceStore(ctx);

        // 1) DSM strict metric separation
        var fileMatrix = await store.GetDependencyMatrixAsync(env.ProjectId, sha, MatrixMetrics.FileDependencies, null, null, null, "name", 1, 20);
        Assert.NotNull(fileMatrix);
        var cpFile = Assert.Single(fileMatrix!.Cells, c => c.SourceModuleKey == "combat" && c.TargetModuleKey == "player");
        Assert.Equal(1, cpFile.PrimaryCount);

        var symMatrix = await store.GetDependencyMatrixAsync(env.ProjectId, sha, MatrixMetrics.SymbolReferences, null, null, null, "name", 1, 20);
        var cpSym = Assert.Single(symMatrix!.Cells, c => c.SourceModuleKey == "combat" && c.TargetModuleKey == "player");
        Assert.Equal(4, cpSym.PrimaryCount);

        var readMatrix = await store.GetDependencyMatrixAsync(env.ProjectId, sha, MatrixMetrics.PropertyReads, null, null, null, "name", 1, 20);
        Assert.Equal(1, Assert.Single(readMatrix!.Cells, c => c.SourceModuleKey == "combat" && c.TargetModuleKey == "player").PrimaryCount);

        var rwMatrix = await store.GetDependencyMatrixAsync(env.ProjectId, sha, MatrixMetrics.PropertyReadWrite, null, null, null, "name", 1, 20);
        Assert.Equal(1, Assert.Single(rwMatrix!.Cells, c => c.SourceModuleKey == "combat" && c.TargetModuleKey == "player").PrimaryCount);

        // 2) Path finder: 2-hop directed path + reverse path + unreachable not_found
        var pathRes = await store.FindDependencyPathsAsync(env.ProjectId, sha, "file", combatFile, "file", invFile, 6, 5, includeReverse: true, null, true);
        Assert.NotNull(pathRes);
        Assert.Equal("found", pathRes!.Status);
        Assert.Equal(2, pathRes.Paths[0].Hops); // combat -> player -> inventory
        Assert.NotEmpty(pathRes.ReversePaths);
        Assert.Equal(1, pathRes.ReversePaths[0].Hops); // inventory -> combat

        var unreachable = await store.FindDependencyPathsAsync(env.ProjectId, sha, "file", combatFile, "file", uiFile, 6, 5, includeReverse: false, null, true);
        Assert.Equal("not_found", unreachable!.Status);

        // 3) Summary & Hotspots (cycles detected, factual disclaimer present)
        var summary = await store.GetArchitectureSummaryAsync(env.ProjectId, sha);
        Assert.NotNull(summary);
        Assert.Equal(4, summary!.Stats.IndexedFiles);
        Assert.Equal(1, summary.Stats.CycleCount);
        Assert.Single(summary.CircularDependencyGroups);

        var hotspots = await store.GetArchitectureHotspotsAsync(env.ProjectId, sha, 10, null);
        Assert.NotNull(hotspots);
        Assert.Contains("factual", hotspots!.ObservationDisclaimer, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(hotspots.CircularDependencyModules);
    }

    [Fact]
    public async Task AiContextExport_1000Files_JsonXmlEquivalenceValidZipPackAndBenchmark()
    {
        var env = await SeedProjectAsync();
        var sha = new string('c', 40);

        await using var ctx = fixture.CreateContext();
        var (repo, snap, _, meta, graph) = SeedAnalysisScaffold(ctx, env.ProjectId, sha, 1000, 999, 0);

        const int fileCount = 1000;
        const int moduleCount = 20;
        for (var m = 0; m < moduleCount; m++)
        {
            var modKey = $"mod_{m:D2}";
            ctx.Add(CodeModule.Create(repo.Id, snap.Id, meta.Id, modKey, $"Module {m:D2}", "directory_structure", 50, 0, 50, 0, 0, 50, 50, ""));
            if (m + 1 < moduleCount)
                ctx.Add(CodeModuleEdge.Create(repo.Id, snap.Id, meta.Id, modKey, $"mod_{(m + 1):D2}", "method_call", 10, 1));
        }

        for (var i = 0; i < fileCount; i++)
        {
            var modKey = $"mod_{(i / 50):D2}";
            var path = $"{modKey}/script_{i:D4}.gd";
            ctx.Add(DependencyGraphNode.Create(graph.Id, $"res://{path}", "script", path, $"script_{i:D4}.gd", "{\"inDegree\":1,\"outDegree\":1}"));
            ctx.Add(CodeSymbol.Create(repo.Id, snap.Id, meta.Id, $"sym-{i:D4}", path, "", CodeSymbolKinds.Function, $"fn_{i:D4}", $"{modKey}.fn_{i:D4}", null, "root", null, $"func fn_{i:D4}()", 1, 1, 1, 10, 1, 6, 1, 13, true, null, modKey, "1.0"));
            if (i + 1 < fileCount)
            {
                var nextMod = $"mod_{((i + 1) / 50):D2}";
                var nextPath = $"{nextMod}/script_{(i + 1):D4}.gd";
                ctx.Add(DependencyGraphEdge.Create(graph.Id, $"res://{path}", $"res://{nextPath}", "preload", 1m));
                ctx.Add(CodeReference.Create(repo.Id, snap.Id, meta.Id, $"ref-{i:D4}", path, $"sym-{i:D4}", $"sym-{(i + 1):D4}", nextPath, $"fn_{(i + 1):D4}", CodeReferenceKinds.MethodCall, CodeResolutionStatuses.Resolved, null, 1, 2, 1, 2, 10, 2, 1, 2, 10, modKey, "1.0"));
            }
        }
        await ctx.SaveChangesAsync();

        var store = new ProjectIntelligenceStore(ctx);
        var aiRepo = new AiAnalysisRepository(ctx);
        var generator = new AiContextExportGenerator(ctx, store, store, aiRepo, new SecretRedactor(), new FixedClock(_now));

        var baseReq = new AiContextExportRequest
        {
            CommitSha = sha,
            Scope = "full_project",
            Preset = "compact",
            OutputLocale = "en-US"
        };

        // Benchmark JSON (1,000 files)
        var swJson = Stopwatch.StartNew();
        var jsonArtifact = await generator.GenerateToTempFileAsync(env.ProjectId, Guid.NewGuid(), env.OwnerId, baseReq with { Format = "json" }, null);
        swJson.Stop();

        // Benchmark XML (1,000 files)
        var swXml = Stopwatch.StartNew();
        var xmlArtifact = await generator.GenerateToTempFileAsync(env.ProjectId, Guid.NewGuid(), env.OwnerId, baseReq with { Format = "xml" }, null);
        swXml.Stop();

        // Benchmark Markdown (1,000 files)
        var swMd = Stopwatch.StartNew();
        var mdArtifact = await generator.GenerateToTempFileAsync(env.ProjectId, Guid.NewGuid(), env.OwnerId, baseReq with { Format = "markdown" }, null);
        swMd.Stop();

        // Benchmark Structured ZIP Context Pack (1,000 files)
        var swZip = Stopwatch.StartNew();
        var zipArtifact = await generator.GenerateToTempFileAsync(env.ProjectId, Guid.NewGuid(), env.OwnerId, baseReq with { Format = "zip" }, null);
        swZip.Stop();

        var jsonBytes = new FileInfo(jsonArtifact.TempFilePath).Length;
        var xmlBytes = new FileInfo(xmlArtifact.TempFilePath).Length;
        var mdBytes = new FileInfo(mdArtifact.TempFilePath).Length;
        var zipBytes = new FileInfo(zipArtifact.TempFilePath).Length;
        output.WriteLine($"[BENCHMARK 1,000 files] JSON: {swJson.ElapsedMilliseconds}ms ({jsonBytes} B) | XML: {swXml.ElapsedMilliseconds}ms ({xmlBytes} B) | MD: {swMd.ElapsedMilliseconds}ms ({mdBytes} B) | ZIP: {swZip.ElapsedMilliseconds}ms ({zipBytes} B)");

        try
        {
            // Verify JSON & XML 100% semantic equivalence
            using var jsonDoc = JsonDocument.Parse(await File.ReadAllTextAsync(jsonArtifact.TempFilePath));
            var xmlDoc = XDocument.Parse(await File.ReadAllTextAsync(xmlArtifact.TempFilePath));

            Assert.Equal("1.0", jsonDoc.RootElement.GetProperty("schemaVersion").GetString());
            Assert.Equal("1.0", xmlDoc.Root!.Attribute("schemaVersion")?.Value);
            Assert.Equal(sha, jsonDoc.RootElement.GetProperty("provenance").GetProperty("commitSha").GetString());
            Assert.Equal(sha, xmlDoc.Root.Element("provenance")!.Element("commitSha")!.Value);

            var jsonNodeCount = jsonDoc.RootElement.GetProperty("graphNodes").GetArrayLength();
            var xmlNodeCount = xmlDoc.Root.Element("graphNodes")!.Elements("item").Count();
            Assert.Equal(1000, jsonNodeCount);
            Assert.Equal(jsonNodeCount, xmlNodeCount);

            var jsonSymCount = jsonDoc.RootElement.GetProperty("symbols").GetArrayLength();
            var xmlSymCount = xmlDoc.Root.Element("symbols")!.Elements("item").Count();
            Assert.Equal(1000, jsonSymCount);
            Assert.Equal(jsonSymCount, xmlSymCount);

            var jsonCompleteness = jsonDoc.RootElement.GetProperty("completeness").GetProperty("status").GetString();
            var xmlCompleteness = xmlDoc.Root.Element("completeness")!.Element("status")!.Value;
            Assert.Equal("complete_for_indexed_scope", jsonCompleteness);
            Assert.Equal(jsonCompleteness, xmlCompleteness);

            // Verify Markdown is readable and mentions commit + stats
            var mdText = await File.ReadAllTextAsync(mdArtifact.TempFilePath);
            Assert.Contains(sha, mdText);
            Assert.Contains("# GodForge Architecture Context Export", mdText);

            // Verify ZIP Context Pack files & SHA-256 checksums in manifest.json
            using var zip = ZipFile.OpenRead(zipArtifact.TempFilePath);
            var entryNames = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("manifest.json", entryNames);
            Assert.Contains("README.md", entryNames);
            Assert.Contains("architecture.json", entryNames);
            Assert.Contains("dependency-graph.json", entryNames);
            Assert.Contains("symbols.jsonl", entryNames);
            Assert.Contains("references.jsonl", entryNames);
            Assert.Contains("modules/mod_00.json", entryNames);

            using var manifestStream = zip.GetEntry("manifest.json")!.Open();
            using var manifestDoc = await JsonDocument.ParseAsync(manifestStream);
            foreach (var fileEntry in manifestDoc.RootElement.GetProperty("files").EnumerateArray())
            {
                var path = fileEntry.GetProperty("path").GetString()!;
                var expectedSha = fileEntry.GetProperty("sha256").GetString()!;
                var ze = zip.GetEntry(path);
                Assert.NotNull(ze);
                await using var zs = ze!.Open();
                var actualSha = Convert.ToHexString(await SHA256.HashDataAsync(zs)).ToLowerInvariant();
                Assert.Equal(expectedSha, actualSha);
            }
        }
        finally
        {
            foreach (var p in new[] { jsonArtifact.TempFilePath, xmlArtifact.TempFilePath, mdArtifact.TempFilePath, zipArtifact.TempFilePath })
                if (File.Exists(p)) File.Delete(p);
        }
    }

    [Fact]
    public async Task WorkerAndReportIsolation_RevokedPermissionBlocksPublishAndReportsListExcludesAiExports()
    {
        var env = await SeedProjectAsync();
        var sha = new string('e', 40);

        await using var ctx = fixture.CreateContext();
        var (repo, _, _, _, _) = SeedAnalysisScaffold(ctx, env.ProjectId, sha, 2, 1, 0);

        var normalReport = ReportExport.Create(env.ProjectId, "technical_report", _now, "pdf", null, sha, null, env.OwnerId, "{}", "en-US", false);
        var aiExport = ReportExport.Create(env.ProjectId, AiContextExportRules.ExportType, _now, "json", null, sha, null, env.ViewerId, "{}", "en-US", false);
        var job = Job.Create(env.ProjectId, repo.Id, JobType.BuildAiContext, WorkerQueueNames.RepositoryContext, 1, "{}", $"ctx:{env.ProjectId:N}:revoked", 3, env.ViewerId, "corr-rev", _now, _now);
        aiExport.AttachJob(job.Id);
        ctx.AddRange(normalReport, aiExport, job);
        await ctx.SaveChangesAsync();

        // 1) Existing technical reports endpoint MUST NOT return ai_context_export rows!
        var collabStore = new CollaborationStore(ctx);
        var techReports = await collabStore.GetReportExportsAsync(env.ProjectId, 1, 20);
        Assert.Single(techReports.Items);
        Assert.Equal("technical_report", techReports.Items[0].Type);

        var aiExports = await collabStore.GetReportExportsByTypeAsync(env.ProjectId, AiContextExportRules.ExportType, 1, 20);
        Assert.Single(aiExports.Items);
        Assert.Equal(AiContextExportRules.ExportType, aiExports.Items[0].Type);

        // 2) Worker re-validates actor permission in a fresh DbContext scope (Viewer lacks ReportsExport -> dead-lettered without publishing!)
        await using var workerCtx = fixture.CreateContext();
        var workerCollab = new CollaborationStore(workerCtx);
        var store = new ProjectIntelligenceStore(workerCtx);
        var aiRepo = new AiAnalysisRepository(workerCtx);
        var generator = new AiContextExportGenerator(workerCtx, store, store, aiRepo, new SecretRedactor(), new FixedClock(_now));
        var authService = new AuthorizationService(
            new ProjectMemberRepository(workerCtx),
            new OrganizationMemberRepository(workerCtx),
            new UserRepository(workerCtx),
            new ProjectRepository(workerCtx));

        var tempStorage = Path.Combine(Path.GetTempPath(), $"gf-storage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempStorage);
        try
        {
            var fixedClock = new FixedClock(_now);
            var workerHandler = new AiContextExportWorkerHandler(
                new JobRepository(workerCtx),
                workerCollab,
                authService,
                generator,
                new LocalStorageStub(tempStorage),
                new ActivityWriter(new ActivityRepository(workerCtx), fixedClock),
                new UnitOfWork(workerCtx),
                fixedClock,
                NullLogger<AiContextExportWorkerHandler>.Instance,
                outbox: null,
                operations: null,
                audit: new AuditWriter(workerCtx, fixedClock, new AmbientRequestContext()),
                realtime: new NoopRealtimePublisher());

            var msg = new AiContextExportJobMessage
            {
                JobId = job.Id,
                ProjectId = env.ProjectId,
                OrganizationId = env.OrgId,
                RepositoryId = repo.Id,
                ExportId = aiExport.Id,
                RequestedByUserId = env.ViewerId, // Viewer does NOT have ReportsExport!
                RequestJson = JsonSerializer.Serialize(new AiContextExportRequest { CommitSha = sha, Format = "json", Scope = "full_project" }),
                CorrelationId = "corr-rev",
                CreatedAt = _now
            };

            var execResult = await workerHandler.HandleAsync(msg, CancellationToken.None);
            Assert.Equal(JobExecutionDisposition.DeadLetter, execResult.Disposition);

            var reloadedExport = await workerCtx.ReportExports.AsNoTracking().FirstAsync(x => x.Id == aiExport.Id);
            Assert.Equal(ProcessingStatus.Failed, reloadedExport.Status);
            Assert.Null(reloadedExport.FilePath);
            Assert.Empty(Directory.GetFiles(tempStorage, "*", SearchOption.AllDirectories));
        }
        finally
        {
            if (Directory.Exists(tempStorage)) Directory.Delete(tempStorage, true);
        }
    }

    private (GitRepository Repo, RepositorySnapshot Snap, AnalysisRun Run, MetadataRun Meta, DependencyGraphSnapshot Graph)
        SeedAnalysisScaffold(GodForgeDbContext ctx, Guid projectId, string sha, int nodeCount, int edgeCount, int cycleCount)
    {
        var repo = GitRepository.CreateHosted(projectId, "http://localhost:13000/org/game.git", Guid.NewGuid().ToString("N"), "main", false, _now);
        var snap = RepositorySnapshot.Create(repo.Id, sha, "main", _now);
        snap.MarkAsReady("{}");
        var run = AnalysisRun.Create(projectId, repo.Id, snap.Id, null, null, _now,
            GodotParserEngine.CurrentParserVersion, DeterministicHealthEngine.CurrentRuleSetVersion, "current-default-v1", "full", "hash-exp");
        var meta = MetadataRun.Create(projectId, repo.Id, snap.Id, null, "full", _now);
        meta.MarkAsCompleted(nodeCount, 0, 0, nodeCount, 0, edgeCount, _now);
        run.AttachMetadataRun(meta.Id);
        run.MarkAsCompleted(_now);
        var graph = DependencyGraphSnapshot.Create(projectId, repo.Id, snap.Id, run.Id, new string('1', 64), nodeCount, edgeCount, cycleCount, _now);
        ctx.AddRange(repo, snap, run, meta, graph);
        return (repo, snap, run, meta, graph);
    }

    private async Task<SeededProject> SeedProjectAsync()
    {
        await using var ctx = fixture.CreateContext();
        var s = Guid.NewGuid().ToString("N")[..8];
        var owner = User.Create($"exp-owner-{s}@example.com", "Owner", "hash", _now);
        var viewer = User.Create($"exp-viewer-{s}@example.com", "Viewer", "hash", _now);
        owner.MarkEmailVerified(_now);
        viewer.MarkEmailVerified(_now);

        var org = Organization.Create($"Org {s}", $"org-{s}", owner.Id, _now);
        var omOwner = OrganizationMember.CreateOwner(org.Id, owner.Id, _now);
        var omViewer = OrganizationMember.Create(org.Id, viewer.Id, OrganizationRole.OrganizationMember, owner.Id, _now);
        var proj = Project.Create(org.Id, $"Game {s}", $"game-{s}", "Exploration test", "4.3", ProjectVisibility.Private, owner.Id, _now);
        var pmOwner = ProjectMember.Create(proj.Id, org.Id, owner.Id, ProjectRole.ProjectOwner, ProjectMemberSource.Direct, owner.Id, _now);
        var pmViewer = ProjectMember.Create(proj.Id, org.Id, viewer.Id, ProjectRole.Viewer, ProjectMemberSource.Direct, owner.Id, _now);

        ctx.AddRange(owner, viewer, org, omOwner, omViewer, proj, pmOwner, pmViewer);
        await ctx.SaveChangesAsync();
        return new SeededProject(org.Id, proj.Id, owner.Id, viewer.Id);
    }

    private sealed record SeededProject(Guid OrgId, Guid ProjectId, Guid OwnerId, Guid ViewerId);
    private sealed class FixedClock(DateTimeOffset now) : IClock { public DateTimeOffset UtcNow => now; }

    private sealed class NoopRealtimePublisher : IWorkspaceRealtimePublisher
    {
        public Task PublishAsync(WorkspaceRealtimeEvent realtimeEvent, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class LocalStorageStub(string root) : IObjectStorageService
    {
        public async Task<StoredObjectResult> PutObjectAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default)
        {
            var full = Path.Combine(root, objectKey.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await using var fs = File.Create(full);
            await content.CopyToAsync(fs, cancellationToken);
            fs.Position = 0;
            var sha = Convert.ToHexString(await SHA256.HashDataAsync(fs, cancellationToken)).ToLowerInvariant();
            return new StoredObjectResult(objectKey, sha, fs.Length);
        }

        public async Task<byte[]?> GetObjectBytesAsync(string objectKey, CancellationToken cancellationToken = default)
        {
            var full = Path.Combine(root, objectKey.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(full) ? await File.ReadAllBytesAsync(full, cancellationToken) : null;
        }

        public Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public SignedDownloadResult CreateSignedDownloadUrl(string objectKey, string fallbackApiUrl, int? ttlSeconds = null)
            => new(fallbackApiUrl, DateTimeOffset.UtcNow.AddSeconds(ttlSeconds ?? 300), false);
    }
}
