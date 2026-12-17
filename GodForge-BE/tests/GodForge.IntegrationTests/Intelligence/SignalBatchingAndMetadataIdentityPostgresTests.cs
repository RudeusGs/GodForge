using System.Data.Common;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Metadata;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Analysis.Gdscript;
using GodForge.Infrastructure.Persistence;
using GodForge.Infrastructure.Persistence.Repositories;
using GodForge.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GodForge.IntegrationTests.Intelligence;

[Collection(PostgresPersistenceCollection.CollectionName)]
public sealed class SignalBatchingAndMetadataIdentityPostgresTests(PostgresPersistenceFixture fixture)
{
    private sealed class SqlCountingInterceptor : DbCommandInterceptor
    {
        public int ExecutedCommands { get; private set; }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            ExecutedCommands++;
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            ExecutedCommands++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result)
        {
            ExecutedCommands++;
            return base.ScalarExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            ExecutedCommands++;
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private GodForgeDbContext CreateContextWithInterceptor(DbCommandInterceptor interceptor)
    {
        var options = new DbContextOptionsBuilder<GodForgeDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(interceptor)
            .Options;
        return new GodForgeDbContext(options);
    }

    private static (User User, Organization Org, Project Project, GitRepository Repo, RepositorySnapshot Snap) BuildProjectGraph(
        string prefix,
        string commitSha,
        DateTimeOffset now)
    {
        var user = User.Create($"{prefix}-{Guid.NewGuid():N}@example.test", "Signal Tester", "hash", now);
        user.MarkEmailVerified(now);
        var org = Organization.Create($"{prefix} Org", $"{prefix}-org-{Guid.NewGuid():N}", user.Id, now);
        var project = Project.Create(org.Id, $"{prefix} Project", $"{prefix}-proj-{Guid.NewGuid():N}", null, "4.3", ProjectVisibility.Private, user.Id, now);
        var repo = GitRepository.CreateHosted(project.Id, $"http://forgejo.test/{prefix}/{Guid.NewGuid():N}.git", Guid.NewGuid().ToString("N"), "main", false, now);
        var snap = RepositorySnapshot.Create(repo.Id, commitSha, "main", now);
        return (user, org, project, repo, snap);
    }

    [Fact]
    public async Task GetSignalRelationshipsAsync_BatchesQueriesPerPage_WithExactTotalsOrderingLimitsAndConservativeCallbacks()
    {
        var now = DateTimeOffset.UtcNow;
        var commitSha = new string('7', 40);
        Guid projectId;

        await using (var seed = fixture.CreateContext())
        {
            var (user, org, project, repo, snap) = BuildProjectGraph("sig-batch", commitSha, now);
            var metaRun = MetadataRun.Create(project.Id, repo.Id, snap.Id, null, "full", now,
                $"p{GodotParserEngine.CurrentParserVersion}|r{GdscriptSymbolResolver.CurrentResolverVersion}");
            metaRun.MarkAsCompleted(12, 0, 0, 12, 0, 0, now);

            seed.AddRange(user, org, project, repo, snap, metaRun);
            projectId = project.Id;

            // Create 12 signals (page 1 = 10 signals, page 2 = 2 signals)
            for (var i = 1; i <= 12; i++)
            {
                var sigName = $"sig_{i:D2}";
                var sigId = $"sym:signal:{sigName}";
                seed.CodeSymbols.Add(CodeSymbol.Create(
                    repo.Id, snap.Id, metaRun.Id,
                    sigId, $"scripts/sig_{i:D2}.gd", "", CodeSymbolKinds.Signal,
                    sigName, $"Sig{i:D2}.{sigName}", null, $"scripts/sig_{i:D2}.gd",
                    null, $"signal {sigName}()", 1, 1, 1, 20, 1, 8, 1, 14, true, "h", "scripts",
                    GodotParserEngine.CurrentParserVersion));

                // Signal 1 has 105 emissions (tests >100 truncation + exact total count)
                var emitCount = i == 1 ? 105 : 2;
                for (var e = 1; e <= emitCount; e++)
                {
                    seed.CodeReferences.Add(CodeReference.Create(
                        repo.Id, snap.Id, metaRun.Id,
                        $"emit:{i:D2}:{e:D3}", $"scripts/emitter_{e:D3}.gd", null, sigId,
                        $"scripts/sig_{i:D2}.gd", sigName, CodeReferenceKinds.SignalEmit,
                        CodeResolutionStatuses.Resolved, null, 1, e, 1, e, 20, e, 1, e, 10,
                        "scripts", GdscriptSymbolResolver.CurrentResolverVersion));
                }

                // Unique-line connection + matching callback for every signal
                seed.CodeReferences.Add(CodeReference.Create(
                    repo.Id, snap.Id, metaRun.Id,
                    $"conn:{i:D2}:unique", $"scripts/listener_{i:D2}.gd", null, sigId,
                    $"scripts/sig_{i:D2}.gd", sigName, CodeReferenceKinds.SignalConnect,
                    CodeResolutionStatuses.Resolved, null, 1, 10, 1, 10, 30, 10, 1, 10, 10,
                    "scripts", GdscriptSymbolResolver.CurrentResolverVersion));
                seed.CodeReferences.Add(CodeReference.Create(
                    repo.Id, snap.Id, metaRun.Id,
                    $"cb:{i:D2}:unique", $"scripts/listener_{i:D2}.gd", null, $"sym:fn:on_{sigName}",
                    $"scripts/handler_{i:D2}.gd", $"_on_{sigName}", CodeReferenceKinds.CallbackReference,
                    CodeResolutionStatuses.Resolved, null, 1, 10, 20, 10, 35, 10, 20, 10, 35,
                    "scripts", GdscriptSymbolResolver.CurrentResolverVersion));
            }

            // Ambiguous shared line: BOTH sig_02 and sig_03 connect on scripts/shared.gd:42 -> callback on line 42 MUST NOT be conservatively matched!
            seed.CodeReferences.Add(CodeReference.Create(
                repo.Id, snap.Id, metaRun.Id,
                "conn:02:shared", "scripts/shared.gd", null, "sym:signal:sig_02",
                "scripts/sig_02.gd", "sig_02", CodeReferenceKinds.SignalConnect,
                CodeResolutionStatuses.Resolved, null, 1, 42, 1, 42, 20, 42, 1, 42, 10,
                "scripts", GdscriptSymbolResolver.CurrentResolverVersion));
            seed.CodeReferences.Add(CodeReference.Create(
                repo.Id, snap.Id, metaRun.Id,
                "conn:03:shared", "scripts/shared.gd", null, "sym:signal:sig_03",
                "scripts/sig_03.gd", "sig_03", CodeReferenceKinds.SignalConnect,
                CodeResolutionStatuses.Resolved, null, 1, 42, 25, 42, 45, 42, 25, 42, 35,
                "scripts", GdscriptSymbolResolver.CurrentResolverVersion));
            seed.CodeReferences.Add(CodeReference.Create(
                repo.Id, snap.Id, metaRun.Id,
                "cb:ambiguous:42", "scripts/shared.gd", null, "sym:fn:ambiguous",
                "scripts/ambiguous.gd", "_on_ambiguous", CodeReferenceKinds.CallbackReference,
                CodeResolutionStatuses.Resolved, null, 1, 42, 50, 42, 65, 42, 50, 42, 65,
                "scripts", GdscriptSymbolResolver.CurrentResolverVersion));

            await seed.SaveChangesAsync();
        }

        var interceptor = new SqlCountingInterceptor();
        await using var queryCtx = CreateContextWithInterceptor(interceptor);
        var store = new ProjectIntelligenceStore(queryCtx);

        var page1 = await store.GetSignalRelationshipsAsync(projectId, commitSha, null, CancellationToken.None, page: 1);

        // Before batching: 4 + (10 * 5) = 54 SQL commands. After batching: <= 8 SQL commands for all 10 signals!
        Assert.InRange(interceptor.ExecutedCommands, 1, 8);
        Assert.Equal(12, page1.TotalItems);
        Assert.Equal(10, page1.Items.Count);

        // Deterministic ordering: sig_01 .. sig_10
        Assert.Equal("sig_01", page1.Items[0].SignalName);
        Assert.Equal("sig_10", page1.Items[9].SignalName);

        // Signal 1: exact total 105, bounded emitters 100, truncated = true, unique-line callback matched
        var s1 = page1.Items[0];
        Assert.Equal(105, s1.EmissionCount);
        Assert.Equal(100, s1.Emissions.Count);
        Assert.Equal("scripts/emitter_001.gd", s1.Emissions[0].SourceFilePath);
        Assert.Equal("scripts/emitter_100.gd", s1.Emissions[99].SourceFilePath);
        Assert.True(s1.IsTruncated);
        Assert.Single(s1.Callbacks);
        Assert.Equal(["scripts/handler_01.gd"], s1.ReceiverFilePaths);

        // Signal 2 & 3: 2 connections each (unique + shared), but conservative callback excludes ambiguous line 42!
        var s2 = page1.Items[1];
        Assert.Equal(2, s2.ConnectionCount);
        Assert.False(s2.IsTruncated);
        Assert.Single(s2.Callbacks);
        Assert.Equal("cb:02:unique", s2.Callbacks[0].ReferenceId);

        var s3 = page1.Items[2];
        Assert.Equal(2, s3.ConnectionCount);
        Assert.Single(s3.Callbacks);
        Assert.Equal("cb:03:unique", s3.Callbacks[0].ReferenceId);
    }

    [Fact]
    public async Task PersistAndLoadParsedMetadata_VerifiesParserAndResolverIdentity_RebuildsIncompatibleWithoutRelabeling()
    {
        var now = DateTimeOffset.UtcNow;
        var commitSha = new string('8', 40);
        Guid projectId, repoId, snapId;

        await using (var seed = fixture.CreateContext())
        {
            var (user, org, project, repo, snap) = BuildProjectGraph("meta-id", commitSha, now);
            seed.AddRange(user, org, project, repo, snap);
            await seed.SaveChangesAsync();
            projectId = project.Id;
            repoId = repo.Id;
            snapId = snap.Id;
        }

        var health = new EvaluatedHealthResult(
            DeterministicHealthEngine.CurrentRuleSetVersion,
            95,
            new HealthCategoryScores(95, 95, 95, 95, 95),
            0, 0, 0,
            [],
            new HashSet<string>());

        var oldResolverParse = new GodotParseResult(
            ParserVersion: GodotParserEngine.CurrentParserVersion,
            ValidationStatus: "valid",
            HasProjectGodot: true,
            ProjectName: "Meta Project",
            GodotVersion: "4.3",
            MainScene: null,
            InputHash: "hash-v2-r2",
            TotalFileCount: 1,
            TotalBytes: 100,
            Scenes: [],
            Scripts: [new ParsedScript("scripts/hero.gd", "Hero", "Node", 10, 1, 0, 0, "h1", [])],
            Resources: [],
            Assets: [],
            Dependencies: [],
            Diagnostics: [],
            ResolverVersion: "2.0.0");

        Guid oldMetaId;
        await using (var ctx1 = fixture.CreateContext())
        {
            var store = new ProjectIntelligenceStore(ctx1);
            oldMetaId = await store.PersistParsedMetadataAsync(projectId, repoId, snapId, null, commitSha, oldResolverParse, health, now);
            var run1 = AnalysisRun.Create(projectId, repoId, snapId, oldMetaId, null, now,
                GodotParserEngine.CurrentParserVersion, DeterministicHealthEngine.CurrentRuleSetVersion, "current-default-v1", "full", "hash-v2-r2");
            run1.MarkAsCompleted(now);
            ctx1.AnalysisRuns.Add(run1);
            await ctx1.SaveChangesAsync();
        }

        // 1. Loading baseline with current resolver 3.0.0 MUST reject the older 2.0.0 index (return null, never relabel!)
        await using (var ctx2 = fixture.CreateContext())
        {
            var store = new ProjectIntelligenceStore(ctx2);
            var loaded = await store.LoadParsedMetadataAsync(
                projectId, repoId, commitSha,
                GodotParserEngine.CurrentParserVersion,
                CancellationToken.None,
                GdscriptSymbolResolver.CurrentResolverVersion);
            Assert.Null(loaded);

            // Architecture overview reports actual persisted 2.0.0 resolver, NOT relabeled 3.0.0!
            var overview = await store.GetArchitectureOverviewAsync(projectId, commitSha);
            Assert.NotNull(overview);
            Assert.Equal("2.0.0", overview.ResolverVersion);
        }

        // 2. Persisting with current parser 2.0.0 + resolver 3.0.0 safely rebuilds a NEW MetadataRun (retiring old run)
        var currentParse = oldResolverParse with
        {
            InputHash = "hash-v2-r3",
            ResolverVersion = GdscriptSymbolResolver.CurrentResolverVersion
        };

        Guid rebuiltMetaId;
        await using (var ctx3 = fixture.CreateContext())
        {
            var store = new ProjectIntelligenceStore(ctx3);
            rebuiltMetaId = await store.PersistParsedMetadataAsync(projectId, repoId, snapId, null, commitSha, currentParse, health, now.AddMinutes(1));
            Assert.NotEqual(oldMetaId, rebuiltMetaId);

            var run2 = AnalysisRun.Create(projectId, repoId, snapId, rebuiltMetaId, null, now.AddMinutes(1),
                GodotParserEngine.CurrentParserVersion, DeterministicHealthEngine.CurrentRuleSetVersion, "current-default-v1", "full", "hash-v2-r3");
            run2.MarkAsCompleted(now.AddMinutes(1));
            ctx3.AnalysisRuns.Add(run2);
            await ctx3.SaveChangesAsync();
        }

        // 3. Now LoadParsedMetadataAsync succeeds with exact persisted identity, and idempotent Persist reuses rebuiltMetaId
        await using (var ctx4 = fixture.CreateContext())
        {
            var store = new ProjectIntelligenceStore(ctx4);
            var loaded = await store.LoadParsedMetadataAsync(
                projectId, repoId, commitSha,
                GodotParserEngine.CurrentParserVersion,
                CancellationToken.None,
                GdscriptSymbolResolver.CurrentResolverVersion);
            Assert.NotNull(loaded);
            Assert.Equal(GodotParserEngine.CurrentParserVersion, loaded.ParserVersion);
            Assert.Equal(GdscriptSymbolResolver.CurrentResolverVersion, loaded.ResolverVersion);

            var reusedId = await store.PersistParsedMetadataAsync(projectId, repoId, snapId, null, commitSha, currentParse, health, now.AddMinutes(2));
            Assert.Equal(rebuiltMetaId, reusedId);
        }
    }
}
