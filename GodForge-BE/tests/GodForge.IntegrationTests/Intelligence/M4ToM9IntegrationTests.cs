using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Collaboration;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Metadata;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Persistence;
using GodForge.Infrastructure.Persistence.Repositories;
using GodForge.Infrastructure.Reports;
using GodForge.Infrastructure.Security;
using GodForge.Infrastructure.Storage;
using GodForge.IntegrationTests.Infrastructure;
using GodForge.IntegrationTests.Persistence;
using GodForge.Worker.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GodForge.IntegrationTests.Intelligence;

[Collection(PostgresPersistenceCollection.CollectionName)]
public sealed class M4ToM9IntegrationTests
{
    private readonly PostgresPersistenceFixture _fixture;
    private readonly DateTimeOffset _now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    public M4ToM9IntegrationTests(PostgresPersistenceFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ScopedIntelligence_PagesLateModulesAndCountsReferencesBeforePaging()
    {
        var env = await SeedProjectAsync();
        var sha = new string('d', 40);
        await using var ctx = _fixture.CreateContext();
        var repo = GitRepository.CreateHosted(env.ProjectId, "http://localhost:13000/org/game.git", Guid.NewGuid().ToString("N"), "main", false, _now);
        var snap = RepositorySnapshot.Create(repo.Id, sha, "main", _now);
        var run = AnalysisRun.Create(env.ProjectId, repo.Id, snap.Id, null, null, _now,
            GodotParserEngine.CurrentParserVersion, DeterministicHealthEngine.CurrentRuleSetVersion, "current-default-v1", "full", "hash-ci");
        var meta = MetadataRun.Create(env.ProjectId, repo.Id, snap.Id, null, "full", _now);
        meta.MarkAsCompleted(1057, 0, 0, 1057, 0, 55, _now);
        run.AttachMetadataRun(meta.Id);
        run.MarkAsCompleted(_now);
        var graph = DependencyGraphSnapshot.Create(env.ProjectId, repo.Id, snap.Id, run.Id, new string('a', 64), 1057, 55, 0, _now);
        ctx.AddRange(repo, snap, run, meta, graph);
        string Player(int i) => $"game/z/Player/{i:D3}.gd";
        string Noise(int i) => $"game/a/Noise/{i:D4}.gd";
        const string inventory = "game/z/Inventory/inventory.gd";
        foreach (var path in Enumerable.Range(0, 1000).Select(Noise).Concat(Enumerable.Range(0, 56).Select(Player)).Append(inventory))
            ctx.Add(DependencyGraphNode.Create(graph.Id, $"res://{path}", "script", path, Path.GetFileName(path), "{}"));
        for (var i = 0; i < 55; i++)
            ctx.Add(DependencyGraphEdge.Create(graph.Id, $"res://{Player(0)}", $"res://{Noise(i)}", "preload", 1m));
        ctx.AddRange(
            CodeModule.Create(repo.Id, snap.Id, meta.Id, "z/Player", "Player", "directory_structure", 56, 0, 56, 0, 0, 1, 1018, "game"),
            CodeModule.Create(repo.Id, snap.Id, meta.Id, "z/Inventory", "Inventory", "directory_structure", 1, 0, 1, 0, 0, 3, 0, "game"));
        CodeSymbol Symbol(string id, string path, string kind, string module) => CodeSymbol.Create(repo.Id, snap.Id, meta.Id, id, path, "game", kind, id, id, null, "root", null, null, 1, 1, 1, 2, 1, 1, 1, 2, true, null, module, "test");
        ctx.AddRange(Symbol("caller", Player(0), CodeSymbolKinds.Function, "z/Player"),
            Symbol("callee", inventory, CodeSymbolKinds.Function, "z/Inventory"),
            Symbol("gold", inventory, CodeSymbolKinds.MemberVariable, "z/Inventory"),
            Symbol("inferred", inventory, CodeSymbolKinds.Function, "z/Inventory"));
        var ordinal = 0;
        void Ref(string source, string target, string sourceId, string targetId, string kind, string module, string status = CodeResolutionStatuses.Resolved)
        {
            ordinal++;
            ctx.Add(CodeReference.Create(repo.Id, snap.Id, meta.Id, $"ref-{ordinal}", source, sourceId, targetId, target, targetId,
                kind, status, null, 1, ordinal, 1, ordinal, 2, ordinal, 1, ordinal, 2, module, "test"));
        }
        // Distractors sort before the intended target and exceed the old 800-reference pre-cap.
        for (var i = 0; i < 1000; i++) Ref(Player(0), Noise(i), "caller", $"noise-{i}", CodeReferenceKinds.ResourceLoad, "z/Player");
        for (var i = 0; i < 10; i++) Ref(Player(0), inventory, "caller", "callee", CodeReferenceKinds.MethodCall, "z/Player");
        for (var i = 0; i < 5; i++) Ref(Player(0), inventory, "caller", "gold", CodeReferenceKinds.PropertyRead, "z/Player");
        for (var i = 0; i < 3; i++) Ref(Player(0), inventory, "caller", "gold", CodeReferenceKinds.PropertyWrite, "z/Player");
        Ref(Player(0), inventory, "caller", "inferred", CodeReferenceKinds.MethodCall, "z/Player", CodeResolutionStatuses.Inferred);
        Ref(inventory, Player(0), "callee", "caller", CodeReferenceKinds.MethodCall, "z/Inventory");
        // Many same-symbol usages: the variable page must preserve exact totals.
        for (var i = 0; i < 102; i++) Ref(inventory, inventory, "callee", "gold", CodeReferenceKinds.PropertyReadWrite, "z/Inventory");
        for (var i = 0; i < 12; i++) ctx.Add(Symbol($"signal-{i:D2}", inventory, CodeSymbolKinds.Signal, "z/Inventory"));
        for (var i = 0; i < 105; i++) Ref(inventory, inventory, "callee", "signal-00", CodeReferenceKinds.SignalEmit, "z/Inventory");
        await ctx.SaveChangesAsync();
        var store = new ProjectIntelligenceStore(ctx);

        var first = await store.GetFeatureGraphAsync(env.ProjectId, sha, "z/Player", 1, null, 1);
        Assert.NotNull(first);
        Assert.Equal(56, first!.TotalFiles);
        Assert.Equal(50, first.Files.Count);
        Assert.All(first.Files, n => Assert.StartsWith("game/z/Player/", n.FilePath));
        Assert.Equal(55, first.TotalRelationships);
        Assert.Equal(50, first.Edges.Count);
        var edges2 = await store.GetFeatureGraphAsync(env.ProjectId, sha, "z/Player", 1, first.FocusNodeKey, 2);
        Assert.Equal(5, edges2!.Edges.Count);
        Assert.Equal(55, edges2.TotalRelationships);
        var files2 = await store.GetFeatureGraphAsync(env.ProjectId, sha, "z/Player", 2, null, 1);
        Assert.Equal(6, files2!.Files.Count);
        Assert.Empty(first.Files.Select(n => n.NodeKey).Intersect(files2.Files.Select(n => n.NodeKey)));
        Assert.Null(await store.GetFeatureGraphAsync(Guid.NewGuid(), sha, "z/Player", 1, null, 1));

        var evidence = await store.GetModuleRelationshipEvidenceAsync(env.ProjectId, sha, "z/Player", "z/Inventory");
        Assert.NotNull(evidence);
        Assert.Equal(18, evidence!.TotalReferenceCount);
        Assert.Equal(1, evidence.TotalFilePairs);
        Assert.Equal(3, evidence.FileRelationshipCount);
        Assert.Equal(10, evidence.KindCounts.Single(k => k.RelationKind == CodeReferenceKinds.MethodCall).ReferenceCount);
        Assert.Equal(5, evidence.KindCounts.Single(k => k.RelationKind == CodeReferenceKinds.PropertyRead).ReferenceCount);
        Assert.Equal(3, evidence.KindCounts.Single(k => k.RelationKind == CodeReferenceKinds.PropertyWrite).ReferenceCount);
        Assert.Equal(18, evidence.FileRelationships.Sum(e => e.ReferenceCount));
        var exact = await store.GetRelationshipEvidenceAsync(env.ProjectId, sha, Player(0), inventory, kind: CodeReferenceKinds.MethodCall, resolvedOnly: true);
        Assert.Equal(10, exact!.ReferenceCount);
        Assert.All(exact.References, e => Assert.Equal(Player(0), e.SourceFilePath));
        var reverse = await store.GetRelationshipEvidenceAsync(env.ProjectId, sha, inventory, Player(0));
        Assert.Equal(1, reverse!.ReferenceCount);

        var hierarchy = await store.GetCallHierarchyAsync(env.ProjectId, sha, "caller", 2);
        Assert.NotNull(hierarchy);
        Assert.Equal(CodeResolutionStatuses.Resolved, hierarchy!.Callees.Single(c => c.SymbolId == "callee").ResolutionStatus);
        Assert.Equal(CodeResolutionStatuses.Inferred, hierarchy.Callees.Single(c => c.SymbolId == "inferred").ResolutionStatus);
        var usage = await store.GetVariableUsageAsync(env.ProjectId, sha, "gold");
        Assert.Equal(110, usage!.TotalCount);
        Assert.Equal(5, usage.ReadCount);
        Assert.Equal(3, usage.WriteCount);
        Assert.Equal(102, usage.ReadWriteCount);
        Assert.Equal(100, usage.Reads.Count + usage.Writes.Count + usage.ReadWrites.Count);
        var usage2 = await store.GetVariableUsageAsync(env.ProjectId, sha, "gold", page: 2);
        Assert.Equal(10, usage2!.Reads.Count + usage2.Writes.Count + usage2.ReadWrites.Count);
        var signals = await store.GetSignalRelationshipsAsync(env.ProjectId, sha, null);
        Assert.Equal(12, signals.TotalItems);
        Assert.Equal(10, signals.Items.Count);
        var signal = signals.Items.Single(s => s.DeclaringSymbolId == "signal-00");
        Assert.Equal(105, signal.EmissionCount);
        Assert.Equal(100, signal.Emissions.Count);
        Assert.True(signal.IsTruncated);
        var signals2 = await store.GetSignalRelationshipsAsync(env.ProjectId, sha, null, page: 2);
        Assert.Equal(2, signals2.Items.Count);

        // Real HTTP routing and project authorization, including slash-containing module keys.
        using var factory = new PostgresWebApplicationFactory(_fixture.ConnectionString);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.OwnerId.ToString());
        var url = $"/api/v1/projects/{env.ProjectId}/code-intelligence/relationships/modules?commitSha={sha}&sourceModuleKey=z%2FPlayer&targetModuleKey=z%2FInventory";
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        client.DefaultRequestHeaders.Remove(TestAuthHandler.UserIdHeader);
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.OutsiderId.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task FindingDetailAndFilteredPageIncludeOldestFindingInLargeProject()
    {
        var env = await SeedProjectAsync();
        await using var ctx = _fixture.CreateContext();
        for (var i = 0; i <= 1000; i++)
        {
            ctx.FindingStates.Add(GodForge.Domain.Entities.Collab.FindingState.Create(env.ProjectId,
                $"key-{i}", "RULE", $"scene/{i}.tscn", null, null, "high", _now.AddSeconds(i)));
        }
        await ctx.SaveChangesAsync();
        var store = new CollaborationStore(ctx);
        var detail = await store.GetFindingDetailAsync(env.ProjectId, "KEY-0");
        Assert.Equal("key-0", detail?.Finding.StableFindingKey);
        var page = await store.GetProjectFindingsAsync(env.ProjectId, "open", "warning", null, "SCENE/", 101, 10);
        Assert.Equal(1001, page.TotalItems);
        Assert.Equal("key-0", Assert.Single(page.Items).StableFindingKey);
        Assert.Null(await store.GetFindingDetailAsync(Guid.NewGuid(), "key-0"));
    }

    [Fact]
    public async Task PersistParsedMetadata_RoundTripsForIncrementalBaseline_AndIsIdempotentPerSnapshot()
    {
        var env = await SeedProjectAsync();
        var commitSha = new string('a', 40);

        await using var ctx = _fixture.CreateContext();
        var repo = GitRepository.CreateHosted(env.ProjectId, "http://localhost:13000/org/game.git", "42", "main", false, _now);
        var snap = RepositorySnapshot.Create(repo.Id, commitSha, "main", _now);
        var run = AnalysisRun.Create(env.ProjectId, repo.Id, snap.Id, null, null, _now, GodotParserEngine.CurrentParserVersion, DeterministicHealthEngine.CurrentRuleSetVersion, "current-default-v1", "full", "hash-1");
        ctx.AddRange(repo, snap, run);
        await ctx.SaveChangesAsync();

        var parsed = new GodotParseResult(
            GodotParserEngine.CurrentParserVersion,
            "valid",
            true,
            "TestGame",
            "4.3",
            "res://scenes/main.tscn",
            "hash-1",
            3,
            1024,
            [new ParsedScene("scenes/main.tscn", "main", 3, "uid://main", 2, "Main", "Node2D", "sh1", [new ParsedSceneNode(".", "Main", "Node2D", "", 0, 0, "res://scripts/main.gd", ["root"], new Dictionary<string, string> { ["speed"] = "10" }, [new ParsedNodeReference("script", "script", "res://scripts/main.gd", null, true)])], [new ParsedSceneConnection("ready", ".", ".", "_on_ready", 0)])],
            [new ParsedScript("scripts/main.gd", "MainController", "Node2D", 25, 2, 1, 1, "sc1", [new ParsedScriptSymbol("function", "_ready", "func _ready()", 4)])],
            [],
            [new ParsedAsset("assets/hero.png", "hero.png", "texture", 512, "image/png", "ah1", null)],
            [new ParsedDependency("scene", "res://scenes/main.tscn", "script", "res://scripts/main.gd", "script", false)],
            []);
        var health = new DeterministicHealthEngine().Evaluate(parsed, 0, [], new HashSet<string>());

        var store = new ProjectIntelligenceStore(ctx);
        var metaId1 = await store.PersistParsedMetadataAsync(env.ProjectId, repo.Id, snap.Id, null, commitSha, parsed, health, _now);
        run.AttachMetadataRun(metaId1);
        run.MarkAsCompleted(_now);
        await ctx.SaveChangesAsync();

        // Second persist on same snapshot must be idempotent (never throw 23505 ux_metadata_runs_snapshot_completed)
        var metaId2 = await store.PersistParsedMetadataAsync(env.ProjectId, repo.Id, snap.Id, null, commitSha, parsed, health, _now);
        Assert.Equal(metaId1, metaId2);

        // Load baseline back from PostgreSQL for incremental worker execution
        var reloaded = await store.LoadParsedMetadataAsync(env.ProjectId, repo.Id, commitSha, GodotParserEngine.CurrentParserVersion);
        Assert.NotNull(reloaded);
        Assert.True(reloaded!.HasProjectGodot);
        Assert.Single(reloaded.Scenes);
        Assert.Single(reloaded.Scripts);
        Assert.Single(reloaded.Assets);
        Assert.Equal("MainController", reloaded.Scripts[0].ClassName);
        Assert.Equal("scenes/main.tscn", reloaded.Scenes[0].FilePath);
    }

    [Fact]
    public async Task CreateReportExport_WithoutCompletedAnalysis_Returns409AnalysisIncomplete()
    {
        var env = await SeedProjectAsync();
        using var factory = new PostgresWebApplicationFactory(_fixture.ConnectionString);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.OwnerId.ToString());

        var res = await client.PostAsJsonAsync($"/api/v1/projects/{env.ProjectId}/reports", new { format = "pdf" });

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("ANALYSIS_INCOMPLETE", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AsyncReportExport_Queues202_DeduplicatesIdempotencyKey_AndWorkerProducesValidMultiPagePdf()
    {
        var env = await SeedProjectAsync();
        var commitSha = new string('b', 40);

        await using (var ctx = _fixture.CreateContext())
        {
            var repo = GitRepository.CreateHosted(env.ProjectId, "http://localhost:13000/org/report.git", "43", "main", false, _now);
            var snap = RepositorySnapshot.Create(repo.Id, commitSha, "main", _now);
            snap.MarkAsReady("{}");
            var run = AnalysisRun.Create(env.ProjectId, repo.Id, snap.Id, null, null, _now, GodotParserEngine.CurrentParserVersion, DeterministicHealthEngine.CurrentRuleSetVersion, "current-default-v1", "incremental", "hash-r");
            run.MarkAsCompleted(_now);
            var report = HealthReport.Create(env.ProjectId, repo.Id, snap.Id, run.Id, null, 94, 1, 0, 1, 0, "{\"executionMode\":\"incremental\",\"reparsedFileCount\":2,\"reusedFileCount\":12}", _now);
            var issue = HealthIssue.Create(report.Id, null, "GODOT_ASSET_ORPHAN", "warning", "assets/unused.png", null, "Unused texture asset.", "{\"stableFindingKey\":\"orphan|assets/unused.png\",\"category\":\"Asset\",\"recommendation\":\"Remove unused asset.\"}", false, _now);
            ctx.AddRange(repo, snap, run, report, issue);
            await ctx.SaveChangesAsync();
        }

        using var factory = new PostgresWebApplicationFactory(_fixture.ConnectionString);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.OwnerId.ToString());

        var idemKey = $"itest-report-{Guid.NewGuid():N}";
        using var req1 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{env.ProjectId}/reports")
        {
            Content = JsonContent.Create(new { format = "pdf", headCommitSha = commitSha })
        };
        req1.Headers.Add("Idempotency-Key", idemKey);
        var res1 = await client.SendAsync(req1);
        Assert.Equal(HttpStatusCode.Accepted, res1.StatusCode);

        using var json1 = JsonDocument.Parse(await res1.Content.ReadAsStringAsync());
        var reportId = json1.RootElement.GetProperty("data").GetProperty("id").GetGuid();
        var jobId = json1.RootElement.GetProperty("data").GetProperty("jobId").GetGuid();
        Assert.Equal("Processing", json1.RootElement.GetProperty("data").GetProperty("status").GetString());

        // Idempotent retry returns same reportId without spawning duplicate job
        using var req2 = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{env.ProjectId}/reports")
        {
            Content = JsonContent.Create(new { format = "pdf", headCommitSha = commitSha })
        };
        req2.Headers.Add("Idempotency-Key", idemKey);
        var res2 = await client.SendAsync(req2);
        Assert.Equal(HttpStatusCode.Accepted, res2.StatusCode);
        using var json2 = JsonDocument.Parse(await res2.Content.ReadAsStringAsync());
        Assert.Equal(reportId, json2.RootElement.GetProperty("data").GetProperty("id").GetGuid());

        // Download before Worker finishes must return 409 REPORT_NOT_READY
        var prematureDl = await client.PostAsJsonAsync($"/api/v1/projects/{env.ProjectId}/reports/{reportId}/download", new { });
        Assert.Equal(HttpStatusCode.Conflict, prematureDl.StatusCode);

        // Execute real ReportExportWorkerHandler against real PostgreSQL + Local/MinIO storage
        var tempStorageDir = Path.Combine(Path.GetTempPath(), $"gf-itest-storage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempStorageDir);
        try
        {
            await using var wCtx = _fixture.CreateContext();
            var storage = new LocalFallbackObjectStorage(tempStorageDir);
            var clock = new FixedClock(DateTimeOffset.UtcNow.AddSeconds(5));
            var authService = new AuthorizationService(
                new ProjectMemberRepository(wCtx),
                new OrganizationMemberRepository(wCtx),
                new UserRepository(wCtx),
                new ProjectRepository(wCtx));
            var workerHandler = new ReportExportWorkerHandler(
                new JobRepository(wCtx),
                new CollaborationStore(wCtx),
                new ProjectIntelligenceStore(wCtx, storage),
                new ProjectRepository(wCtx),
                new OrganizationRepository(wCtx),
                new GitRepositoryRepository(wCtx),
                new AiAnalysisRepository(wCtx),
                authService,
                storage,
                new SimplePdfReportBuilder(),
                new ActivityWriter(new ActivityRepository(wCtx), clock),
                new UnitOfWork(wCtx),
                clock,
                NullLogger<ReportExportWorkerHandler>.Instance);

            var exec = await workerHandler.HandleAsync(new ReportExportJobMessage
            {
                JobId = jobId,
                ProjectId = env.ProjectId,
                ReportExportId = reportId,
                RequestedByUserId = env.OwnerId,
                Format = "pdf",
                HeadCommitSha = commitSha,
                CorrelationId = "itest-report"
            }, CancellationToken.None);

            var afterJob = await wCtx.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId);
            Assert.True(
                exec.Disposition == JobExecutionDisposition.Completed,
                $"Expected Completed, got {exec.Disposition}. Job status={afterJob?.Status}, errorCode={afterJob?.ErrorCode}, errorMessage={afterJob?.ErrorMessage}");

            // Verify persisted ReportExport is now Ready with real provenance and PDF bytes starting with %PDF-1.4
            var statusRes = await client.GetAsync($"/api/v1/projects/{env.ProjectId}/reports/{reportId}");
            Assert.Equal(HttpStatusCode.OK, statusRes.StatusCode);
            using var statusJson = JsonDocument.Parse(await statusRes.Content.ReadAsStringAsync());
            Assert.Equal("Ready", statusJson.RootElement.GetProperty("data").GetProperty("status").GetString());
            Assert.False(string.IsNullOrWhiteSpace(statusJson.RootElement.GetProperty("data").GetProperty("provenanceJson").GetString()));

            var storedArtifact = await wCtx.Artifacts.AsNoTracking().FirstOrDefaultAsync(a => a.ProjectId == env.ProjectId && a.Type == "report_pdf");
            Assert.NotNull(storedArtifact);
            var pdfBytes = await storage.GetObjectBytesAsync(storedArtifact!.ObjectPath);
            Assert.NotNull(pdfBytes);
            var pdfText = Encoding.ASCII.GetString(pdfBytes!);
            Assert.StartsWith("%PDF-1.4", pdfText);
            Assert.Contains("Page 1 of", pdfText);
        }
        finally
        {
            if (Directory.Exists(tempStorageDir)) Directory.Delete(tempStorageDir, true);
        }
    }

    [Fact]
    public async Task AssetVault_EnforcesVisibilityScopes_AndMasksCrossTenantAccessWith404()
    {
        var env = await SeedProjectAsync();
        using var factory = new PostgresWebApplicationFactory(_fixture.ConnectionString);

        using var ownerClient = factory.CreateClient();
        ownerClient.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.OwnerId.ToString());

        using var viewerClient = factory.CreateClient();
        viewerClient.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.ViewerId.ToString());

        using var outsiderClient = factory.CreateClient();
        outsiderClient.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.OutsiderId.ToString());

        // Upload minimal valid PNG bytes as owner-scoped asset
        var pngHeader = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D };
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("res://assets/secret_boss.png"), "logicalPath");
        form.Add(new StringContent("secret_boss.png"), "displayName");
        form.Add(new StringContent("owner"), "visibility");
        var fileContent = new ByteArrayContent(pngHeader);
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
        form.Add(fileContent, "file", "secret_boss.png");

        var uploadRes = await ownerClient.PostAsync($"/api/v1/projects/{env.ProjectId}/assets", form);
        Assert.Equal(HttpStatusCode.Created, uploadRes.StatusCode);
        using var upJson = JsonDocument.Parse(await uploadRes.Content.ReadAsStringAsync());
        var assetId = upJson.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        // Owner CAN request download
        var ownerDl = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{env.ProjectId}/assets/{assetId}/download", new { });
        Assert.Equal(HttpStatusCode.OK, ownerDl.StatusCode);

        // Viewer in same project CANNOT download owner-only asset
        var viewerDl = await viewerClient.PostAsJsonAsync($"/api/v1/projects/{env.ProjectId}/assets/{assetId}/download", new { });
        Assert.True(viewerDl.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);

        // Outsider from another tenant gets 404 (tenant existence masking)
        var outsiderList = await outsiderClient.GetAsync($"/api/v1/projects/{env.ProjectId}/assets");
        Assert.Equal(HttpStatusCode.NotFound, outsiderList.StatusCode);

        // Manifest checksum validation passes
        var valRes = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{env.ProjectId}/asset-manifest/validate", new { });
        Assert.Equal(HttpStatusCode.OK, valRes.StatusCode);
        using var valJson = JsonDocument.Parse(await valRes.Content.ReadAsStringAsync());
        Assert.True(valJson.RootElement.GetProperty("data").GetProperty("isValid").GetBoolean());

        // Viewer manifest must NOT leak owner-only asset paths
        var viewerManifest = await viewerClient.GetAsync($"/api/v1/projects/{env.ProjectId}/asset-manifest");
        Assert.Equal(HttpStatusCode.OK, viewerManifest.StatusCode);
        var viewerManifestBody = await viewerManifest.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret_boss.png", viewerManifestBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CrossTenantOutsider_Receives404AcrossAllM4ToM9Endpoints()
    {
        var env = await SeedProjectAsync();
        using var factory = new PostgresWebApplicationFactory(_fixture.ConnectionString);
        using var outsider = factory.CreateClient();
        outsider.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.OutsiderId.ToString());

        var routes = new[]
        {
            $"/api/v1/projects/{env.ProjectId}/revisions",
            $"/api/v1/projects/{env.ProjectId}/revisions/latest/health",
            $"/api/v1/projects/{env.ProjectId}/revisions/latest/graph",
            $"/api/v1/projects/{env.ProjectId}/revisions/latest/scenes",
            $"/api/v1/projects/{env.ProjectId}/revisions/latest/scripts",
            $"/api/v1/projects/{env.ProjectId}/revisions/latest/assets",
            $"/api/v1/projects/{env.ProjectId}/revisions/latest/ai-advisory",
            $"/api/v1/projects/{env.ProjectId}/findings",
            $"/api/v1/projects/{env.ProjectId}/assets",
            $"/api/v1/projects/{env.ProjectId}/asset-manifest",
            $"/api/v1/projects/{env.ProjectId}/dashboard",
            $"/api/v1/projects/{env.ProjectId}/reports"
        };

        foreach (var route in routes)
        {
            var res = await outsider.GetAsync(route);
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }
    }

    [Fact]
    public async Task JobLifecycle_CancelAndRetryReportJob_EnforcesPermissionsAndTransitions()
    {
        var env = await SeedProjectAsync();
        var commitSha = new string('c', 40);

        await using (var ctx = _fixture.CreateContext())
        {
            var repo = GitRepository.CreateHosted(env.ProjectId, "http://localhost:13000/org/cancel.git", "44", "main", false, _now);
            var snap = RepositorySnapshot.Create(repo.Id, commitSha, "main", _now);
            snap.MarkAsReady("{}");
            var run = AnalysisRun.Create(env.ProjectId, repo.Id, snap.Id, null, null, _now, GodotParserEngine.CurrentParserVersion, DeterministicHealthEngine.CurrentRuleSetVersion, "current-default-v1", "full", "hash-c");
            run.MarkAsCompleted(_now);
            var report = HealthReport.Create(env.ProjectId, repo.Id, snap.Id, run.Id, null, 100, 0, 0, 0, 0, "{}", _now);
            ctx.AddRange(repo, snap, run, report);
            await ctx.SaveChangesAsync();
        }

        using var factory = new PostgresWebApplicationFactory(_fixture.ConnectionString);
        using var owner = factory.CreateClient();
        owner.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.OwnerId.ToString());
        using var viewer = factory.CreateClient();
        viewer.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.ViewerId.ToString());

        var createRes = await owner.PostAsJsonAsync($"/api/v1/projects/{env.ProjectId}/reports", new { format = "json", headCommitSha = commitSha });
        Assert.Equal(HttpStatusCode.Accepted, createRes.StatusCode);
        using var createJson = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync());
        var jobId = createJson.RootElement.GetProperty("data").GetProperty("jobId").GetGuid();

        // Viewer cannot cancel owner's job
        var viewerCancel = await viewer.PostAsJsonAsync($"/api/v1/projects/{env.ProjectId}/jobs/{jobId}/cancel", new { reason = "unauthorized" });
        Assert.Equal(HttpStatusCode.Forbidden, viewerCancel.StatusCode);

        // Owner cancels queued job
        var ownerCancel = await owner.PostAsJsonAsync($"/api/v1/projects/{env.ProjectId}/jobs/{jobId}/cancel", new { reason = "cancelled for retry test" });
        Assert.Equal(HttpStatusCode.OK, ownerCancel.StatusCode);
        using var cancelJson = JsonDocument.Parse(await ownerCancel.Content.ReadAsStringAsync());
        Assert.Equal("Cancelled", cancelJson.RootElement.GetProperty("data").GetProperty("status").GetString());

        // Owner retries cancelled report export job
        var retryRes = await owner.PostAsJsonAsync($"/api/v1/projects/{env.ProjectId}/jobs/{jobId}/retry", new { });
        Assert.Equal(HttpStatusCode.OK, retryRes.StatusCode);
        using var retryJson = JsonDocument.Parse(await retryRes.Content.ReadAsStringAsync());
        Assert.Equal("Queued", retryJson.RootElement.GetProperty("data").GetProperty("status").GetString());
    }

    [Fact]
    public async Task BilingualAiAdvisoryAndVietnamesePdfReport_CoexistPerRevision_IsolateTenants_AndRenderUnicodePdf()
    {
        var env = await SeedProjectAsync();
        var commitSha = new string('c', 40);

        await using (var ctx = _fixture.CreateContext())
        {
            var hostedId = $"bi-{Guid.NewGuid():N}"[..16];
            var repo = GitRepository.CreateHosted(env.ProjectId, $"http://localhost:13000/org/{hostedId}.git", hostedId, "main", false, _now);
            var snap = RepositorySnapshot.Create(repo.Id, commitSha, "main", _now);
            snap.MarkAsReady("{}");
            var run = AnalysisRun.Create(env.ProjectId, repo.Id, snap.Id, null, null, _now, GodotParserEngine.CurrentParserVersion, DeterministicHealthEngine.CurrentRuleSetVersion, "current-default-v1", "full", "hash-bi");
            run.MarkAsCompleted(_now);
            var report = HealthReport.Create(env.ProjectId, repo.Id, snap.Id, run.Id, null, 96, 1, 0, 0, 1, "{\"executionMode\":\"full\"}", _now);
            var issue = HealthIssue.Create(report.Id, null, "GODOT_ORPHAN_ASSET", "info", "assets/unused.png", null, "Asset 'assets/unused.png' is not referenced by any parsed scene, resource, or script.", "{\"stableFindingKey\":\"orphan-bi\",\"category\":\"asset\"}", false, _now);

            var enAi = AiAnalysisRun.Create(env.ProjectId, repo.Id, commitSha, "health_overview", "gemini", "gemini-3.8-flash", "health-overview-v2", "ctx-hash", _now.AddMinutes(-2), GodForge.Domain.Common.OutputLocales.English);
            enAi.MarkCompleted("English summary for Emberfall.", 300, 120, null, null, _now.AddMinutes(-1));

            var viAi = AiAnalysisRun.Create(env.ProjectId, repo.Id, commitSha, "health_overview", "gemini", "gemini-3.8-flash", "health-overview-v2", "ctx-hash", _now.AddMinutes(-1), GodForge.Domain.Common.OutputLocales.Vietnamese);
            viAi.MarkCompleted("Tóm tắt kiến trúc tiếng Việt cho Emberfall RPG.", 310, 130, null, null, _now);

            ctx.AddRange(repo, snap, run, report, issue, enAi, viAi);
            await ctx.SaveChangesAsync();
        }

        using var factory = new PostgresWebApplicationFactory(_fixture.ConnectionString);
        using var owner = factory.CreateClient();
        owner.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.OwnerId.ToString());
        using var outsider = factory.CreateClient();
        outsider.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, env.OutsiderId.ToString());

        // 1. Both vi-VN and en-US coexist on the same revision and are retrievable independently
        var viRes = await owner.GetAsync($"/api/v1/projects/{env.ProjectId}/revisions/{commitSha}/ai-advisory?locale=vi-VN");
        Assert.Equal(HttpStatusCode.OK, viRes.StatusCode);
        using var viDoc = JsonDocument.Parse(await viRes.Content.ReadAsStringAsync());
        Assert.True(viDoc.RootElement.GetProperty("data").GetProperty("matchedRequestedLocale").GetBoolean());
        Assert.Equal("vi-VN", viDoc.RootElement.GetProperty("data").GetProperty("advisory").GetProperty("outputLocale").GetString());
        Assert.Contains("tiếng Việt", viDoc.RootElement.GetProperty("data").GetProperty("advisory").GetProperty("summary").GetString());

        var enRes = await owner.GetAsync($"/api/v1/projects/{env.ProjectId}/revisions/{commitSha}/ai-advisory?locale=en-US");
        Assert.Equal(HttpStatusCode.OK, enRes.StatusCode);
        using var enDoc = JsonDocument.Parse(await enRes.Content.ReadAsStringAsync());
        Assert.Equal("en-US", enDoc.RootElement.GetProperty("data").GetProperty("advisory").GetProperty("outputLocale").GetString());
        Assert.Contains("English summary", enDoc.RootElement.GetProperty("data").GetProperty("advisory").GetProperty("summary").GetString());

        // 2. Unsupported locale rejected with 400 UNSUPPORTED_OUTPUT_LOCALE
        var badRes = await owner.GetAsync($"/api/v1/projects/{env.ProjectId}/revisions/{commitSha}/ai-advisory?locale=fr-FR");
        Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);
        Assert.Contains("UNSUPPORTED_OUTPUT_LOCALE", await badRes.Content.ReadAsStringAsync());

        // 3. Cross-tenant outsider masked with 404 PROJECT_NOT_FOUND
        var outRes = await outsider.GetAsync($"/api/v1/projects/{env.ProjectId}/revisions/{commitSha}/ai-advisory?locale=vi-VN");
        Assert.Equal(HttpStatusCode.NotFound, outRes.StatusCode);

        // 4. Queue Vietnamese PDF report export and run Worker against real PostgreSQL
        var createRep = await owner.PostAsJsonAsync($"/api/v1/projects/{env.ProjectId}/reports", new
        {
            format = "pdf",
            headCommitSha = commitSha,
            outputLocale = "vi-VN",
            includeAiAdvisory = true
        });
        Assert.Equal(HttpStatusCode.Accepted, createRep.StatusCode);
        using var repDoc = JsonDocument.Parse(await createRep.Content.ReadAsStringAsync());
        var reportId = repDoc.RootElement.GetProperty("data").GetProperty("id").GetGuid();
        var jobId = repDoc.RootElement.GetProperty("data").GetProperty("jobId").GetGuid();
        Assert.Equal("vi-VN", repDoc.RootElement.GetProperty("data").GetProperty("outputLocale").GetString());

        var tempStorageDir = Path.Combine(Path.GetTempPath(), $"gf-itest-vi-pdf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempStorageDir);
        try
        {
            await using var wCtx = _fixture.CreateContext();
            var storage = new LocalFallbackObjectStorage(tempStorageDir);
            var clock = new FixedClock(DateTimeOffset.UtcNow.AddSeconds(5));
            var authService = new AuthorizationService(
                new ProjectMemberRepository(wCtx), new OrganizationMemberRepository(wCtx), new UserRepository(wCtx), new ProjectRepository(wCtx));
            var workerHandler = new ReportExportWorkerHandler(
                new JobRepository(wCtx), new CollaborationStore(wCtx), new ProjectIntelligenceStore(wCtx, storage),
                new ProjectRepository(wCtx), new OrganizationRepository(wCtx), new GitRepositoryRepository(wCtx),
                new AiAnalysisRepository(wCtx), authService, storage, new SimplePdfReportBuilder(),
                new ActivityWriter(new ActivityRepository(wCtx), clock), new UnitOfWork(wCtx), clock,
                NullLogger<ReportExportWorkerHandler>.Instance);

            var exec = await workerHandler.HandleAsync(new ReportExportJobMessage
            {
                JobId = jobId,
                ProjectId = env.ProjectId,
                ReportExportId = reportId,
                RequestedByUserId = env.OwnerId,
                Format = "pdf",
                HeadCommitSha = commitSha,
                OutputLocale = "vi-VN",
                IncludeAiAdvisory = true,
                CorrelationId = "itest-vi-pdf"
            }, CancellationToken.None);

            Assert.Equal(JobExecutionDisposition.Completed, exec.Disposition);
            var artifact = await wCtx.Artifacts.AsNoTracking().FirstOrDefaultAsync(a => a.ProjectId == env.ProjectId && a.Type == "report_pdf");
            Assert.NotNull(artifact);
            var pdfBytes = await storage.GetObjectBytesAsync(artifact!.ObjectPath);
            Assert.NotNull(pdfBytes);
            var raw = Encoding.Latin1.GetString(pdfBytes!);
            Assert.StartsWith("%PDF-1.4", raw);
            Assert.Contains("/Subtype /CIDFontType2", raw);
            Assert.Contains("/BaseFont /BeVietnamPro-Regular", raw);
            Assert.Contains("/ToUnicode ", raw);
        }
        finally
        {
            if (Directory.Exists(tempStorageDir)) Directory.Delete(tempStorageDir, true);
        }
    }

    private async Task<SeededProject> SeedProjectAsync()
    {
        await using var ctx = _fixture.CreateContext();
        var s = Guid.NewGuid().ToString("N")[..10];
        var owner = User.Create($"m4-owner-{s}@example.com", "Owner", "hash", _now);
        var viewer = User.Create($"m4-viewer-{s}@example.com", "Viewer", "hash", _now);
        var outsider = User.Create($"m4-out-{s}@example.com", "Outsider", "hash", _now);
        owner.MarkEmailVerified(_now);
        viewer.MarkEmailVerified(_now);
        outsider.MarkEmailVerified(_now);

        var org = Organization.Create($"Org {s}", $"org-{s}", owner.Id, _now);
        var omOwner = OrganizationMember.CreateOwner(org.Id, owner.Id, _now);
        var omViewer = OrganizationMember.Create(org.Id, viewer.Id, OrganizationRole.OrganizationMember, owner.Id, _now);

        var proj = Project.Create(org.Id, $"Game {s}", $"game-{s}", "Test Godot game", "4.3", ProjectVisibility.Private, owner.Id, _now);
        var pmOwner = ProjectMember.Create(proj.Id, org.Id, owner.Id, ProjectRole.ProjectOwner, ProjectMemberSource.Direct, owner.Id, _now);
        var pmViewer = ProjectMember.Create(proj.Id, org.Id, viewer.Id, ProjectRole.Viewer, ProjectMemberSource.Direct, owner.Id, _now);

        ctx.AddRange(owner, viewer, outsider, org, omOwner, omViewer, proj, pmOwner, pmViewer);
        await ctx.SaveChangesAsync();
        return new SeededProject(org.Id, proj.Id, owner.Id, viewer.Id, outsider.Id);
    }

    private sealed record SeededProject(Guid OrgId, Guid ProjectId, Guid OwnerId, Guid ViewerId, Guid OutsiderId);

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private sealed class LocalFallbackObjectStorage(string root) : IObjectStorageService
    {
        public async Task<StoredObjectResult> PutObjectAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default)
        {
            var full = Path.Combine(root, objectKey.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms, cancellationToken);
            var bytes = ms.ToArray();
            await File.WriteAllBytesAsync(full, bytes, cancellationToken);
            var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
            return new StoredObjectResult(objectKey, sha, bytes.LongLength);
        }

        public async Task<byte[]?> GetObjectBytesAsync(string objectKey, CancellationToken cancellationToken = default)
        {
            var full = Path.Combine(root, objectKey.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(full) ? await File.ReadAllBytesAsync(full, cancellationToken) : null;
        }

        public Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken = default)
        {
            var full = Path.Combine(root, objectKey.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(full)) File.Delete(full);
            return Task.CompletedTask;
        }

        public SignedDownloadResult CreateSignedDownloadUrl(string objectKey, string fallbackApiUrl, int? ttlSeconds = null)
            => new(fallbackApiUrl, DateTimeOffset.UtcNow.AddSeconds(ttlSeconds ?? 300), false);
    }
}
