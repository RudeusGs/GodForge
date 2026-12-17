using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Application.Features.Intelligence.Queries;
using GodForge.Domain.Common;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Analysis.Gdscript;
using GodForge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Reports;

/// <summary>
/// Generates canonical, versioned, evidence-backed AI Context Exports directly from authorized
/// PostgreSQL analysis records in JSON, XML, Markdown, and Structured ZIP Context Pack formats.
/// Never calls any external LLM API and never serializes truncated UI state.
/// </summary>
public sealed class AiContextExportGenerator(
    GodForgeDbContext context,
    IProjectExplorationStore exploration,
    IProjectIntelligenceStore intelligence,
    IAiAnalysisRepository aiRepository,
    ISecretRedactor secretRedactor,
    IClock clock,
    IHostedGitService? hostedGit = null,
    ILinkedRepositoryBrowser? linkedBrowser = null) : IAiContextExportGenerator
{
    public const string CurrentSchemaVersion = "1.0";
    private const int DbBatchSize = 1000;
    private const int MaxSourceFileBytes = 256 * 1024;
    private const string RedactionDisclaimer = "Automated secret scanning and redaction is best-effort and does not guarantee every secret or credential has been detected. Review exported source files before sharing with external AI services.";

    private static readonly JsonSerializerOptions PrettyJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly JsonSerializerOptions CompactJson = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    private sealed record ExportSourceEntry(
        string FilePath,
        string Status, // available | redacted | unavailable | skipped_binary | skipped_policy
        string? Content,
        int SizeBytes,
        bool IsRedacted,
        int RedactedCount,
        IReadOnlyList<string> RedactedCategories,
        string? Note);

    private sealed record CanonicalContextDocument(
        string SchemaVersion,
        object Project,
        object Provenance,
        object Scope,
        object Completeness,
        ArchitectureSummaryDto? Architecture,
        IReadOnlyList<string> DirectoryTree,
        IReadOnlyList<CodeModuleDto> Modules,
        IReadOnlyList<CodeModuleEdgeDto> ModuleEdges,
        IReadOnlyList<FilteredGraphNodeDto> GraphNodes,
        IReadOnlyList<FilteredGraphEdgeDto> GraphEdges,
        IReadOnlyList<CodeSymbolDto> Symbols,
        IReadOnlyList<CodeReferenceDto> References,
        IReadOnlyList<SignalRelationshipDto> Signals,
        IReadOnlyList<SceneSummaryDto> Scenes,
        RevisionHealthDto? Health,
        IReadOnlyList<HealthFindingItemDto> Findings,
        IReadOnlyList<ValidationDiagnosticDto> Diagnostics,
        object? AiAdvisory,
        object? RevisionDiff,
        IReadOnlyList<ExportSourceEntry> SourceFiles,
        IReadOnlyList<string> ExternalScopeNodeKeys,
        IReadOnlyList<string> ExcludedReasons,
        IReadOnlyList<string> KnownLimitations);

    public async Task<AiContextExportArtifactResult> GenerateToTempFileAsync(
        Guid projectId,
        Guid exportId,
        Guid actorUserId,
        AiContextExportRequest request,
        Func<int, string, CancellationToken, Task>? reportProgress,
        CancellationToken cancellationToken = default)
    {
        if (reportProgress is not null)
            await reportProgress(10, "Resolving immutable revision and canonical analysis scope.", cancellationToken);

        var project = await context.Projects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == projectId && p.DeletedAt == null, cancellationToken)
            ?? throw new InvalidOperationException("Project was not found.");

        var repo = await context.GitRepositories.AsNoTracking()
            .Where(r => r.ProjectId == projectId && r.DeletedAt == null)
            .OrderByDescending(r => r.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var requestedCommit = string.IsNullOrWhiteSpace(request.CommitSha) ? "latest" : request.CommitSha.Trim();
        var summary = await exploration.GetArchitectureSummaryAsync(projectId, requestedCommit, cancellationToken)
            ?? throw new InvalidOperationException("Completed analysis for the requested revision is missing.");

        var commitSha = summary.CommitSha;
        var snap = await context.RepositorySnapshots.AsNoTracking()
            .Where(s => s.CommitHash == commitSha &&
                        (repo != null
                            ? s.RepositoryId == repo.Id
                            : context.GitRepositories.Any(r => r.Id == s.RepositoryId && r.ProjectId == projectId)))
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Repository snapshot was not found.");

        var meta = await context.MetadataRuns.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.SnapshotId == snap.Id && m.Status == RunStatus.Completed)
            .OrderByDescending(m => m.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var graphSnap = await context.DependencyGraphSnapshots.AsNoTracking()
            .Where(g => g.ProjectId == projectId && g.SnapshotId == snap.Id)
            .OrderByDescending(g => g.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var analysisRunId = await context.AnalysisRuns.AsNoTracking()
            .Where(a => a.ProjectId == projectId && a.SnapshotId == snap.Id && a.Status == RunStatus.Completed)
            .OrderByDescending(a => a.StartedAt)
            .Select(a => (Guid?)a.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var sections = request.Sections ?? new AiContextExportSections();
        var scope = (request.Scope ?? "full_project").Trim().ToLowerInvariant();
        var format = (request.Format ?? "json").Trim().ToLowerInvariant();
        var preset = (request.Preset ?? "compact").Trim().ToLowerInvariant();
        var outputLocale = OutputLocales.TryNormalize(request.OutputLocale, out var normLoc) ? normLoc : OutputLocales.Default;
        var maxRecords = request.MaxRecords is > 0 ? request.MaxRecords.Value : 100_000;
        var projectRoot = summary.ProjectRootPath ?? string.Empty;

        if (reportProgress is not null)
            await reportProgress(25, "Collecting canonical graph, symbols, and references from database.", cancellationToken);

        // 1) Collect complete canonical nodes & edges (never capped by UI viewport!)
        var allRawNodes = graphSnap is null
            ? []
            : await context.DependencyGraphNodes.AsNoTracking()
                .Where(n => n.GraphSnapshotId == graphSnap.Id)
                .OrderBy(n => n.NodeKey)
                .ToListAsync(cancellationToken);

        var allRawEdges = graphSnap is null
            ? []
            : await context.DependencyGraphEdges.AsNoTracking()
                .Where(e => e.GraphSnapshotId == graphSnap.Id)
                .OrderBy(e => e.SourceNodeKey).ThenBy(e => e.TargetNodeKey).ThenBy(e => e.Relation)
                .ToListAsync(cancellationToken);

        var allModules = meta is null
            ? []
            : await context.CodeModules.AsNoTracking()
                .Where(m => m.SnapshotId == snap.Id && m.MetadataRunId == meta.Id)
                .OrderBy(m => m.ModuleKey)
                .Select(m => new CodeModuleDto(
                    m.ModuleKey, m.Label, m.DetectionBasis, m.FileCount, m.SceneCount, m.ScriptCount,
                    m.ResourceCount, m.AssetCount, m.SymbolCount, m.ReferenceCount))
                .ToListAsync(cancellationToken);

        var allModuleEdges = meta is null
            ? []
            : await context.CodeModuleEdges.AsNoTracking()
                .Where(e => e.SnapshotId == snap.Id && e.MetadataRunId == meta.Id)
                .OrderBy(e => e.SourceModuleKey).ThenBy(e => e.TargetModuleKey).ThenBy(e => e.RelationKind)
                .Select(e => new CodeModuleEdgeDto(e.SourceModuleKey, e.TargetModuleKey, e.RelationKind, e.ReferenceCount, e.FileEdgeCount))
                .ToListAsync(cancellationToken);

        // 2) Determine authorized scope file set via deterministic smart context selection
        var selectedFileSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var boundaryExternalFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var excludedReasons = new List<string>();
        var isFullProjectScope = scope == "full_project";

        var nodeInfoMap = new Dictionary<string, (string NodeKey, string NodeType, string Subtype, string Path, string Label, string ModuleKey, int InDeg, int OutDeg, bool Missing, bool Cycle)>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in allRawNodes)
        {
            var (inDeg, outDeg, isMissing, inCycle) = ParseMetrics(n.MetricsJson);
            var normPath = NormalizePath(n.FilePath ?? n.NodeKey);
            var subtype = GraphNodeSubtypes.Classify(n.NodeType, normPath);
            var modKey = CodeModuleProjection.ModuleKeyFor(normPath, projectRoot);
            nodeInfoMap[n.NodeKey] = (n.NodeKey, n.NodeType, subtype, normPath, n.Label, modKey, inDeg, outDeg, isMissing, inCycle);
        }

        IReadOnlyList<FilteredGraphNodeDto> scopedNodes;
        IReadOnlyList<FilteredGraphEdgeDto> scopedEdges;

        if (scope == "filtered_graph" && request.GraphFilter is not null)
        {
            // Fetch ALL matching records (not just page 1!) using batched server-side filter pagination
            var fullFiltered = await CollectAllFilteredGraphPagesAsync(projectId, request.GraphFilter with { CommitSha = commitSha }, maxRecords, excludedReasons, cancellationToken);
            scopedNodes = fullFiltered.Nodes;
            scopedEdges = fullFiltered.Edges;
            foreach (var n in scopedNodes)
            {
                if (!string.IsNullOrWhiteSpace(n.FilePath))
                {
                    if (n.IsExternalToScope) boundaryExternalFiles.Add(NormalizePath(n.FilePath));
                    else selectedFileSet.Add(NormalizePath(n.FilePath));
                }
            }
        }
        else if (isFullProjectScope)
        {
            foreach (var info in nodeInfoMap.Values)
                if (!string.IsNullOrEmpty(info.Path)) selectedFileSet.Add(info.Path);

            scopedNodes = nodeInfoMap.Values
                .OrderBy(n => n.NodeKey, StringComparer.OrdinalIgnoreCase)
                .Select(n => new FilteredGraphNodeDto(n.NodeKey, n.NodeType, n.Subtype, n.Path, n.Label, n.ModuleKey, n.InDeg, n.OutDeg, n.Missing, n.Cycle, 0, 0, false, false))
                .ToList();

            scopedEdges = allRawEdges
                .Where(e => nodeInfoMap.ContainsKey(e.SourceNodeKey) && nodeInfoMap.ContainsKey(e.TargetNodeKey))
                .Select(e =>
                {
                    var s = nodeInfoMap[e.SourceNodeKey];
                    var t = nodeInfoMap[e.TargetNodeKey];
                    return new FilteredGraphEdgeDto(
                        s.NodeKey, t.NodeKey, "file", e.Relation, 1, 0, 0, 0, 0, 0, 0, 0,
                        t.Missing ? CodeResolutionStatuses.Unresolved : CodeResolutionStatuses.Resolved,
                        s.Path, null, t.Missing, s.Cycle && t.Cycle,
                        !string.Equals(s.ModuleKey, t.ModuleKey, StringComparison.OrdinalIgnoreCase));
                })
                .ToList();
        }
        else
        {
            // Smart deterministic context selection for modules / file / symbol / neighborhood / change_impact / findings / revision_comparison
            var seedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (scope == "modules" && request.ModuleKeys is { Count: > 0 })
            {
                var modSet = new HashSet<string>(request.ModuleKeys, StringComparer.OrdinalIgnoreCase);
                foreach (var n in nodeInfoMap.Values.Where(v => modSet.Contains(v.ModuleKey)))
                    seedFiles.Add(n.Path);
            }
            if (request.FilePaths is { Count: > 0 })
            {
                foreach (var fp in request.FilePaths) seedFiles.Add(NormalizePath(fp));
            }
            if (!string.IsNullOrWhiteSpace(request.FocusNodeKey))
            {
                if (nodeInfoMap.TryGetValue(request.FocusNodeKey, out var fn)) seedFiles.Add(fn.Path);
                else seedFiles.Add(NormalizePath(request.FocusNodeKey));
            }
            if (request.SymbolIds is { Count: > 0 } && meta is not null)
            {
                var symIdArr = request.SymbolIds.ToArray();
                var symPaths = await context.CodeSymbols.AsNoTracking()
                    .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id && symIdArr.Contains(s.StableSymbolId))
                    .Select(s => s.FilePath)
                    .ToListAsync(cancellationToken);
                foreach (var sp in symPaths) seedFiles.Add(NormalizePath(sp));

                // Include caller & callee files for selected symbols directly
                var relPaths = await context.CodeReferences.AsNoTracking()
                    .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id &&
                                ((r.SourceSymbolId != null && symIdArr.Contains(r.SourceSymbolId)) ||
                                 (r.TargetSymbolId != null && symIdArr.Contains(r.TargetSymbolId))))
                    .Select(r => new { r.SourceFilePath, r.TargetFilePath })
                    .ToListAsync(cancellationToken);
                foreach (var rp in relPaths)
                {
                    if (!string.IsNullOrWhiteSpace(rp.SourceFilePath)) boundaryExternalFiles.Add(NormalizePath(rp.SourceFilePath));
                    if (!string.IsNullOrWhiteSpace(rp.TargetFilePath)) boundaryExternalFiles.Add(NormalizePath(rp.TargetFilePath));
                }
            }
            if (scope == "findings" && request.FindingIds is { Count: > 0 })
            {
                var parsedIds = request.FindingIds.Select(id => Guid.TryParse(id, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToArray();
                if (parsedIds.Length > 0)
                {
                    var fPaths = await context.HealthIssues.AsNoTracking()
                        .Where(f => parsedIds.Contains(f.Id) && f.FilePath != null &&
                                    context.HealthReports.Any(hr => hr.Id == f.ReportId && hr.ProjectId == projectId))
                        .Select(f => f.FilePath!)
                        .ToListAsync(cancellationToken);
                    foreach (var fp in fPaths) seedFiles.Add(NormalizePath(fp));
                }
            }
            if (scope == "revision_comparison" && !string.IsNullOrWhiteSpace(request.BaseCommitSha))
            {
                var comp = await intelligence.CompareRevisionsAsync(projectId, request.BaseCommitSha, commitSha, clock.UtcNow, cancellationToken);
                if (comp is not null)
                {
                    foreach (var d in comp.SceneChanges) seedFiles.Add(NormalizePath(d.ScenePath));
                    foreach (var f in comp.AddedFiles) seedFiles.Add(NormalizePath(f));
                    foreach (var f in comp.RemovedFiles) seedFiles.Add(NormalizePath(f));
                }
            }

            foreach (var sf in seedFiles) selectedFileSet.Add(sf);

            // Bounded transitive traversal (BFS) for neighborhood / change_impact / boundary dependencies
            var depth = Math.Clamp(request.TraversalDepth, 1, 6);
            var direction = scope == "change_impact" ? "incoming" : (request.Direction ?? "both").ToLowerInvariant();
            var frontier = new Queue<(string Path, int Dist)>();
            var visited = new HashSet<string>(seedFiles, StringComparer.OrdinalIgnoreCase);
            foreach (var sf in seedFiles) frontier.Enqueue((sf, 0));

            var outByPath = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var inByPath = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in allRawEdges)
            {
                if (!nodeInfoMap.TryGetValue(e.SourceNodeKey, out var s) || !nodeInfoMap.TryGetValue(e.TargetNodeKey, out var t)) continue;
                if (!outByPath.TryGetValue(s.Path, out var oList)) outByPath[s.Path] = oList = [];
                oList.Add(t.Path);
                if (!inByPath.TryGetValue(t.Path, out var iList)) inByPath[t.Path] = iList = [];
                iList.Add(s.Path);
            }

            while (frontier.Count > 0)
            {
                var (curr, dist) = frontier.Dequeue();
                if (dist >= depth) continue;
                IEnumerable<string> nexts = direction switch
                {
                    "outgoing" => outByPath.GetValueOrDefault(curr) ?? [],
                    "incoming" => inByPath.GetValueOrDefault(curr) ?? [],
                    _ => (outByPath.GetValueOrDefault(curr) ?? []).Concat(inByPath.GetValueOrDefault(curr) ?? [])
                };
                foreach (var nxt in nexts)
                {
                    if (visited.Add(nxt))
                    {
                        if (!selectedFileSet.Contains(nxt))
                            boundaryExternalFiles.Add(nxt);
                        frontier.Enqueue((nxt, dist + 1));
                    }
                }
            }

            var combinedFiles = new HashSet<string>(selectedFileSet, StringComparer.OrdinalIgnoreCase);
            foreach (var bf in boundaryExternalFiles) combinedFiles.Add(bf);

            scopedNodes = nodeInfoMap.Values
                .Where(n => combinedFiles.Contains(n.Path))
                .OrderBy(n => n.NodeKey, StringComparer.OrdinalIgnoreCase)
                .Select(n => new FilteredGraphNodeDto(
                    n.NodeKey, n.NodeType, n.Subtype, n.Path, n.Label, n.ModuleKey, n.InDeg, n.OutDeg, n.Missing, n.Cycle, 0, 0,
                    IsExternalToScope: !selectedFileSet.Contains(n.Path),
                    IsFocus: seedFiles.Contains(n.Path)))
                .ToList();

            var scopedNodeKeys = new HashSet<string>(scopedNodes.Select(n => n.NodeKey), StringComparer.OrdinalIgnoreCase);
            scopedEdges = allRawEdges
                .Where(e => scopedNodeKeys.Contains(e.SourceNodeKey) && scopedNodeKeys.Contains(e.TargetNodeKey))
                .Select(e =>
                {
                    var s = nodeInfoMap[e.SourceNodeKey];
                    var t = nodeInfoMap[e.TargetNodeKey];
                    return new FilteredGraphEdgeDto(
                        s.NodeKey, t.NodeKey, "file", e.Relation, 1, 0, 0, 0, 0, 0, 0, 0,
                        t.Missing ? CodeResolutionStatuses.Unresolved : CodeResolutionStatuses.Resolved,
                        s.Path, null, t.Missing, s.Cycle && t.Cycle,
                        !string.Equals(s.ModuleKey, t.ModuleKey, StringComparison.OrdinalIgnoreCase));
                })
                .ToList();
        }

        var allIncludedFiles = new HashSet<string>(selectedFileSet, StringComparer.OrdinalIgnoreCase);
        foreach (var bf in boundaryExternalFiles) allIncludedFiles.Add(bf);

        if (reportProgress is not null)
            await reportProgress(45, "Streaming symbols, references, signals, and findings in bounded batches.", cancellationToken);

        // 3) Stream symbols & references in bounded DB batches (NEVER truncating silently!)
        var hitTechnicalLimit = false;
        var symbols = new List<CodeSymbolDto>();
        var references = new List<CodeReferenceDto>();

        if (meta is not null && sections.Symbols)
        {
            var symQuery = context.CodeSymbols.AsNoTracking()
                .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id)
                .OrderBy(s => s.FilePath).ThenBy(s => s.DeclarationStartLine).ThenBy(s => s.StableSymbolId);

            var offset = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = await symQuery.Skip(offset).Take(DbBatchSize).ToListAsync(cancellationToken);
                if (batch.Count == 0) break;
                offset += batch.Count;

                foreach (var s in batch)
                {
                    var np = NormalizePath(s.FilePath);
                    if (!isFullProjectScope && !allIncludedFiles.Contains(np)) continue;
                    if (symbols.Count >= maxRecords)
                    {
                        hitTechnicalLimit = true;
                        excludedReasons.Add($"Symbol export reached configured maxRecords budget ({maxRecords}).");
                        break;
                    }
                    symbols.Add(new CodeSymbolDto(
                        s.StableSymbolId, np, s.SymbolKind, s.Name, s.QualifiedName, s.ParentSymbolId,
                        s.ScopePath, s.DeclaredType, s.Signature,
                        new CodeRangeDto(s.DeclarationStartLine, s.DeclarationStartColumn, s.DeclarationEndLine, s.DeclarationEndColumn),
                        new CodeRangeDto(s.IdentifierStartLine, s.IdentifierStartColumn, s.IdentifierEndLine, s.IdentifierEndColumn),
                        s.ModuleKey));
                }
                if (hitTechnicalLimit || batch.Count < DbBatchSize) break;
            }
        }

        if (meta is not null && sections.References)
        {
            var refQuery = context.CodeReferences.AsNoTracking()
                .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id)
                .OrderBy(r => r.SourceFilePath).ThenBy(r => r.RangeStartLine).ThenBy(r => r.ReferenceId);

            var offset = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batch = await refQuery.Skip(offset).Take(DbBatchSize).ToListAsync(cancellationToken);
                if (batch.Count == 0) break;
                offset += batch.Count;

                foreach (var r in batch)
                {
                    var sp = NormalizePath(r.SourceFilePath);
                    var tp = NormalizePath(r.TargetFilePath);
                    if (!isFullProjectScope && !allIncludedFiles.Contains(sp) && (string.IsNullOrEmpty(tp) || !allIncludedFiles.Contains(tp)))
                        continue;
                    if (references.Count >= maxRecords)
                    {
                        hitTechnicalLimit = true;
                        excludedReasons.Add($"Reference export reached configured maxRecords budget ({maxRecords}).");
                        break;
                    }
                    references.Add(new CodeReferenceDto(
                        r.ReferenceId, sp, r.SourceSymbolId, r.TargetSymbolId, string.IsNullOrEmpty(tp) ? null : tp,
                        r.TargetName, r.ReferenceKind, r.ResolutionStatus,
                        sections.SourceEvidence ? r.EvidenceJson : null,
                        r.CandidateCount,
                        new CodeRangeDto(r.RangeStartLine, r.RangeStartColumn, r.RangeEndLine, r.RangeEndColumn),
                        new CodeRangeDto(r.IdentifierStartLine, r.IdentifierStartColumn, r.IdentifierEndLine, r.IdentifierEndColumn),
                        r.ModuleKey));
                }
                if (hitTechnicalLimit || batch.Count < DbBatchSize) break;
            }
        }

        // 4) Signals, Scenes, Health, Findings, Diagnostics, Optional AI Advisory, Optional Revision Diff
        var signals = new List<SignalRelationshipDto>();
        if (sections.Signals)
        {
            var sigPage = 1;
            while (sigPage <= 25)
            {
                var pagedSig = await intelligence.GetSignalRelationshipsAsync(projectId, commitSha, null, cancellationToken, sigPage);
                if (pagedSig.Items.Count == 0) break;
                foreach (var sig in pagedSig.Items)
                {
                    if (!isFullProjectScope && !allIncludedFiles.Contains(NormalizePath(sig.DeclaringFilePath)))
                        continue;
                    signals.Add(sig);
                }
                if (sigPage * pagedSig.PageSize >= pagedSig.TotalItems) break;
                sigPage++;
            }
        }

        var scenes = new List<SceneSummaryDto>();
        if (sections.SceneHierarchy)
        {
            var scenePage = 1;
            while (scenePage <= 50)
            {
                var pagedScenes = await intelligence.GetScenesAsync(projectId, commitSha, null, scenePage, 100, cancellationToken);
                if (pagedScenes.Items.Count == 0) break;
                foreach (var s in pagedScenes.Items)
                {
                    if (isFullProjectScope || allIncludedFiles.Contains(NormalizePath(s.FilePath)))
                        scenes.Add(s);
                }
                if (scenePage * pagedScenes.PageSize >= pagedScenes.TotalItems) break;
                scenePage++;
            }
        }

        RevisionHealthDto? health = null;
        IReadOnlyList<HealthFindingItemDto> findings = [];
        if (sections.HealthReport || sections.Findings)
        {
            var fullHealth = await intelligence.GetRevisionHealthAsync(projectId, commitSha, cancellationToken);
            if (sections.HealthReport) health = fullHealth;
            if (sections.Findings && fullHealth is not null)
            {
                findings = fullHealth.Findings
                    .Where(f => isFullProjectScope || string.IsNullOrWhiteSpace(f.FilePath) || allIncludedFiles.Contains(NormalizePath(f.FilePath)))
                    .ToList();
            }
        }

        IReadOnlyList<ValidationDiagnosticDto> diagnostics = [];
        if (sections.Diagnostics)
        {
            var val = await intelligence.GetRevisionValidationAsync(projectId, commitSha, cancellationToken);
            if (val is not null)
            {
                diagnostics = val.Diagnostics
                    .Where(d => isFullProjectScope || allIncludedFiles.Contains(NormalizePath(d.FilePath)))
                    .ToList();
            }
        }

        object? aiAdvisoryObj = null;
        if (sections.AiAdvisory)
        {
            var completedAi = await aiRepository.GetLatestCompletedByCommitAndLocaleAsync(projectId, commitSha, outputLocale, cancellationToken);
            if (completedAi is not null)
            {
                aiAdvisoryObj = new
                {
                    runId = completedAi.Id,
                    outputLocale = completedAi.OutputLocale,
                    provider = completedAi.Provider,
                    model = completedAi.Model,
                    summary = completedAi.Summary,
                    advisoryNote = "Existing completed AI advisory included by explicit user request. Deterministic analysis remains authoritative."
                };
            }
        }

        object? revisionDiffObj = null;
        if (sections.RevisionChanges && !string.IsNullOrWhiteSpace(request.BaseCommitSha))
        {
            var comp = await intelligence.CompareRevisionsAsync(projectId, request.BaseCommitSha, commitSha, clock.UtcNow, cancellationToken);
            if (comp is not null)
            {
                revisionDiffObj = new
                {
                    baseCommitSha = comp.BaseCommitSha,
                    headCommitSha = comp.HeadCommitSha,
                    healthScoreDelta = comp.HealthScoreDelta,
                    addedFiles = comp.AddedFiles,
                    removedFiles = comp.RemovedFiles,
                    addedDependencies = comp.AddedDependencies,
                    removedDependencies = comp.RemovedDependencies,
                    newFindings = comp.NewFindings,
                    resolvedFindings = comp.ResolvedFindings,
                    sceneChanges = comp.SceneChanges,
                    unsupportedSemanticComparisons = new[]
                    {
                        "Cross-revision AST-level rename tracking and runtime dynamic call diffing are not claimed unless verified by deterministic symbol IDs."
                    }
                };
            }
        }

        if (reportProgress is not null)
            await reportProgress(70, "Preparing optional redacted source files and validating completeness.", cancellationToken);

        // 5) Optional authorized source retrieval + secret redaction (NEVER binary assets!)
        var sourceFiles = new List<ExportSourceEntry>();
        var totalRedactedSecrets = 0;
        if ((request.IncludeFullSource || request.IncludeSourceExcerpts) && repo is not null)
        {
            long sourceByteBudget = request.MaxBytes is > 0 ? Math.Min(request.MaxBytes.Value / 2, 10L * 1024 * 1024) : 5L * 1024 * 1024;
            long usedSourceBytes = 0;

            var candidatePaths = selectedFileSet
                .Where(IsAllowedTextSourcePath)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var filePath in candidatePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (usedSourceBytes >= sourceByteBudget)
                {
                    hitTechnicalLimit = true;
                    excludedReasons.Add($"Source export reached byte budget ({sourceByteBudget} bytes); remaining files omitted.");
                    break;
                }

                var blob = await TryReadAuthorizedBlobAsync(repo, commitSha, filePath, cancellationToken);
                if (blob is null)
                {
                    sourceFiles.Add(new ExportSourceEntry(filePath, "unavailable", null, 0, false, 0, [], "Source content is not currently cached or reachable for this immutable revision."));
                    continue;
                }

                if (blob.Size > MaxSourceFileBytes)
                {
                    sourceFiles.Add(new ExportSourceEntry(filePath, "skipped_policy", null, (int)blob.Size, false, 0, [], $"Exceeds per-file source export policy limit ({MaxSourceFileBytes} bytes)."));
                    continue;
                }

                var contentText = request.IncludeFullSource
                    ? blob.Content
                    : BuildFocusedExcerpt(blob.Content, symbols.Where(s => s.FilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase)), references.Where(r => r.SourceFilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase)));

                var redaction = secretRedactor.RedactWithReport(contentText);
                totalRedactedSecrets += redaction.RedactedCount;
                var utf8Len = Encoding.UTF8.GetByteCount(redaction.RedactedContent);
                usedSourceBytes += utf8Len;

                sourceFiles.Add(new ExportSourceEntry(
                    filePath,
                    redaction.RedactedCount > 0 ? "redacted" : "available",
                    redaction.RedactedContent,
                    utf8Len,
                    redaction.RedactedCount > 0,
                    redaction.RedactedCount,
                    redaction.MatchedCategories,
                    redaction.RedactedCount > 0 ? RedactionDisclaimer : null));
            }
        }

        var directoryTree = sections.DirectoryTree
            ? scopedNodes.Select(n => n.FilePath).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList()
            : [];

        var scopedModuleKeys = new HashSet<string>(scopedNodes.Select(n => n.ModuleKey), StringComparer.OrdinalIgnoreCase);
        var scopedModules = sections.Modules
            ? (isFullProjectScope ? allModules : allModules.Where(m => scopedModuleKeys.Contains(m.ModuleKey)).ToList())
            : [];
        var scopedModuleEdges = sections.ModuleDependencyGraph
            ? (isFullProjectScope ? allModuleEdges : allModuleEdges.Where(e => scopedModuleKeys.Contains(e.SourceModuleKey) || scopedModuleKeys.Contains(e.TargetModuleKey)).ToList())
            : [];

        // Mandatory completeness classification!
        var completenessStatus = hitTechnicalLimit
            ? "incomplete_technical_limit"
            : isFullProjectScope && sections.FileDependencyGraph && sections.Symbols && sections.References
                ? "complete_for_indexed_scope"
                : "partial_by_user_selection";

        var knownLimitations = new List<string>(summary.Limitations);
        if (request.IncludeFullSource || request.IncludeSourceExcerpts)
            knownLimitations.Add(RedactionDisclaimer);
        knownLimitations.Add("Binary assets (textures, audio, 3D models, fonts) are never embedded in AI context exports.");

        var now = clock.UtcNow;
        var doc = new CanonicalContextDocument(
            CurrentSchemaVersion,
            Project: new
            {
                projectId = project.Id,
                organizationId = project.OrganizationId,
                name = project.Name,
                slug = project.Slug,
                godotProjectRoot = projectRoot,
                godotVersion = summary.GodotVersion,
                mainScene = summary.MainScene
            },
            Provenance: new
            {
                commitSha,
                baseCommitSha = request.BaseCommitSha,
                snapshotId = snap.Id,
                metadataRunId = meta?.Id,
                graphSnapshotId = graphSnap?.Id,
                analysisRunId,
                parserVersion = summary.ParserVersion ?? GodotParserEngine.CurrentParserVersion,
                resolverVersion = summary.ResolverVersion ?? "1.0.0",
                ruleSetVersion = summary.RuleSetVersion,
                exportedAt = now,
                outputLocale
            },
            Scope: new
            {
                kind = scope,
                preset,
                moduleKeys = request.ModuleKeys ?? [],
                filePaths = request.FilePaths ?? [],
                symbolIds = request.SymbolIds ?? [],
                findingIds = request.FindingIds ?? [],
                focusNodeKey = request.FocusNodeKey,
                direction = request.Direction,
                traversalDepth = request.TraversalDepth,
                graphFilter = request.GraphFilter,
                includeSourceExcerpts = request.IncludeSourceExcerpts,
                includeFullSource = request.IncludeFullSource
            },
            Completeness: new
            {
                status = completenessStatus,
                indexedTotals = new
                {
                    nodes = allRawNodes.Count,
                    fileEdges = allRawEdges.Count,
                    modules = allModules.Count,
                    symbols = summary.Stats.SymbolCount,
                    references = summary.Stats.ReferenceCount,
                    findings = summary.Stats.FindingCount
                },
                exportedTotals = new
                {
                    nodes = scopedNodes.Count,
                    edges = scopedEdges.Count,
                    modules = scopedModules.Count,
                    symbols = symbols.Count,
                    references = references.Count,
                    signals = signals.Count,
                    findings = findings.Count,
                    sourceFiles = sourceFiles.Count
                },
                analysisCoveragePercent = summary.Stats.ResolutionCoveragePercent,
                externalScopeNodeCount = boundaryExternalFiles.Count,
                redactedSecretCount = totalRedactedSecrets,
                excludedReasons
            },
            Architecture: sections.ProjectMetadata ? summary : null,
            DirectoryTree: directoryTree,
            Modules: scopedModules,
            ModuleEdges: scopedModuleEdges,
            GraphNodes: sections.FileDependencyGraph ? scopedNodes : [],
            GraphEdges: sections.FileDependencyGraph ? scopedEdges : [],
            Symbols: symbols,
            References: references,
            Signals: signals,
            Scenes: scenes,
            Health: health,
            Findings: findings,
            Diagnostics: diagnostics,
            AiAdvisory: aiAdvisoryObj,
            RevisionDiff: revisionDiffObj,
            SourceFiles: sourceFiles,
            ExternalScopeNodeKeys: boundaryExternalFiles.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            ExcludedReasons: excludedReasons,
            KnownLimitations: knownLimitations);

        if (reportProgress is not null)
            await reportProgress(85, $"Serializing canonical {format.ToUpperInvariant()} AI context artifact.", cancellationToken);

        var safeSlug = SanitizeFileNameSegment(project.Slug);
        var shortSha = commitSha.Length >= 8 ? commitSha[..8] : commitSha;
        var (ext, contentType) = format switch
        {
            "xml" => ("xml", "application/xml; charset=utf-8"),
            "markdown" => ("md", "text/markdown; charset=utf-8"),
            "zip" => ("zip", "application/zip"),
            _ => ("json", "application/json; charset=utf-8")
        };

        var fileName = $"{safeSlug}-ai-context-{shortSha}-{scope}.{ext}";
        var tempPath = Path.Combine(Path.GetTempPath(), $"godforge-ctx-{exportId:N}.{ext}");

        switch (format)
        {
            case "xml":
                await WriteCanonicalXmlAsync(tempPath, doc, cancellationToken);
                break;
            case "markdown":
                await WriteMarkdownAsync(tempPath, doc, outputLocale, cancellationToken);
                break;
            case "zip":
                await WriteStructuredZipPackAsync(tempPath, doc, cancellationToken);
                break;
            default:
                await WriteCanonicalJsonAsync(tempPath, doc, cancellationToken);
                break;
        }

        var exportedRecords = scopedNodes.Count + scopedEdges.Count + symbols.Count + references.Count + signals.Count + findings.Count;
        var provenanceJson = JsonSerializer.Serialize(new
        {
            schemaVersion = CurrentSchemaVersion,
            scope,
            preset,
            format,
            fileName,
            commitSha,
            baseCommitSha = request.BaseCommitSha,
            outputLocale,
            includeFullSource = request.IncludeFullSource,
            includeSourceExcerpts = request.IncludeSourceExcerpts,
            includeAiAdvisory = sections.AiAdvisory,
            completenessStatus,
            exportedRecordCount = exportedRecords,
            exportedFileCount = scopedNodes.Count,
            redactedSecretCount = totalRedactedSecrets,
            generatedAt = now
        }, CompactJson);

        return new AiContextExportArtifactResult(
            tempPath,
            contentType,
            ext,
            fileName,
            completenessStatus,
            exportedRecords,
            scopedNodes.Count,
            totalRedactedSecrets,
            provenanceJson);
    }

    // --- Serializers ---

    private static async Task WriteCanonicalJsonAsync(string filePath, CanonicalContextDocument doc, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await JsonSerializer.SerializeAsync(fs, doc, PrettyJson, ct);
    }

    private static async Task WriteCanonicalXmlAsync(string filePath, CanonicalContextDocument doc, CancellationToken ct)
    {
        // Semantically equivalent canonical XML derived from the exact canonical document with strict XML escaping.
        var jsonElement = JsonSerializer.SerializeToElement(doc, CompactJson);
        await using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var settings = new XmlWriterSettings
        {
            Async = true,
            Indent = true,
            Encoding = new UTF8Encoding(false),
            CheckCharacters = true
        };
        await using var writer = XmlWriter.Create(fs, settings);
        await writer.WriteStartDocumentAsync();
        await writer.WriteStartElementAsync(null, "GodForgeContextExport", null);
        await writer.WriteAttributeStringAsync(null, "schemaVersion", null, doc.SchemaVersion);
        await WriteJsonElementAsXmlAsync(writer, jsonElement, ct);
        await writer.WriteEndElementAsync();
        await writer.WriteEndDocumentAsync();
        await writer.FlushAsync();
    }

    private static async Task WriteJsonElementAsXmlAsync(XmlWriter writer, JsonElement element, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Null) continue;
                    var elemName = ToSafeXmlName(prop.Name);
                    await writer.WriteStartElementAsync(null, elemName, null);
                    await WriteJsonElementAsXmlAsync(writer, prop.Value, ct);
                    await writer.WriteEndElementAsync();
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    await writer.WriteStartElementAsync(null, "item", null);
                    await WriteJsonElementAsXmlAsync(writer, item, ct);
                    await writer.WriteEndElementAsync();
                }
                break;
            case JsonValueKind.String:
                await writer.WriteStringAsync(SanitizeXmlText(element.GetString() ?? string.Empty));
                break;
            case JsonValueKind.Number:
                await writer.WriteStringAsync(element.GetRawText());
                break;
            case JsonValueKind.True:
                await writer.WriteStringAsync("true");
                break;
            case JsonValueKind.False:
                await writer.WriteStringAsync("false");
                break;
        }
    }

    private static async Task WriteMarkdownAsync(string filePath, CanonicalContextDocument doc, string locale, CancellationToken ct)
    {
        var vi = locale == OutputLocales.Vietnamese;
        await using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await using var sw = new StreamWriter(fs, new UTF8Encoding(false));

        await sw.WriteLineAsync(vi ? "# Gói ngữ cảnh kiến trúc GodForge (AI Context Export)" : "# GodForge Architecture Context Export");
        await sw.WriteLineAsync();
        await sw.WriteLineAsync($"- **Schema Version**: `{doc.SchemaVersion}`");
        if (doc.Architecture is not null)
        {
            await sw.WriteLineAsync($"- **Commit SHA**: `{doc.Architecture.CommitSha}`");
            await sw.WriteLineAsync($"- **Godot Root**: `{doc.Architecture.ProjectRootPath ?? "/"}`");
            if (!string.IsNullOrWhiteSpace(doc.Architecture.MainScene))
                await sw.WriteLineAsync($"- **Main Scene**: `{doc.Architecture.MainScene}`");
            await sw.WriteLineAsync($"- **Indexed Totals**: {doc.Architecture.Stats.IndexedFiles} files, {doc.Architecture.Stats.ModuleCount} modules, {doc.Architecture.Stats.SymbolCount} symbols, {doc.Architecture.Stats.ReferenceCount} references, {doc.Architecture.Stats.CycleCount} cycles, {doc.Architecture.Stats.FindingCount} findings.");
        }
        await sw.WriteLineAsync();

        if (doc.Modules.Count > 0)
        {
            await sw.WriteLineAsync(vi ? "## 1. Danh sách Mô-đun" : "## 1. Modules");
            await sw.WriteLineAsync();
            await sw.WriteLineAsync("| Module | Basis | Files | Scripts | Scenes | Symbols | References |");
            await sw.WriteLineAsync("|---|---|---:|---:|---:|---:|---:|");
            foreach (var m in doc.Modules)
                await sw.WriteLineAsync($"| `{m.ModuleKey}` | {m.DetectionBasis} | {m.FileCount} | {m.ScriptCount} | {m.SceneCount} | {m.SymbolCount} | {m.ReferenceCount} |");
            await sw.WriteLineAsync();
        }

        if (doc.ModuleEdges.Count > 0)
        {
            await sw.WriteLineAsync(vi ? "## 2. Quan hệ liên Mô-đun" : "## 2. Cross-Module Dependencies");
            await sw.WriteLineAsync();
            await sw.WriteLineAsync("| Source | Target | Relation | References | File Edges |");
            await sw.WriteLineAsync("|---|---|---|---:|---:|");
            foreach (var e in doc.ModuleEdges.Take(250))
                await sw.WriteLineAsync($"| `{e.SourceModuleKey}` | `{e.TargetModuleKey}` | `{e.RelationKind}` | {e.ReferenceCount} | {e.FileEdgeCount} |");
            await sw.WriteLineAsync();
        }

        if (doc.GraphEdges.Count > 0)
        {
            await sw.WriteLineAsync(vi ? "## 3. Đồ thị phụ thuộc" : "## 3. Dependency Graph Edges");
            await sw.WriteLineAsync();
            await sw.WriteLineAsync("| Layer | Source | Relation | Target | Refs | Status |");
            await sw.WriteLineAsync("|---|---|---|---|---:|---|");
            foreach (var e in doc.GraphEdges.Take(500))
                await sw.WriteLineAsync($"| `{e.RelationshipLayer}` | `{e.SourceNodeKey}` | `{e.RelationKind}` | `{e.TargetNodeKey}` | {e.SymbolReferenceCount} | `{e.ResolutionStatus}` |");
            await sw.WriteLineAsync();
        }

        if (doc.Symbols.Count > 0)
        {
            await sw.WriteLineAsync(vi ? "## 4. Khai báo biểu tượng" : "## 4. Symbol Declarations");
            await sw.WriteLineAsync();
            foreach (var s in doc.Symbols.Take(500))
                await sw.WriteLineAsync($"- `{s.SymbolKind}` **{s.QualifiedName}** (`{s.FilePath}:{s.DeclarationRange.StartLine}`)" + (string.IsNullOrWhiteSpace(s.Signature) ? "" : $" — `{s.Signature}`"));
            await sw.WriteLineAsync();
        }

        if (doc.Findings.Count > 0)
        {
            await sw.WriteLineAsync(vi ? "## 5. Vấn đề phân tích xác định" : "## 5. Deterministic Findings");
            await sw.WriteLineAsync();
            foreach (var f in doc.Findings.Take(200))
                await sw.WriteLineAsync($"- `[{f.Severity}]` `{f.RuleCode}` ({f.FilePath ?? "project"}): {f.Message}");
            await sw.WriteLineAsync();
        }

        if (doc.SourceFiles.Count > 0)
        {
            await sw.WriteLineAsync(vi ? "## 6. Mã nguồn (đã rà soát & ẩn bí mật)" : "## 6. Source Code (Secret-Redacted)");
            await sw.WriteLineAsync();
            await sw.WriteLineAsync($"> {RedactionDisclaimer}");
            await sw.WriteLineAsync();
            foreach (var src in doc.SourceFiles)
            {
                ct.ThrowIfCancellationRequested();
                await sw.WriteLineAsync($"### `{src.FilePath}` ({src.Status})");
                if (!string.IsNullOrEmpty(src.Content))
                {
                    var lang = src.FilePath.EndsWith(".gd", StringComparison.OrdinalIgnoreCase) ? "gdscript"
                        : src.FilePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? "csharp" : "text";
                    await sw.WriteLineAsync($"```{lang}");
                    await sw.WriteLineAsync(src.Content);
                    await sw.WriteLineAsync("```");
                }
                else if (!string.IsNullOrWhiteSpace(src.Note))
                {
                    await sw.WriteLineAsync($"_{src.Note}_");
                }
                await sw.WriteLineAsync();
            }
        }

        await sw.WriteLineAsync(vi ? "## Giới hạn phân tích" : "## Known Limitations");
        foreach (var lim in doc.KnownLimitations)
            await sw.WriteLineAsync($"- {lim}");

        await sw.FlushAsync(ct);
    }

    private static async Task WriteStructuredZipPackAsync(string filePath, CanonicalContextDocument doc, CancellationToken ct)
    {
        var manifestEntries = new List<object>();

        async Task AddEntryBytesAsync(ZipArchive archive, string entryPath, byte[] bytes)
        {
            var safeEntry = NormalizeSafeZipPath(entryPath);
            var entry = archive.CreateEntry(safeEntry, CompressionLevel.Optimal);
            await using var entryStream = entry.Open();
            await entryStream.WriteAsync(bytes, ct);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            manifestEntries.Add(new { path = safeEntry, sizeBytes = bytes.LongLength, sha256 = hash });
        }

        async Task AddJsonLinesEntryAsync<T>(ZipArchive archive, string entryPath, IEnumerable<T> items)
        {
            var safeEntry = NormalizeSafeZipPath(entryPath);
            var entry = archive.CreateEntry(safeEntry, CompressionLevel.Optimal);
            long size = 0;
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var entryStream = entry.Open())
            {
                var newline = "\n"u8.ToArray();
                foreach (var item in items)
                {
                    ct.ThrowIfCancellationRequested();
                    var lineBytes = JsonSerializer.SerializeToUtf8Bytes(item, CompactJson);
                    hasher.AppendData(lineBytes);
                    hasher.AppendData(newline);
                    await entryStream.WriteAsync(lineBytes, ct);
                    await entryStream.WriteAsync(newline, ct);
                    size += lineBytes.Length + 1;
                }
            }
            var hash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            manifestEntries.Add(new { path = safeEntry, sizeBytes = size, sha256 = hash });
        }

        await using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8);

        // 1) README.md — concise guidance for external AI agents
        var readmeText = $"""
# GodForge AI Context Pack (Schema v{doc.SchemaVersion})

This structured package contains deterministic, revision-bound static analysis data for a Godot project.

## Recommended AI Inspection Order
1. Read `manifest.json` first for exact commit SHA, completeness status, record counts, and checksums.
2. Read `architecture.json` for project root, main scene, autoloads, module hierarchy, circular dependencies, and limitations.
3. Read `modules/<module>.json` to inspect membership and cross-module edges of a specific module without loading the entire repository.
4. Read `dependency-graph.json` for file-level and aggregated symbol-level edges.
5. Stream/filter `symbols.jsonl` and `references.jsonl` by `stableSymbolId` or `filePath` as needed.
6. Check `signals.json` and `findings.json` for event flow and deterministic diagnostics.
7. Optional `source/` files (if included) are UTF-8 text only and best-effort secret-redacted.

> Note: {RedactionDisclaimer}
""";
        await AddEntryBytesAsync(archive, "README.md", Encoding.UTF8.GetBytes(readmeText));

        // 2) architecture.json
        var archBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = doc.SchemaVersion,
            project = doc.Project,
            provenance = doc.Provenance,
            scope = doc.Scope,
            completeness = doc.Completeness,
            architecture = doc.Architecture,
            directoryTree = doc.DirectoryTree,
            moduleEdges = doc.ModuleEdges,
            scenes = doc.Scenes,
            aiAdvisory = doc.AiAdvisory,
            revisionDiff = doc.RevisionDiff,
            limitations = doc.KnownLimitations
        }, PrettyJson);
        await AddEntryBytesAsync(archive, "architecture.json", archBytes);

        // 3) dependency-graph.json
        var graphBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = doc.SchemaVersion,
            externalScopeNodeKeys = doc.ExternalScopeNodeKeys,
            nodes = doc.GraphNodes,
            edges = doc.GraphEdges
        }, CompactJson);
        await AddEntryBytesAsync(archive, "dependency-graph.json", graphBytes);

        // 4) symbols.jsonl & references.jsonl (streaming NDJSON — zero duplication!)
        await AddJsonLinesEntryAsync(archive, "symbols.jsonl", doc.Symbols);
        await AddJsonLinesEntryAsync(archive, "references.jsonl", doc.References);

        // 5) signals.json & findings.json
        await AddEntryBytesAsync(archive, "signals.json", JsonSerializer.SerializeToUtf8Bytes(doc.Signals, PrettyJson));
        await AddEntryBytesAsync(archive, "findings.json", JsonSerializer.SerializeToUtf8Bytes(new
        {
            health = doc.Health,
            findings = doc.Findings,
            diagnostics = doc.Diagnostics
        }, PrettyJson));

        // 6) Partitioned module index files under modules/ (pointers only — no duplicated symbol/reference bodies!)
        var nodesByMod = doc.GraphNodes.GroupBy(n => n.ModuleKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(n => n.FilePath ?? n.NodeKey).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);
        var symIdsByMod = doc.Symbols.GroupBy(s => s.ModuleKey ?? "root", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(s => s.SymbolId).ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var mod in doc.Modules)
        {
            var safeModFile = SanitizeFileNameSegment(mod.ModuleKey.Replace('/', '_'));
            var modBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                module = mod,
                files = nodesByMod.GetValueOrDefault(mod.ModuleKey) ?? [],
                symbolIds = symIdsByMod.GetValueOrDefault(mod.ModuleKey) ?? [],
                outgoingEdges = doc.ModuleEdges.Where(e => e.SourceModuleKey.Equals(mod.ModuleKey, StringComparison.OrdinalIgnoreCase)).ToList(),
                incomingEdges = doc.ModuleEdges.Where(e => e.TargetModuleKey.Equals(mod.ModuleKey, StringComparison.OrdinalIgnoreCase)).ToList()
            }, PrettyJson);
            await AddEntryBytesAsync(archive, $"modules/{safeModFile}.json", modBytes);
        }

        // 7) Optional redacted source files under source/
        foreach (var src in doc.SourceFiles.Where(s => !string.IsNullOrEmpty(s.Content)))
        {
            await AddEntryBytesAsync(archive, $"source/{src.FilePath}", Encoding.UTF8.GetBytes(src.Content!));
        }

        // 8) manifest.json written last with exact sizes & SHA-256 checksums of all package files
        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = doc.SchemaVersion,
            project = doc.Project,
            provenance = doc.Provenance,
            scope = doc.Scope,
            completeness = doc.Completeness,
            files = manifestEntries,
            limitations = doc.KnownLimitations
        }, PrettyJson);
        var manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
        await using (var ms = manifestEntry.Open())
            await ms.WriteAsync(manifestBytes, ct);
    }

    // --- Helpers ---

    private async Task<(IReadOnlyList<FilteredGraphNodeDto> Nodes, IReadOnlyList<FilteredGraphEdgeDto> Edges)> CollectAllFilteredGraphPagesAsync(
        Guid projectId,
        FilteredGraphFilterSpec filter,
        int maxRecords,
        List<string> excludedReasons,
        CancellationToken ct)
    {
        var allNodes = new Dictionary<string, FilteredGraphNodeDto>(StringComparer.OrdinalIgnoreCase);
        var allEdges = new List<FilteredGraphEdgeDto>();
        var page = 1;
        const int batchSize = 250;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var chunk = await exploration.QueryFilteredGraphAsync(projectId, filter with { Page = page, PageSize = batchSize }, ct);
            if (chunk is null || chunk.Edges.Count == 0 && page > 1) break;
            foreach (var n in chunk.Nodes) allNodes[n.NodeKey] = n;
            allEdges.AddRange(chunk.Edges);
            if (allEdges.Count >= maxRecords)
            {
                excludedReasons.Add($"Filtered graph export reached maxRecords budget ({maxRecords}).");
                break;
            }
            if (page * batchSize >= chunk.TotalMatchingRelationships) break;
            page++;
        }

        return (allNodes.Values.OrderBy(n => n.NodeKey, StringComparer.OrdinalIgnoreCase).ToList(), allEdges);
    }

    private async Task<RepositoryBlobDto?> TryReadAuthorizedBlobAsync(
        Domain.Entities.Repo.GitRepository repo,
        string commitSha,
        string filePath,
        CancellationToken ct)
    {
        try
        {
            if (repo.Mode == RepositoryMode.InternalHosted && hostedGit is not null && !string.IsNullOrWhiteSpace(repo.HostedRepositoryId))
                return await hostedGit.BlobAsync(repo.HostedRepositoryId, commitSha, filePath, ct);
            if (repo.Mode == RepositoryMode.ExternalLinked && linkedBrowser is not null)
                return await linkedBrowser.BlobAsync(repo.Id, commitSha, filePath, ct);
        }
        catch
        {
            return null;
        }
        return null;
    }

    private static string BuildFocusedExcerpt(
        string content,
        IEnumerable<CodeSymbolDto> fileSymbols,
        IEnumerable<CodeReferenceDto> fileRefs)
    {
        var lines = content.Replace("\r\n", "\n").Split('\n');
        var interestLines = new SortedSet<int>();
        foreach (var s in fileSymbols)
        {
            for (var l = Math.Max(1, s.DeclarationRange.StartLine - 1); l <= Math.Min(lines.Length, s.DeclarationRange.StartLine + 4); l++)
                interestLines.Add(l);
        }
        foreach (var r in fileRefs)
        {
            for (var l = Math.Max(1, r.Range.StartLine - 1); l <= Math.Min(lines.Length, r.Range.EndLine + 1); l++)
                interestLines.Add(l);
        }

        if (interestLines.Count == 0)
            return string.Join('\n', lines.Take(60));

        var sb = new StringBuilder();
        var prev = -1;
        foreach (var lineNum in interestLines.Take(160))
        {
            if (prev > 0 && lineNum > prev + 1) sb.AppendLine("# ...");
            sb.Append(lineNum).Append(": ").AppendLine(lines[lineNum - 1]);
            prev = lineNum;
        }
        return sb.ToString();
    }

    private static bool IsAllowedTextSourcePath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        var norm = NormalizePath(filePath);
        if (norm.StartsWith(".git/", StringComparison.OrdinalIgnoreCase) ||
            norm.StartsWith(".godot/", StringComparison.OrdinalIgnoreCase) ||
            norm.StartsWith(".import/", StringComparison.OrdinalIgnoreCase) ||
            norm.Contains("/.git/", StringComparison.OrdinalIgnoreCase))
            return false;

        var fileName = Path.GetFileName(norm);
        if (fileName.StartsWith(".env", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("id_rsa", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("id_ed25519", StringComparison.OrdinalIgnoreCase))
            return false;

        var ext = Path.GetExtension(norm).ToLowerInvariant();
        return ext is ".gd" or ".cs" or ".tscn" or ".tres" or ".godot" or ".gdshader" or ".shader" or ".cfg" or ".json" or ".md" or ".txt" or ".toml";
    }

    private static (int InDeg, int OutDeg, bool IsMissing, bool InCycle) ParseMetrics(string? metricsJson)
    {
        int i = 0, o = 0; bool m = false, c = false;
        if (!string.IsNullOrWhiteSpace(metricsJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(metricsJson);
                if (doc.RootElement.TryGetProperty("inDegree", out var iv)) i = iv.GetInt32();
                if (doc.RootElement.TryGetProperty("outDegree", out var ov)) o = ov.GetInt32();
                if (doc.RootElement.TryGetProperty("isMissing", out var mv)) m = mv.GetBoolean();
                if (doc.RootElement.TryGetProperty("inCycle", out var cv)) c = cv.GetBoolean();
            }
            catch (JsonException) { }
        }
        return (i, o, m, c);
    }

    private static string NormalizePath(string? raw)
        => (raw ?? string.Empty).Trim().Replace('\\', '/').TrimStart('/');

    private static string NormalizeSafeZipPath(string raw)
    {
        var cleaned = NormalizePath(raw);
        var segments = cleaned.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s != "." && s != "..")
            .ToArray();
        return segments.Length == 0 ? "entry.dat" : string.Join('/', segments);
    }

    private static string SanitizeFileNameSegment(string raw)
    {
        var chars = (raw ?? "project").Trim().ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_')
            .ToArray();
        var s = new string(chars).Trim('_');
        return string.IsNullOrWhiteSpace(s) ? "root" : s[..Math.Min(s.Length, 80)];
    }

    private static string ToSafeXmlName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "field";
        var sb = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (i == 0 && !(char.IsLetter(ch) || ch == '_')) sb.Append('_');
            sb.Append(char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.' ? ch : '_');
        }
        return sb.ToString();
    }

    private static string SanitizeXmlText(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (XmlConvert.IsXmlChar(ch)) sb.Append(ch);
        }
        return sb.ToString();
    }
}
