using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Common.Models.Messages;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Repo;
using GodForge.Infrastructure.Analysis;

namespace GodForge.Worker.Handlers.Stages;

public sealed class RepositoryAnalysisPersistenceStage
{
    private readonly IRepositorySnapshotRepository _snapshots;
    private readonly IHealthReportRepository _healthReports;
    private readonly IDependencyGraphSnapshotRepository _graphs;
    private readonly IAnalysisRunRepository _runs;
    private readonly IDependencyGraphBuilder _graphBuilder;
    private readonly IClock _clock;
    private readonly IGodotParserEngine? _parser;
    private readonly IDeterministicHealthEngine? _healthEngine;
    private readonly IProjectIntelligenceStore? _intelligence;
    private readonly IUnitOfWork? _unitOfWork;

    public RepositoryAnalysisPersistenceStage(
        IRepositorySnapshotRepository snapshots,
        IHealthReportRepository healthReports,
        IDependencyGraphSnapshotRepository graphs,
        IAnalysisRunRepository runs,
        IDependencyGraphBuilder graphBuilder,
        IClock clock,
        IGodotParserEngine? parser = null,
        IDeterministicHealthEngine? healthEngine = null,
        IProjectIntelligenceStore? intelligence = null,
        IUnitOfWork? unitOfWork = null)
    {
        _snapshots = snapshots;
        _healthReports = healthReports;
        _graphs = graphs;
        _runs = runs;
        _graphBuilder = graphBuilder;
        _clock = clock;
        _parser = parser;
        _healthEngine = healthEngine;
        _intelligence = intelligence;
        _unitOfWork = unitOfWork;
    }

    public async Task<AnalysisRun> StageAsync(
        RepositoryAnalysisJobMessage message,
        Job job,
        GitRepository repository,
        RepositoryDeterministicStageResult stageResult,
        CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var existingWithCommit = await _runs.GetByJobIdWithCommitAsync(job.Id, cancellationToken);
        if (existingWithCommit is { } existingEntry)
        {
            var existingRun = existingEntry.Run;
            if (existingRun.ProjectId != message.ProjectId || existingRun.RepositoryId != repository.Id)
                throw new InvalidOperationException("The existing analysis run does not match the claimed job payload.");

            var existingCommitSha = existingEntry.CommitSha;
            var sameCommit = !string.IsNullOrWhiteSpace(existingCommitSha) &&
                string.Equals(existingCommitSha, stageResult.Sync.CommitSha, StringComparison.OrdinalIgnoreCase);

            if (sameCommit)
            {
                if (existingRun.Status == Domain.Enums.RunStatus.Failed)
                    existingRun.RestartForResume(now);
                return existingRun;
            }

            // Never reuse a staged AnalysisRun across different commits (or unverified commits).
            // Finalize and detach the superseded run so ux_analysis_runs_job permits a fresh run for the new commit.
            if (existingRun.Status == Domain.Enums.RunStatus.Running)
                existingRun.MarkAsFailed(now);
            existingRun.DetachFromJob();
            if (_unitOfWork is not null)
                await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        var snapshot = await _snapshots.GetByCommitAsync(
            repository.Id,
            stageResult.Sync.CommitSha,
            cancellationToken);
        if (snapshot is null)
        {
            snapshot = RepositorySnapshot.Create(
                repository.Id,
                stageResult.Sync.CommitSha,
                stageResult.Sync.Branch,
                now);
            await _snapshots.AddAsync(snapshot, cancellationToken);
        }

        Guid? metadataRunId = null;
        GodotParseResult? parsed = null;
        EvaluatedHealthResult? evaluatedHealth = null;
        var executionMode = "full";
        int? reparsedFileCount = null;
        int? reusedFileCount = null;
        double? parseDurationMs = null;
        string? fallbackReason = null;

        if (_parser is not null && Directory.Exists(stageResult.Sync.WorkspacePath))
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!string.IsNullOrWhiteSpace(stageResult.Sync.PreviousCommitSha) &&
                stageResult.Sync.ChangedRelativePaths is { Count: > 0 } changedList &&
                _intelligence is not null)
            {
                var previousParsed = await _intelligence.LoadParsedMetadataAsync(
                    message.ProjectId,
                    repository.Id,
                    stageResult.Sync.PreviousCommitSha,
                    GodotParserEngine.CurrentParserVersion,
                    cancellationToken,
                    GodForge.Infrastructure.Analysis.Gdscript.GdscriptSymbolResolver.CurrentResolverVersion);

                if (previousParsed is not null)
                {
                    var inc = await _parser.ParseIncrementalAsync(
                        stageResult.Sync.WorkspacePath,
                        changedList.ToHashSet(StringComparer.Ordinal),
                        previousParsed,
                        cancellationToken);
                    parsed = inc.Result;
                    executionMode = inc.ExecutionMode;
                    reparsedFileCount = inc.ReparsedFileCount;
                    reusedFileCount = inc.ReusedFileCount;
                    if (executionMode != "incremental")
                        fallbackReason = "parser_safety_fallback";
                }
                else
                {
                    parsed = await _parser.ParseWorkspaceAsync(stageResult.Sync.WorkspacePath, cancellationToken);
                    reparsedFileCount = parsed.TotalFileCount;
                    reusedFileCount = 0;
                    fallbackReason = "previous_baseline_unavailable";
                }
            }
            else
            {
                parsed = await _parser.ParseWorkspaceAsync(stageResult.Sync.WorkspacePath, cancellationToken);
                reparsedFileCount = parsed.TotalFileCount;
                reusedFileCount = 0;
                fallbackReason = string.IsNullOrWhiteSpace(stageResult.Sync.PreviousCommitSha)
                    ? "initial_revision"
                    : "git_diff_unavailable";
            }

            sw.Stop();
            parseDurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
            GodForge.Infrastructure.Observability.GodForgeMetrics.ParserDurationMs.Record(sw.Elapsed.TotalMilliseconds);
            GodForge.Infrastructure.Observability.GodForgeMetrics.IncrementalParseRuns.Add(1, new KeyValuePair<string, object?>("mode", executionMode));
        }

        var analysisProfileKey = string.IsNullOrWhiteSpace(message.AnalysisProfile) ||
            string.Equals(message.AnalysisProfile, "health_overview", StringComparison.OrdinalIgnoreCase)
            ? "current-default-v1"
            : message.AnalysisProfile.Trim();

        var analysisRun = AnalysisRun.Create(
            message.ProjectId,
            repository.Id,
            snapshot.Id,
            null,
            job.Id,
            now,
            parsed?.ParserVersion ?? GodotParserEngine.CurrentParserVersion,
            DeterministicHealthEngine.CurrentRuleSetVersion,
            analysisProfileKey,
            executionMode,
            parsed?.InputHash ?? stageResult.Context.InputHash);

        var graphResult = await _graphBuilder.BuildAsync(
            message.ProjectId,
            repository.Id,
            snapshot.Id,
            analysisRun.Id,
            stageResult.Sync.WorkspacePath,
            cancellationToken);

        await _graphs.AddSnapshotAsync(graphResult.Snapshot, cancellationToken);
        await _graphs.AddNodesAsync(graphResult.Nodes, cancellationToken);
        await _graphs.AddEdgesAsync(graphResult.Edges, cancellationToken);

        if (parsed is not null && _healthEngine is not null)
        {
            var adjacency = graphResult.Edges
                .GroupBy(e => e.SourceNodeKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(x => x.TargetNodeKey).ToList(), StringComparer.OrdinalIgnoreCase);
            var cycles = DependencyGraphBuilder.DetectCycles(graphResult.Nodes.Select(n => n.NodeKey).ToList(), adjacency);
            var activeSuppressions = _intelligence is not null
                ? await _intelligence.GetActiveSuppressionKeysAsync(message.ProjectId, now, cancellationToken)
                : new HashSet<string>(StringComparer.Ordinal);

            evaluatedHealth = _healthEngine.Evaluate(parsed, graphResult.Snapshot.CycleCount, cycles, activeSuppressions);
            if (_intelligence is not null)
            {
                metadataRunId = await _intelligence.PersistParsedMetadataAsync(
                    message.ProjectId, repository.Id, snapshot.Id, job.Id,
                    stageResult.Sync.CommitSha, parsed, evaluatedHealth, now, cancellationToken, executionMode);
            }
        }

        if (metadataRunId.HasValue)
        {
            analysisRun.AttachMetadataRun(metadataRunId.Value);
        }

        await _runs.AddAsync(analysisRun, cancellationToken);

        HealthReport healthReport;
        List<HealthIssue> issues;

        if (evaluatedHealth is not null)
        {
            var summaryJson = JsonSerializer.Serialize(new
            {
                parserVersion = parsed?.ParserVersion,
                ruleSetVersion = evaluatedHealth.RuleSetVersion,
                validationStatus = parsed?.ValidationStatus,
                executionMode,
                reparsedFileCount,
                reusedFileCount,
                parseDurationMs,
                fallbackReason,
                categories = new
                {
                    structure = evaluatedHealth.Categories.Structure,
                    dependency = evaluatedHealth.Categories.Dependency,
                    asset = evaluatedHealth.Categories.Asset,
                    security = evaluatedHealth.Categories.Security,
                    maintainability = evaluatedHealth.Categories.Maintainability
                },
                deterministic = stageResult.Deterministic
            });

            healthReport = HealthReport.Create(
                message.ProjectId, repository.Id, snapshot.Id, analysisRun.Id, job.Id,
                evaluatedHealth.OverallScore, evaluatedHealth.Findings.Count,
                evaluatedHealth.CriticalCount, evaluatedHealth.WarningCount, evaluatedHealth.InfoCount,
                summaryJson, now);

            issues = evaluatedHealth.Findings.Select(f => HealthIssue.Create(
                healthReport.Id, null, f.RuleCode, f.Severity, f.FilePath, f.NodePath, f.Message,
                JsonSerializer.Serialize(new
                {
                    stableFindingKey = f.StableFindingKey,
                    category = f.Category,
                    ruleVersion = f.RuleVersion,
                    recommendation = f.Recommendation,
                    evidence = f.EvidenceJson
                }),
                f.IsSuppressed, now)).ToList();
        }
        else
        {
            var criticals = stageResult.Deterministic.Findings.Count(finding => finding.Severity == "critical");
            var warnings = stageResult.Deterministic.Findings.Count(finding => finding.Severity == "warning");
            var infos = stageResult.Deterministic.Findings.Count(finding => finding.Severity == "info");
            var score = Math.Max(0, 100 - (criticals * 10) - (warnings * 2));

            healthReport = HealthReport.Create(
                message.ProjectId, repository.Id, snapshot.Id, analysisRun.Id, job.Id,
                score, stageResult.Deterministic.Findings.Count, criticals, warnings, infos,
                JsonSerializer.Serialize(stageResult.Deterministic), now);

            issues = stageResult.Deterministic.Findings.Select(finding => HealthIssue.Create(
                healthReport.Id, null, finding.Code, finding.Severity, finding.FilePath, null, finding.Message,
                null, false, now)).ToList();
        }

        await _healthReports.AddReportAsync(healthReport, cancellationToken);
        await _healthReports.AddIssuesAsync(issues, cancellationToken);

        snapshot.MarkAsReady(JsonSerializer.Serialize(new
        {
            deterministic = stageResult.Deterministic,
            context = new
            {
                stageResult.Context.InputHash,
                stageResult.Context.IncludedFileCount,
                stageResult.Context.SkippedFileCount,
                stageResult.Context.WasTruncated,
                stageResult.Context.Warnings
            }
        }));

        return analysisRun;
    }
}
