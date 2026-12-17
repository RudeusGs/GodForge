using System.Text.Json;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Analysis.Gdscript;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories;

public sealed partial class ProjectIntelligenceStore
{
    private const int PathFinderTraversalBudget = 5000;
    private const int MaxUnresolvedReferencesPreview = 100;

    private sealed record IndexedNodeInfo(
        string NodeKey,
        string NodeType,
        string NodeSubtype,
        string FilePath,
        string Label,
        string ModuleKey,
        int InDegree,
        int OutDegree,
        bool IsMissing,
        bool InCycle,
        int FindingCount,
        int CriticalFindingCount);

    public async Task<FilteredGraphResultDto?> QueryFilteredGraphAsync(
        Guid projectId,
        FilteredGraphFilterSpec filter,
        CancellationToken cancellationToken = default)
    {
        var snap = await ResolveSnapshotAsync(projectId, filter.CommitSha, cancellationToken);
        if (snap is null) return null;

        var graphSnap = await context.DependencyGraphSnapshots.AsNoTracking()
            .Where(g => g.ProjectId == projectId && g.SnapshotId == snap.Id)
            .OrderByDescending(g => g.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (graphSnap is null) return null;

        var meta = await ResolveLatestMetadataRunAsync(projectId, snap.CommitHash, cancellationToken);
        var projectRoot = meta is null
            ? string.Empty
            : await context.CodeModules.AsNoTracking()
                .Where(m => m.SnapshotId == snap.Id && m.MetadataRunId == meta.Id && m.ProjectRootPath != null && m.ProjectRootPath != "")
                .Select(m => m.ProjectRootPath!)
                .FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

        var rawNodes = await context.DependencyGraphNodes.AsNoTracking()
            .Where(n => n.GraphSnapshotId == graphSnap.Id)
            .OrderBy(n => n.NodeKey)
            .ToListAsync(cancellationToken);

        var rawFileEdges = await context.DependencyGraphEdges.AsNoTracking()
            .Where(e => e.GraphSnapshotId == graphSnap.Id)
            .OrderBy(e => e.SourceNodeKey).ThenBy(e => e.TargetNodeKey).ThenBy(e => e.Relation)
            .ToListAsync(cancellationToken);

        // Findings per file for severity filtering & badges
        var latestReportId = await context.HealthReports.AsNoTracking()
            .Where(h => h.ProjectId == projectId && h.SnapshotId == snap.Id)
            .OrderByDescending(h => h.CreatedAt)
            .Select(h => (Guid?)h.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var findingsByPath = new Dictionary<string, (int Total, int Critical, HashSet<string> Severities)>(StringComparer.OrdinalIgnoreCase);
        if (latestReportId is not null)
        {
            var findingRows = await context.HealthIssues.AsNoTracking()
                .Where(f => f.ReportId == latestReportId.Value && f.FilePath != null)
                .Select(f => new { f.FilePath, f.Severity })
                .ToListAsync(cancellationToken);

            foreach (var row in findingRows)
            {
                var fp = NormalizePathKey(row.FilePath);
                if (string.IsNullOrEmpty(fp)) continue;
                var sev = (row.Severity ?? "info").Trim().ToLowerInvariant();
                if (!findingsByPath.TryGetValue(fp, out var acc))
                    acc = (0, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                acc.Total++;
                if (sev == "critical") acc.Critical++;
                acc.Severities.Add(sev);
                findingsByPath[fp] = acc;
            }
        }

        // Build canonical node index
        var nodesByKey = new Dictionary<string, IndexedNodeInfo>(StringComparer.OrdinalIgnoreCase);
        var nodeKeyByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var n in rawNodes)
        {
            var parsed = ToFeatureNode(n);
            var normalizedPath = NormalizePathKey(parsed.FilePath);
            var subtype = GraphNodeSubtypes.Classify(parsed.NodeType, normalizedPath);
            var moduleKey = CodeModuleProjection.ModuleKeyFor(normalizedPath, projectRoot);
            findingsByPath.TryGetValue(normalizedPath, out var fInfo);

            var info = new IndexedNodeInfo(
                parsed.NodeKey,
                parsed.NodeType,
                subtype,
                normalizedPath,
                parsed.Label,
                moduleKey,
                parsed.InDegree,
                parsed.OutDegree,
                parsed.IsMissing,
                parsed.InCycle,
                fInfo.Total,
                fInfo.Critical);

            nodesByKey[parsed.NodeKey] = info;
            if (!string.IsNullOrEmpty(normalizedPath) && !nodeKeyByPath.ContainsKey(normalizedPath))
                nodeKeyByPath[normalizedPath] = parsed.NodeKey;
        }

        // Optional revision diff sets
        HashSet<string>? changedFilePaths = null;
        HashSet<string>? addedEdgeKeys = null;
        HashSet<string>? removedEdgeKeys = null;
        if (!string.IsNullOrWhiteSpace(filter.BaseCommitSha) && !string.IsNullOrWhiteSpace(filter.RevisionChangeFilter))
        {
            var baseSnap = await ResolveSnapshotAsync(projectId, filter.BaseCommitSha, cancellationToken);
            if (baseSnap is not null)
            {
                var baseGraphSnapId = await context.DependencyGraphSnapshots.AsNoTracking()
                    .Where(g => g.ProjectId == projectId && g.SnapshotId == baseSnap.Id)
                    .OrderByDescending(g => g.CreatedAt)
                    .Select(g => (Guid?)g.Id)
                    .FirstOrDefaultAsync(cancellationToken);

                if (baseGraphSnapId is not null)
                {
                    var baseEdges = await context.DependencyGraphEdges.AsNoTracking()
                        .Where(e => e.GraphSnapshotId == baseGraphSnapId.Value)
                        .Select(e => new { e.SourceNodeKey, e.TargetNodeKey, e.Relation })
                        .ToListAsync(cancellationToken);
                    var baseEdgeSet = new HashSet<string>(
                        baseEdges.Select(e => $"{e.SourceNodeKey}|{e.TargetNodeKey}|{e.Relation}"),
                        StringComparer.OrdinalIgnoreCase);
                    var headEdgeSet = new HashSet<string>(
                        rawFileEdges.Select(e => $"{e.SourceNodeKey}|{e.TargetNodeKey}|{e.Relation}"),
                        StringComparer.OrdinalIgnoreCase);

                    addedEdgeKeys = new HashSet<string>(headEdgeSet.Except(baseEdgeSet, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
                    removedEdgeKeys = new HashSet<string>(baseEdgeSet.Except(headEdgeSet, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

                    var comp = await CompareRevisionsAsync(projectId, baseSnap.CommitHash, snap.CommitHash, DateTimeOffset.UtcNow, cancellationToken);
                    if (comp is not null)
                    {
                        changedFilePaths = new HashSet<string>(
                            comp.SceneChanges.Select(d => NormalizePathKey(d.ScenePath))
                                .Concat(comp.AddedFiles.Select(NormalizePathKey))
                                .Concat(comp.RemovedFiles.Select(NormalizePathKey)),
                            StringComparer.OrdinalIgnoreCase);
                        foreach (var edgeKey in addedEdgeKeys.Concat(removedEdgeKeys))
                        {
                            var parts = edgeKey.Split('|');
                            if (parts.Length >= 2)
                            {
                                if (nodesByKey.TryGetValue(parts[0], out var sn)) changedFilePaths.Add(sn.FilePath);
                                if (nodesByKey.TryGetValue(parts[1], out var tn)) changedFilePaths.Add(tn.FilePath);
                            }
                        }
                    }
                }
            }
        }

        // Normalize filter sets
        var moduleScope = NormalizeSet(filter.ModuleKeys);
        var sourceModuleScope = NormalizeSet(filter.SourceModuleKeys);
        var targetModuleScope = NormalizeSet(filter.TargetModuleKeys);
        var dirPrefixes = (filter.DirectoryPrefixes ?? []).Select(NormalizePathKey).Where(p => p.Length > 0).ToList();
        var filePathScope = NormalizeSet((filter.FilePaths ?? []).Select(NormalizePathKey));
        var sourceTypes = NormalizeSet(filter.SourceNodeTypes);
        var targetTypes = NormalizeSet(filter.TargetNodeTypes);
        var fileExtensions = new HashSet<string>(
            (filter.FileExtensions ?? [])
                .Select(ext => ext?.Trim().ToLowerInvariant() ?? string.Empty)
                .Where(ext => ext.Length > 0)
                .Select(ext => ext.StartsWith('.') ? ext : $".{ext}"),
            StringComparer.OrdinalIgnoreCase);
        var fileRelations = NormalizeSet(filter.FileRelationKinds);
        var symbolRefKinds = NormalizeSet(filter.SymbolReferenceKinds);
        var symbolKinds = NormalizeSet(filter.SymbolKinds);
        var resolutionStatuses = NormalizeSet(filter.ResolutionStatuses);
        var findingSeverities = NormalizeSet(filter.FindingSeverities);
        var searchTerm = (filter.Search ?? string.Empty).Trim();

        // Determine which relationship layers are active
        var includeFileLayer = fileRelations.Count > 0 || (symbolRefKinds.Count == 0 && symbolKinds.Count == 0 && resolutionStatuses.Count == 0);
        var includeSymbolLayer = symbolRefKinds.Count > 0 || symbolKinds.Count > 0 || resolutionStatuses.Count > 0 || !string.IsNullOrWhiteSpace(filter.FocusSymbolId);

        var totalIndexedSymbolRefs = meta is null
            ? 0
            : await context.CodeReferences.AsNoTracking()
                .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id)
                .CountAsync(cancellationToken);

        // Optional focus symbol -> resolve owning file
        string? resolvedFocusNodeKey = filter.FocusNodeKey;
        if (string.IsNullOrWhiteSpace(resolvedFocusNodeKey) && !string.IsNullOrWhiteSpace(filter.FocusSymbolId) && meta is not null)
        {
            var symPath = await context.CodeSymbols.AsNoTracking()
                .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id && s.StableSymbolId == filter.FocusSymbolId)
                .Select(s => s.FilePath)
                .FirstOrDefaultAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(symPath) && nodeKeyByPath.TryGetValue(NormalizePathKey(symPath), out var nk))
                resolvedFocusNodeKey = nk;
        }

        // Candidate edges (both layers kept strictly separate!)
        var matchedEdges = new List<FilteredGraphEdgeDto>();
        var unresolvedRefs = new List<CodeReferenceDto>();

        bool MatchesNodeScope(IndexedNodeInfo node)
        {
            if (dirPrefixes.Count > 0 && !dirPrefixes.Any(prefix => node.FilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                return false;
            if (filePathScope.Count > 0 && !filePathScope.Contains(node.FilePath) && !filePathScope.Contains(node.NodeKey))
                return false;
            return true;
        }

        bool MatchesFileExtensions(IndexedNodeInfo src, IndexedNodeInfo tgt)
        {
            if (fileExtensions.Count == 0) return true;
            var srcExt = Path.GetExtension(src.FilePath);
            var tgtExt = Path.GetExtension(tgt.FilePath);
            return (!string.IsNullOrEmpty(srcExt) && fileExtensions.Contains(srcExt))
                || (!string.IsNullOrEmpty(tgtExt) && fileExtensions.Contains(tgtExt));
        }

        bool MatchesModuleFilters(IndexedNodeInfo src, IndexedNodeInfo tgt)
        {
            if (moduleScope.Count > 0)
            {
                var srcIn = moduleScope.Contains(src.ModuleKey);
                var tgtIn = moduleScope.Contains(tgt.ModuleKey);
                if (!srcIn && !tgtIn) return false;
                if (filter.ScopeMode == "internal_only" && !(srcIn && tgtIn)) return false;
                if (filter.ScopeMode == "cross_module_only" && string.Equals(src.ModuleKey, tgt.ModuleKey, StringComparison.OrdinalIgnoreCase)) return false;
            }
            else
            {
                if (filter.ScopeMode == "internal_only" && !string.Equals(src.ModuleKey, tgt.ModuleKey, StringComparison.OrdinalIgnoreCase)) return false;
                if (filter.ScopeMode == "cross_module_only" && string.Equals(src.ModuleKey, tgt.ModuleKey, StringComparison.OrdinalIgnoreCase)) return false;
            }

            if (sourceModuleScope.Count > 0 && !sourceModuleScope.Contains(src.ModuleKey)) return false;
            if (targetModuleScope.Count > 0 && !targetModuleScope.Contains(tgt.ModuleKey)) return false;
            return true;
        }

        bool MatchesHealthAndSearch(IndexedNodeInfo src, IndexedNodeInfo tgt, string relationKind)
        {
            if (filter.MissingOnly && !tgt.IsMissing && !src.IsMissing) return false;
            if (filter.CyclesOnly && !(src.InCycle && tgt.InCycle)) return false;
            if (findingSeverities.Count > 0)
            {
                var srcHas = findingsByPath.TryGetValue(src.FilePath, out var sf) && sf.Severities.Any(findingSeverities.Contains);
                var tgtHas = findingsByPath.TryGetValue(tgt.FilePath, out var tf) && tf.Severities.Any(findingSeverities.Contains);
                if (!srcHas && !tgtHas) return false;
            }
            if (!string.IsNullOrEmpty(searchTerm))
            {
                var hit = src.Label.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)
                    || src.FilePath.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)
                    || tgt.Label.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)
                    || tgt.FilePath.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)
                    || relationKind.Contains(searchTerm, StringComparison.OrdinalIgnoreCase);
                if (!hit) return false;
            }
            return true;
        }

        // 1) File-level dependency edges
        if (includeFileLayer)
        {
            foreach (var e in rawFileEdges)
            {
                var rel = (e.Relation ?? "references").Trim().ToLowerInvariant();
                if (fileRelations.Count > 0 && !fileRelations.Contains(rel)) continue;
                if (!nodesByKey.TryGetValue(e.SourceNodeKey, out var src) || !nodesByKey.TryGetValue(e.TargetNodeKey, out var tgt))
                    continue;

                if (dirPrefixes.Count > 0 || filePathScope.Count > 0)
                {
                    if (!MatchesNodeScope(src) && !MatchesNodeScope(tgt)) continue;
                }
                if (!MatchesModuleFilters(src, tgt)) continue;
                if (!GraphNodeSubtypes.MatchesFilter(src.NodeSubtype, src.NodeType, sourceTypes)) continue;
                if (!GraphNodeSubtypes.MatchesFilter(tgt.NodeSubtype, tgt.NodeType, targetTypes)) continue;
                if (!MatchesFileExtensions(src, tgt)) continue;
                if (!MatchesHealthAndSearch(src, tgt, rel)) continue;

                if (filter.RevisionChangeFilter == "added_edges" && addedEdgeKeys is not null &&
                    !addedEdgeKeys.Contains($"{e.SourceNodeKey}|{e.TargetNodeKey}|{e.Relation}"))
                    continue;
                if ((filter.RevisionChangeFilter is "changed_files" or "impacted") && changedFilePaths is not null &&
                    !changedFilePaths.Contains(src.FilePath) && !changedFilePaths.Contains(tgt.FilePath))
                    continue;

                matchedEdges.Add(new FilteredGraphEdgeDto(
                    src.NodeKey,
                    tgt.NodeKey,
                    "file",
                    rel,
                    FileEdgeCount: 1,
                    SymbolReferenceCount: 0,
                    MethodCallCount: 0,
                    FunctionCallCount: 0,
                    PropertyReadCount: 0,
                    PropertyWriteCount: 0,
                    PropertyReadWriteCount: 0,
                    SignalCount: 0,
                    ResolutionStatus: tgt.IsMissing ? CodeResolutionStatuses.Unresolved : CodeResolutionStatuses.Resolved,
                    SampleSourceFilePath: src.FilePath,
                    SampleStartLine: null,
                    IsMissingTarget: tgt.IsMissing,
                    InCycle: src.InCycle && tgt.InCycle,
                    IsCrossModule: !string.Equals(src.ModuleKey, tgt.ModuleKey, StringComparison.OrdinalIgnoreCase)));
            }
        }

        // 2) Symbol-level references (strictly database-filtered before aggregation & paging!)
        var totalMatchingSymbolRefRecords = 0;
        if (includeSymbolLayer && meta is not null)
        {
            var refQuery = context.CodeReferences.AsNoTracking()
                .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id);

            if (symbolRefKinds.Count > 0)
            {
                var kindsArr = symbolRefKinds.ToArray();
                refQuery = refQuery.Where(r => kindsArr.Contains(r.ReferenceKind));
            }
            if (resolutionStatuses.Count > 0)
            {
                var statusArr = resolutionStatuses.ToArray();
                refQuery = refQuery.Where(r => statusArr.Contains(r.ResolutionStatus));
            }
            if (!string.IsNullOrWhiteSpace(filter.FocusSymbolId))
            {
                var symId = filter.FocusSymbolId.Trim();
                refQuery = filter.Direction switch
                {
                    "outgoing" => refQuery.Where(r => r.SourceSymbolId == symId),
                    "incoming" => refQuery.Where(r => r.TargetSymbolId == symId),
                    _ => refQuery.Where(r => r.SourceSymbolId == symId || r.TargetSymbolId == symId)
                };
            }
            if (symbolKinds.Count > 0)
            {
                var skArr = symbolKinds.ToArray();
                var matchingSymIds = context.CodeSymbols.AsNoTracking()
                    .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id && skArr.Contains(s.SymbolKind))
                    .Select(s => s.StableSymbolId);
                refQuery = refQuery.Where(r =>
                    (r.SourceSymbolId != null && matchingSymIds.Contains(r.SourceSymbolId)) ||
                    (r.TargetSymbolId != null && matchingSymIds.Contains(r.TargetSymbolId)));
            }

            var refRows = await refQuery
                .OrderBy(r => r.SourceFilePath).ThenBy(r => r.RangeStartLine).ThenBy(r => r.RangeStartColumn)
                .ToListAsync(cancellationToken);

            // Group resolved directional file pairs per reference kind without double-counting compound reads/writes
            var pairAgg = new Dictionary<(string SrcKey, string TgtKey, string Kind), SymbolEdgeAccumulator>();

            foreach (var r in refRows)
            {
                var srcPath = NormalizePathKey(r.SourceFilePath);
                if (!nodeKeyByPath.TryGetValue(srcPath, out var srcKey) || !nodesByKey.TryGetValue(srcKey, out var src))
                {
                    // Synthesize node metadata from actual indexed source file if missing from file-dependency graph
                    var syntheticMod = r.ModuleKey ?? CodeModuleProjection.ModuleKeyFor(srcPath, projectRoot);
                    var syntheticSub = GraphNodeSubtypes.Classify("script", srcPath);
                    src = new IndexedNodeInfo(srcPath, "script", syntheticSub, srcPath, Path.GetFileName(srcPath), syntheticMod, 0, 0, false, false, 0, 0);
                    nodesByKey[srcPath] = src;
                    nodeKeyByPath[srcPath] = srcPath;
                    srcKey = srcPath;
                }

                // Unresolved references NEVER fabricate target nodes!
                if (string.IsNullOrWhiteSpace(r.TargetFilePath) || r.ResolutionStatus is CodeResolutionStatuses.Unresolved or CodeResolutionStatuses.Dynamic)
                {
                    if (sourceTypes.Count > 0 && !GraphNodeSubtypes.MatchesFilter(src.NodeSubtype, src.NodeType, sourceTypes)) continue;
                    if (sourceModuleScope.Count > 0 && !sourceModuleScope.Contains(src.ModuleKey)) continue;
                    if (moduleScope.Count > 0 && !moduleScope.Contains(src.ModuleKey)) continue;
                    if (unresolvedRefs.Count < MaxUnresolvedReferencesPreview)
                    {
                        unresolvedRefs.Add(new CodeReferenceDto(
                            r.ReferenceId, r.SourceFilePath, r.SourceSymbolId, r.TargetSymbolId, r.TargetFilePath,
                            r.TargetName, r.ReferenceKind, r.ResolutionStatus, r.EvidenceJson, r.CandidateCount,
                            new CodeRangeDto(r.RangeStartLine, r.RangeStartColumn, r.RangeEndLine, r.RangeEndColumn),
                            new CodeRangeDto(r.IdentifierStartLine, r.IdentifierStartColumn, r.IdentifierEndLine, r.IdentifierEndColumn),
                            r.ModuleKey));
                    }
                    continue;
                }

                var tgtPath = NormalizePathKey(r.TargetFilePath);
                if (!nodeKeyByPath.TryGetValue(tgtPath, out var tgtKey) || !nodesByKey.TryGetValue(tgtKey, out var tgt))
                {
                    var syntheticMod = CodeModuleProjection.ModuleKeyFor(tgtPath, projectRoot);
                    var syntheticSub = GraphNodeSubtypes.Classify("script", tgtPath);
                    tgt = new IndexedNodeInfo(tgtPath, "script", syntheticSub, tgtPath, Path.GetFileName(tgtPath), syntheticMod, 0, 0, false, false, 0, 0);
                    nodesByKey[tgtPath] = tgt;
                    nodeKeyByPath[tgtPath] = tgtPath;
                    tgtKey = tgtPath;
                }

                if (dirPrefixes.Count > 0 || filePathScope.Count > 0)
                {
                    if (!MatchesNodeScope(src) && !MatchesNodeScope(tgt)) continue;
                }
                if (!MatchesModuleFilters(src, tgt)) continue;
                if (!GraphNodeSubtypes.MatchesFilter(src.NodeSubtype, src.NodeType, sourceTypes)) continue;
                if (!GraphNodeSubtypes.MatchesFilter(tgt.NodeSubtype, tgt.NodeType, targetTypes)) continue;
                if (!MatchesFileExtensions(src, tgt)) continue;
                if (!MatchesHealthAndSearch(src, tgt, r.ReferenceKind)) continue;
                if ((filter.RevisionChangeFilter is "changed_files" or "impacted") && changedFilePaths is not null &&
                    !changedFilePaths.Contains(src.FilePath) && !changedFilePaths.Contains(tgt.FilePath))
                    continue;

                totalMatchingSymbolRefRecords++;
                var aggKey = (srcKey, tgtKey, r.ReferenceKind);
                if (!pairAgg.TryGetValue(aggKey, out var acc))
                {
                    acc = new SymbolEdgeAccumulator(src, tgt, r.ReferenceKind, r.ResolutionStatus, r.SourceFilePath, r.RangeStartLine);
                    pairAgg[aggKey] = acc;
                }
                acc.Add(r.ReferenceKind, r.ResolutionStatus);
            }

            foreach (var acc in pairAgg.Values)
            {
                matchedEdges.Add(acc.ToDto());
            }
        }

        // 3) Bounded Focus + Direction + Depth traversal (cycle-safe!)
        if (!string.IsNullOrWhiteSpace(resolvedFocusNodeKey))
        {
            var focusReachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { resolvedFocusNodeKey };
            var queue = new Queue<(string Key, int Dist)>();
            queue.Enqueue((resolvedFocusNodeKey, 0));

            var outAdj = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var inAdj = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var edge in matchedEdges)
            {
                if (!outAdj.TryGetValue(edge.SourceNodeKey, out var oList)) outAdj[edge.SourceNodeKey] = oList = [];
                oList.Add(edge.TargetNodeKey);
                if (!inAdj.TryGetValue(edge.TargetNodeKey, out var iList)) inAdj[edge.TargetNodeKey] = iList = [];
                iList.Add(edge.SourceNodeKey);
            }

            while (queue.Count > 0)
            {
                var (curr, dist) = queue.Dequeue();
                if (dist >= filter.Depth) continue;

                IEnumerable<string> nextKeys = filter.Direction switch
                {
                    "outgoing" => outAdj.GetValueOrDefault(curr) ?? [],
                    "incoming" => inAdj.GetValueOrDefault(curr) ?? [],
                    _ => (outAdj.GetValueOrDefault(curr) ?? []).Concat(inAdj.GetValueOrDefault(curr) ?? [])
                };

                foreach (var next in nextKeys)
                {
                    if (focusReachable.Add(next))
                        queue.Enqueue((next, dist + 1));
                }
            }

            matchedEdges = matchedEdges
                .Where(e =>
                {
                    if (!focusReachable.Contains(e.SourceNodeKey) || !focusReachable.Contains(e.TargetNodeKey))
                        return false;
                    if (filter.Depth == 1)
                    {
                        return filter.Direction switch
                        {
                            "outgoing" => e.SourceNodeKey.Equals(resolvedFocusNodeKey, StringComparison.OrdinalIgnoreCase),
                            "incoming" => e.TargetNodeKey.Equals(resolvedFocusNodeKey, StringComparison.OrdinalIgnoreCase),
                            _ => e.SourceNodeKey.Equals(resolvedFocusNodeKey, StringComparison.OrdinalIgnoreCase)
                                 || e.TargetNodeKey.Equals(resolvedFocusNodeKey, StringComparison.OrdinalIgnoreCase)
                        };
                    }
                    return true;
                })
                .ToList();
        }

        // 4) Stable ordering & authoritative totals BEFORE pagination
        matchedEdges = matchedEdges
            .OrderBy(e => e.RelationshipLayer, StringComparer.Ordinal)
            .ThenBy(e => e.SourceNodeKey, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.TargetNodeKey, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.RelationKind, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var totalMatchingFileEdges = matchedEdges.Count(e => e.RelationshipLayer == "file");
        var totalMatchingRelationships = matchedEdges.Count;
        var matchingNodeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in matchedEdges)
        {
            matchingNodeKeys.Add(e.SourceNodeKey);
            matchingNodeKeys.Add(e.TargetNodeKey);
        }
        if (!string.IsNullOrWhiteSpace(resolvedFocusNodeKey) && nodesByKey.ContainsKey(resolvedFocusNodeKey))
            matchingNodeKeys.Add(resolvedFocusNodeKey);

        // Facet counts computed across ALL matching edges (never just current page!)
        var sourceTypeFacets = matchedEdges
            .Select(e => nodesByKey[e.SourceNodeKey].NodeSubtype)
            .GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
            .Select(g => new GraphFacetCountDto(g.Key, g.Count()))
            .OrderByDescending(f => f.Count).ThenBy(f => f.Key, StringComparer.Ordinal)
            .ToList();

        var targetTypeFacets = matchedEdges
            .Select(e => nodesByKey[e.TargetNodeKey].NodeSubtype)
            .GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
            .Select(g => new GraphFacetCountDto(g.Key, g.Count()))
            .OrderByDescending(f => f.Count).ThenBy(f => f.Key, StringComparer.Ordinal)
            .ToList();

        var relationFacets = matchedEdges
            .GroupBy(e => e.RelationKind, StringComparer.OrdinalIgnoreCase)
            .Select(g => new GraphFacetCountDto(g.Key, g.Count()))
            .OrderByDescending(f => f.Count).ThenBy(f => f.Key, StringComparer.Ordinal)
            .ToList();

        var moduleFacets = matchingNodeKeys
            .Select(k => nodesByKey[k].ModuleKey)
            .GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
            .Select(g => new GraphFacetCountDto(g.Key, g.Count()))
            .OrderByDescending(f => f.Count).ThenBy(f => f.Key, StringComparer.Ordinal)
            .Take(40)
            .ToList();

        // 5) Paginate relationships
        var pagedEdges = matchedEdges
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToList();

        var visibleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in pagedEdges)
        {
            visibleKeys.Add(e.SourceNodeKey);
            visibleKeys.Add(e.TargetNodeKey);
        }
        if (!string.IsNullOrWhiteSpace(resolvedFocusNodeKey) && nodesByKey.ContainsKey(resolvedFocusNodeKey))
            visibleKeys.Add(resolvedFocusNodeKey);

        var pagedNodes = visibleKeys
            .Select(k => nodesByKey[k])
            .OrderBy(n => n.NodeKey, StringComparer.OrdinalIgnoreCase)
            .Select(n => new FilteredGraphNodeDto(
                n.NodeKey,
                n.NodeType,
                n.NodeSubtype,
                n.FilePath,
                n.Label,
                n.ModuleKey,
                n.InDegree,
                n.OutDegree,
                n.IsMissing,
                n.InCycle,
                n.FindingCount,
                n.CriticalFindingCount,
                IsExternalToScope: moduleScope.Count > 0 && !moduleScope.Contains(n.ModuleKey),
                IsFocus: !string.IsNullOrWhiteSpace(resolvedFocusNodeKey) && n.NodeKey.Equals(resolvedFocusNodeKey, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var hiddenRelationships = Math.Max(0, totalMatchingRelationships - pagedEdges.Count);

        return new FilteredGraphResultDto(
            graphSnap.Id,
            snap.CommitHash,
            graphSnap.GraphHash,
            TotalIndexedNodes: rawNodes.Count,
            TotalIndexedFileEdges: rawFileEdges.Count,
            TotalIndexedSymbolReferences: totalIndexedSymbolRefs,
            TotalMatchingNodes: matchingNodeKeys.Count,
            TotalMatchingFileEdges: totalMatchingFileEdges,
            TotalMatchingSymbolReferences: totalMatchingSymbolRefRecords,
            TotalMatchingRelationships: totalMatchingRelationships,
            DisplayedNodes: pagedNodes.Count,
            DisplayedRelationships: pagedEdges.Count,
            HiddenMatchingRelationships: hiddenRelationships,
            TraversalDepth: filter.Depth,
            Direction: filter.Direction,
            Page: filter.Page,
            PageSize: filter.PageSize,
            IsPaginated: totalMatchingRelationships > filter.PageSize,
            Nodes: pagedNodes,
            Edges: pagedEdges,
            UnresolvedReferences: unresolvedRefs,
            SourceTypeFacets: sourceTypeFacets,
            TargetTypeFacets: targetTypeFacets,
            RelationKindFacets: relationFacets,
            ModuleFacets: moduleFacets);
    }

    public async Task<ArchitectureSummaryDto?> GetArchitectureSummaryAsync(
        Guid projectId,
        string? commitSha,
        CancellationToken cancellationToken = default)
    {
        var snap = await ResolveSnapshotAsync(projectId, commitSha, cancellationToken);
        if (snap is null) return null;

        var meta = await ResolveLatestMetadataRunAsync(projectId, snap.CommitHash, cancellationToken);
        var project = await context.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);
        var mainScene = meta is null
            ? null
            : await context.Dependencies.AsNoTracking()
                .Where(d => d.MetadataRunId == meta.Id && d.Relation == "main_scene")
                .Select(d => d.TargetPath)
                .FirstOrDefaultAsync(cancellationToken);

        var analysisRun = await context.AnalysisRuns.AsNoTracking()
            .Where(a => a.ProjectId == projectId && a.SnapshotId == snap.Id && a.Status == RunStatus.Completed)
            .OrderByDescending(a => a.StartedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var graphSnap = await context.DependencyGraphSnapshots.AsNoTracking()
            .Where(g => g.ProjectId == projectId && g.SnapshotId == snap.Id)
            .OrderByDescending(g => g.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var latestReport = await context.HealthReports.AsNoTracking()
            .Where(h => h.ProjectId == projectId && h.SnapshotId == snap.Id)
            .OrderByDescending(h => h.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var modules = meta is null
            ? []
            : await context.CodeModules.AsNoTracking()
                .Where(m => m.SnapshotId == snap.Id && m.MetadataRunId == meta.Id)
                .OrderBy(m => m.ModuleKey)
                .ToListAsync(cancellationToken);

        var moduleEdges = meta is null
            ? []
            : await context.CodeModuleEdges.AsNoTracking()
                .Where(e => e.SnapshotId == snap.Id && e.MetadataRunId == meta.Id)
                .OrderByDescending(e => e.ReferenceCount).ThenBy(e => e.SourceModuleKey).ThenBy(e => e.TargetModuleKey)
                .ToListAsync(cancellationToken);

        var projectRoot = modules.Select(m => m.ProjectRootPath).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? string.Empty;

        // Real totals from DB (never capped by pagination!)
        var sceneCount = meta is null ? 0 : await context.Scenes.AsNoTracking().CountAsync(s => s.MetadataRunId == meta.Id, cancellationToken);
        var scriptCount = meta is null ? 0 : await context.Scripts.AsNoTracking().CountAsync(s => s.MetadataRunId == meta.Id, cancellationToken);
        var assetCount = meta is null ? 0 : await context.Assets.AsNoTracking().CountAsync(a => a.MetadataRunId == meta.Id, cancellationToken);

        var symbolKindCounts = meta is null
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : await context.CodeSymbols.AsNoTracking()
                .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id)
                .GroupBy(s => s.SymbolKind)
                .Select(g => new { Kind = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Kind, x => x.Count, StringComparer.OrdinalIgnoreCase, cancellationToken);

        var totalSymbols = symbolKindCounts.Values.Sum();
        var functionCount = symbolKindCounts.GetValueOrDefault(CodeSymbolKinds.Function)
            + symbolKindCounts.GetValueOrDefault(CodeSymbolKinds.Method)
            + symbolKindCounts.GetValueOrDefault(CodeSymbolKinds.StaticMethod);
        var classCount = symbolKindCounts.GetValueOrDefault(CodeSymbolKinds.Class)
            + symbolKindCounts.GetValueOrDefault(CodeSymbolKinds.InnerClass);
        var variableCount = symbolKindCounts.GetValueOrDefault(CodeSymbolKinds.MemberVariable)
            + symbolKindCounts.GetValueOrDefault(CodeSymbolKinds.LocalVariable)
            + symbolKindCounts.GetValueOrDefault(CodeSymbolKinds.ExportedProperty)
            + symbolKindCounts.GetValueOrDefault(CodeSymbolKinds.Constant);
        var signalCount = symbolKindCounts.GetValueOrDefault(CodeSymbolKinds.Signal);

        var refStatusCounts = meta is null
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : await context.CodeReferences.AsNoTracking()
                .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id)
                .GroupBy(r => r.ResolutionStatus)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Status, x => x.Count, StringComparer.OrdinalIgnoreCase, cancellationToken);

        var totalRefs = refStatusCounts.Values.Sum();
        var resolvedRefs = refStatusCounts.GetValueOrDefault(CodeResolutionStatuses.Resolved);
        var unresolvedRefs = refStatusCounts.GetValueOrDefault(CodeResolutionStatuses.Unresolved)
            + refStatusCounts.GetValueOrDefault(CodeResolutionStatuses.Dynamic)
            + refStatusCounts.GetValueOrDefault(CodeResolutionStatuses.MultipleCandidates);

        var parserVersion = meta is null ? null : await context.CodeSymbols.AsNoTracking()
            .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id)
            .Select(s => s.ParserVersion)
            .FirstOrDefaultAsync(cancellationToken);
        var resolverVersion = meta is null ? null : await context.CodeReferences.AsNoTracking()
            .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id)
            .Select(r => r.ResolverVersion)
            .FirstOrDefaultAsync(cancellationToken);

        var autoloads = meta is null
            ? []
            : await context.CodeSymbols.AsNoTracking()
                .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id && s.SymbolKind == CodeSymbolKinds.Autoload)
                .OrderBy(s => s.Name)
                .Select(s => new AutoloadSummaryDto(s.Name, s.FilePath, s.StableSymbolId, s.ModuleKey ?? "root"))
                .Take(100)
                .ToListAsync(cancellationToken);

        // Graph nodes & edges for cycles, shared resources, and file counts
        var graphNodes = graphSnap is null
            ? []
            : await context.DependencyGraphNodes.AsNoTracking()
                .Where(n => n.GraphSnapshotId == graphSnap.Id)
                .ToListAsync(cancellationToken);
        var graphEdges = graphSnap is null
            ? []
            : await context.DependencyGraphEdges.AsNoTracking()
                .Where(e => e.GraphSnapshotId == graphSnap.Id)
                .ToListAsync(cancellationToken);

        var nodeMap = graphNodes.ToDictionary(n => n.NodeKey, ToFeatureNode, StringComparer.OrdinalIgnoreCase);
        var resourceCount = graphNodes.Count(n => GraphNodeSubtypes.Classify(n.NodeType, n.FilePath) == GraphNodeSubtypes.Resource);
        var indexedFiles = Math.Max(graphNodes.Count, modules.Sum(m => m.FileCount));

        // Tarjan SCC groups for actual circular dependency groups
        var cycleGroups = ComputeCycleGroups(nodeMap, graphEdges, projectRoot);
        var cyclicModules = new HashSet<string>(cycleGroups.SelectMany(g => g.Modules), StringComparer.OrdinalIgnoreCase);

        // Important findings & per-module critical counts
        var criticalByModule = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var importantFindings = new List<HealthFindingItemDto>();
        int criticalCount = 0, warningCount = 0, infoCount = 0, findingCount = 0;

        if (latestReport is not null)
        {
            var allFindings = await context.HealthIssues.AsNoTracking()
                .Where(f => f.ReportId == latestReport.Id)
                .ToListAsync(cancellationToken);

            var findingStates = await context.FindingStates.AsNoTracking()
                .Where(f => f.ProjectId == projectId)
                .ToDictionaryAsync(f => f.StableFindingKey, StringComparer.Ordinal, cancellationToken);

            findingCount = allFindings.Count;
            foreach (var f in allFindings)
            {
                var sev = (f.Severity ?? "info").Trim().ToLowerInvariant();
                if (sev == "critical") criticalCount++;
                else if (sev == "warning") warningCount++;
                else infoCount++;

                if (sev == "critical" && !string.IsNullOrWhiteSpace(f.FilePath))
                {
                    var mod = CodeModuleProjection.ModuleKeyFor(f.FilePath, projectRoot);
                    criticalByModule[mod] = criticalByModule.GetValueOrDefault(mod) + 1;
                }
            }

            importantFindings = allFindings
                .OrderBy(f => f.Severity == "critical" ? 0 : f.Severity == "warning" ? 1 : 2)
                .ThenBy(f => f.IssueType, StringComparer.Ordinal)
                .Take(15)
                .Select(i =>
                {
                    var stableKey = DeterministicHealthEngine.ComputeStableKey(i.IssueType, i.FilePath, i.NodePath, i.Message);
                    string category = "maintainability";
                    string? recommendation = null;
                    if (!string.IsNullOrWhiteSpace(i.DetailsJson))
                    {
                        try
                        {
                            using var doc = JsonDocument.Parse(i.DetailsJson);
                            if (doc.RootElement.TryGetProperty("stableFindingKey", out var k) && k.ValueKind == JsonValueKind.String) stableKey = k.GetString()!;
                            if (doc.RootElement.TryGetProperty("category", out var c) && c.ValueKind == JsonValueKind.String) category = c.GetString()!;
                            if (doc.RootElement.TryGetProperty("recommendation", out var rec) && rec.ValueKind == JsonValueKind.String) recommendation = rec.GetString();
                        }
                        catch (JsonException) { }
                    }
                    findingStates.TryGetValue(stableKey, out var st);
                    return new HealthFindingItemDto(
                        i.Id, stableKey, i.IssueType, category, i.Severity, i.FilePath, i.NodePath, i.Message, recommendation,
                        i.IsSuppressed, st is not null ? Domain.Entities.Collab.FindingState.ToApiString(st.Status) : "open",
                        st?.Priority ?? (i.Severity == "critical" ? "high" : "medium"),
                        st?.AssigneeUserId, st?.DueDate, i.CreatedAt);
                })
                .ToList();
        }

        // Incoming / outgoing distinct module edges per module
        var modOut = moduleEdges.GroupBy(e => e.SourceModuleKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(e => e.TargetModuleKey).Distinct(StringComparer.OrdinalIgnoreCase).Count(), StringComparer.OrdinalIgnoreCase);
        var modIn = moduleEdges.GroupBy(e => e.TargetModuleKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(e => e.SourceModuleKey).Distinct(StringComparer.OrdinalIgnoreCase).Count(), StringComparer.OrdinalIgnoreCase);

        var hierarchy = modules.Select(m =>
        {
            var slash = m.ModuleKey.LastIndexOf('/');
            var parentKey = slash > 0 ? m.ModuleKey[..slash] : null;
            return new ModuleHierarchyItemDto(
                m.ModuleKey,
                m.Label,
                parentKey,
                m.DetectionBasis,
                m.FileCount,
                m.SceneCount,
                m.ScriptCount,
                m.ResourceCount,
                m.AssetCount,
                m.SymbolCount,
                m.ReferenceCount,
                modIn.GetValueOrDefault(m.ModuleKey),
                modOut.GetValueOrDefault(m.ModuleKey),
                cyclicModules.Contains(m.ModuleKey),
                criticalByModule.GetValueOrDefault(m.ModuleKey));
        }).ToList();

        var largestModules = hierarchy
            .OrderByDescending(m => m.FileCount).ThenByDescending(m => m.SymbolCount)
            .Take(12)
            .ToList();

        // Most referenced scripts (combining real incoming symbol refs + file deps cleanly)
        var scriptSymRefsIn = meta is null
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : await context.CodeReferences.AsNoTracking()
                .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id && r.TargetFilePath != null && r.ResolutionStatus == CodeResolutionStatuses.Resolved)
                .GroupBy(r => r.TargetFilePath!)
                .Select(g => new { Path = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => NormalizePathKey(x.Path), x => x.Count, StringComparer.OrdinalIgnoreCase, cancellationToken);

        var scriptSymCounts = meta is null
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : await context.CodeSymbols.AsNoTracking()
                .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id)
                .GroupBy(s => s.FilePath)
                .Select(g => new { Path = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => NormalizePathKey(x.Path), x => x.Count, StringComparer.OrdinalIgnoreCase, cancellationToken);

        var mostReferencedScripts = nodeMap.Values
            .Where(n => GraphNodeSubtypes.Classify(n.NodeType, n.FilePath) is GraphNodeSubtypes.GdScript or GraphNodeSubtypes.CSharp)
            .Select(n =>
            {
                var p = NormalizePathKey(n.FilePath);
                return new RankedScriptRefDto(
                    p,
                    CodeModuleProjection.ModuleKeyFor(p, projectRoot),
                    scriptSymRefsIn.GetValueOrDefault(p),
                    n.InDegree,
                    scriptSymCounts.GetValueOrDefault(p));
            })
            .OrderByDescending(x => x.IncomingReferenceCount).ThenByDescending(x => x.IncomingFileDependencyCount).ThenBy(x => x.FilePath, StringComparer.Ordinal)
            .Take(12)
            .ToList();

        // Shared resources (non-script files referenced by >= 2 distinct files)
        var incomingByTarget = graphEdges
            .GroupBy(e => e.TargetNodeKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(e => e.SourceNodeKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);

        var sharedResources = nodeMap.Values
            .Where(n => GraphNodeSubtypes.Classify(n.NodeType, n.FilePath) is not (GraphNodeSubtypes.GdScript or GraphNodeSubtypes.CSharp or GraphNodeSubtypes.Project))
            .Select(n =>
            {
                var callers = incomingByTarget.GetValueOrDefault(n.NodeKey) ?? [];
                var callerModules = callers
                    .Select(ck => nodeMap.TryGetValue(ck, out var cn) ? CodeModuleProjection.ModuleKeyFor(cn.FilePath, projectRoot) : "root")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(m => m, StringComparer.Ordinal)
                    .Take(8)
                    .ToList();
                return new SharedResourceSummaryDto(
                    NormalizePathKey(n.FilePath),
                    GraphNodeSubtypes.Classify(n.NodeType, n.FilePath),
                    CodeModuleProjection.ModuleKeyFor(n.FilePath, projectRoot),
                    callers.Count,
                    callerModules);
            })
            .Where(r => r.ReferencingFileCount >= 2)
            .OrderByDescending(r => r.ReferencingFileCount).ThenBy(r => r.FilePath, StringComparer.Ordinal)
            .Take(12)
            .ToList();

        var majorCrossModule = moduleEdges
            .Where(e => !string.Equals(e.SourceModuleKey, e.TargetModuleKey, StringComparison.OrdinalIgnoreCase))
            .Take(20)
            .Select(e => new CodeModuleEdgeDto(e.SourceModuleKey, e.TargetModuleKey, e.RelationKind, e.ReferenceCount, e.FileEdgeCount))
            .ToList();

        var limitations = new List<string>();
        if (modules.Any(m => string.Equals(m.DetectionBasis, "directory_structure", StringComparison.OrdinalIgnoreCase)))
            limitations.Add("Modules are grouped by repository directory structure (directory_structure) unless stronger ownership metadata is present.");
        if (unresolvedRefs > 0)
            limitations.Add($"{unresolvedRefs} symbol references are dynamic, ambiguous, or unresolved via static analysis.");
        if (string.IsNullOrWhiteSpace(mainScene))
            limitations.Add("Main scene was not declared or could not be extracted from project.godot.");
        if (graphSnap is null)
            limitations.Add("File dependency graph snapshot is not available for this revision.");

        var coveragePct = totalRefs > 0 ? Math.Round(resolvedRefs * 100.0 / totalRefs, 1) : 100.0;

        var stats = new ArchitectureStatsDto(
            IndexedFiles: indexedFiles,
            ModuleCount: modules.Count,
            SceneCount: sceneCount,
            ScriptCount: scriptCount,
            ResourceCount: resourceCount,
            AssetCount: assetCount,
            FunctionCount: functionCount,
            ClassCount: classCount,
            VariableCount: variableCount,
            SignalCount: signalCount,
            SymbolCount: totalSymbols,
            ReferenceCount: totalRefs,
            ResolvedReferenceCount: resolvedRefs,
            UnresolvedReferenceCount: unresolvedRefs,
            FileDependencyCount: graphEdges.Count,
            CycleCount: cycleGroups.Count,
            FindingCount: findingCount,
            CriticalFindingCount: criticalCount,
            WarningFindingCount: warningCount,
            InfoFindingCount: infoCount,
            ResolutionCoveragePercent: coveragePct,
            AnalysisMode: analysisRun?.ExecutionMode ?? meta?.RunType);

        return new ArchitectureSummaryDto(
            snap.CommitHash,
            projectRoot,
            project?.Name,
            mainScene,
            project?.GodotVersion,
            parserVersion ?? analysisRun?.ParserVersion,
            resolverVersion,
            analysisRun?.RuleSetVersion,
            stats,
            autoloads,
            hierarchy,
            largestModules,
            mostReferencedScripts,
            majorCrossModule,
            sharedResources,
            cycleGroups,
            importantFindings,
            limitations);
    }

    public async Task<DependencyMatrixDto?> GetDependencyMatrixAsync(
        Guid projectId,
        string? commitSha,
        string metric,
        IReadOnlyList<string>? referenceKinds,
        IReadOnlyList<string>? resolutionStatuses,
        string? search,
        string? sort,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var snap = await ResolveSnapshotAsync(projectId, commitSha, cancellationToken);
        if (snap is null) return null;

        var meta = await ResolveLatestMetadataRunAsync(projectId, snap.CommitHash, cancellationToken);
        if (meta is null) return null;

        var modules = await context.CodeModules.AsNoTracking()
            .Where(m => m.SnapshotId == snap.Id && m.MetadataRunId == meta.Id)
            .OrderBy(m => m.ModuleKey)
            .ToListAsync(cancellationToken);

        var projectRoot = modules.Select(m => m.ProjectRootPath).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? string.Empty;

        var appliedResolutions = (resolutionStatuses ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (appliedResolutions.Count == 0)
            appliedResolutions.Add(CodeResolutionStatuses.Resolved);

        var refKindFilter = NormalizeSet(referenceKinds);
        var cellMap = new Dictionary<(string Src, string Tgt), MatrixCellAccumulator>();

        // File-level directional counts from authoritative DependencyGraphEdges
        var graphSnapId = await context.DependencyGraphSnapshots.AsNoTracking()
            .Where(g => g.ProjectId == projectId && g.SnapshotId == snap.Id)
            .OrderByDescending(g => g.CreatedAt)
            .Select(g => (Guid?)g.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (graphSnapId is not null)
        {
            var gNodes = await context.DependencyGraphNodes.AsNoTracking()
                .Where(n => n.GraphSnapshotId == graphSnapId.Value)
                .Select(n => new { n.NodeKey, n.FilePath })
                .ToDictionaryAsync(n => n.NodeKey, n => CodeModuleProjection.ModuleKeyFor(n.FilePath ?? n.NodeKey, projectRoot), StringComparer.OrdinalIgnoreCase, cancellationToken);

            var gEdges = await context.DependencyGraphEdges.AsNoTracking()
                .Where(e => e.GraphSnapshotId == graphSnapId.Value)
                .Select(e => new { e.SourceNodeKey, e.TargetNodeKey })
                .ToListAsync(cancellationToken);

            foreach (var e in gEdges)
            {
                if (!gNodes.TryGetValue(e.SourceNodeKey, out var sm) || !gNodes.TryGetValue(e.TargetNodeKey, out var tm))
                    continue;
                if (string.Equals(sm, tm, StringComparison.OrdinalIgnoreCase)) continue;
                var key = (sm, tm);
                if (!cellMap.TryGetValue(key, out var acc)) cellMap[key] = acc = new MatrixCellAccumulator(sm, tm);
                acc.FileDependencyCount++;
            }
        }

        // Symbol-level directional counts from authoritative CodeReferences (never capped!)
        var refQuery = context.CodeReferences.AsNoTracking()
            .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id && r.TargetFilePath != null &&
                        appliedResolutions.Contains(r.ResolutionStatus));
        if (refKindFilter.Count > 0)
        {
            var kindsArr = refKindFilter.ToArray();
            refQuery = refQuery.Where(r => kindsArr.Contains(r.ReferenceKind));
        }

        var symRefRows = await refQuery
            .Select(r => new { r.SourceFilePath, r.ModuleKey, r.TargetFilePath, r.ReferenceKind })
            .ToListAsync(cancellationToken);

        foreach (var r in symRefRows)
        {
            var sm = !string.IsNullOrWhiteSpace(r.ModuleKey)
                ? r.ModuleKey
                : CodeModuleProjection.ModuleKeyFor(r.SourceFilePath, projectRoot);
            var tm = CodeModuleProjection.ModuleKeyFor(r.TargetFilePath!, projectRoot);
            if (string.Equals(sm, tm, StringComparison.OrdinalIgnoreCase)) continue;
            var key = (sm, tm);
            if (!cellMap.TryGetValue(key, out var acc)) cellMap[key] = acc = new MatrixCellAccumulator(sm, tm);
            acc.AddSymbolReference(r.ReferenceKind);
        }

        // Compute primary count per cell strictly according to the selected metric (never conflating file + symbol!)
        int PrimaryValue(MatrixCellAccumulator c) => metric switch
        {
            MatrixMetrics.FileDependencies => c.FileDependencyCount,
            MatrixMetrics.MethodCalls => c.MethodCallCount + c.FunctionCallCount,
            MatrixMetrics.PropertyReads => c.PropertyReadCount,
            MatrixMetrics.PropertyWrites => c.PropertyWriteCount,
            MatrixMetrics.PropertyReadWrite => c.PropertyReadWriteCount,
            MatrixMetrics.SignalRelationships => c.SignalCount,
            _ => c.TotalSymbolReferences
        };

        var metricLayer = metric == MatrixMetrics.FileDependencies ? "file" : "symbol";

        // Cycle detection across module graph for the selected metric
        var activeDirectedEdges = cellMap.Values
            .Where(c => PrimaryValue(c) > 0)
            .Select(c => (c.SourceModuleKey, c.TargetModuleKey))
            .ToList();
        var cyclicModSet = FindCyclicModules(activeDirectedEdges);

        var outgoingTotals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var incomingTotals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var totalDirectional = 0;

        foreach (var c in cellMap.Values)
        {
            var v = PrimaryValue(c);
            if (v <= 0) continue;
            totalDirectional += v;
            outgoingTotals[c.SourceModuleKey] = outgoingTotals.GetValueOrDefault(c.SourceModuleKey) + v;
            incomingTotals[c.TargetModuleKey] = incomingTotals.GetValueOrDefault(c.TargetModuleKey) + v;
        }

        var moduleItems = modules
            .Select(m => new MatrixModuleDto(
                m.ModuleKey,
                m.Label,
                m.DetectionBasis,
                m.FileCount,
                m.SymbolCount,
                outgoingTotals.GetValueOrDefault(m.ModuleKey),
                incomingTotals.GetValueOrDefault(m.ModuleKey),
                cyclicModSet.Contains(m.ModuleKey)))
            .AsEnumerable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            moduleItems = moduleItems.Where(m =>
                m.ModuleKey.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                m.Label.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        moduleItems = (sort ?? "total_desc").Trim().ToLowerInvariant() switch
        {
            "outgoing_desc" => moduleItems.OrderByDescending(m => m.OutgoingTotal).ThenBy(m => m.ModuleKey, StringComparer.Ordinal),
            "incoming_desc" => moduleItems.OrderByDescending(m => m.IncomingTotal).ThenBy(m => m.ModuleKey, StringComparer.Ordinal),
            "files_desc" => moduleItems.OrderByDescending(m => m.FileCount).ThenBy(m => m.ModuleKey, StringComparer.Ordinal),
            "name_asc" => moduleItems.OrderBy(m => m.ModuleKey, StringComparer.Ordinal),
            _ => moduleItems.OrderByDescending(m => m.OutgoingTotal + m.IncomingTotal).ThenByDescending(m => m.FileCount).ThenBy(m => m.ModuleKey, StringComparer.Ordinal)
        };

        var orderedModules = moduleItems.ToList();
        var pagedModules = orderedModules.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        var visibleModSet = new HashSet<string>(pagedModules.Select(m => m.ModuleKey), StringComparer.OrdinalIgnoreCase);

        var visibleCells = cellMap.Values
            .Where(c => visibleModSet.Contains(c.SourceModuleKey) && visibleModSet.Contains(c.TargetModuleKey) && PrimaryValue(c) > 0)
            .OrderBy(c => c.SourceModuleKey, StringComparer.Ordinal)
            .ThenBy(c => c.TargetModuleKey, StringComparer.Ordinal)
            .Select(c => new MatrixCellDto(
                c.SourceModuleKey,
                c.TargetModuleKey,
                PrimaryValue(c),
                c.FileDependencyCount,
                c.TotalSymbolReferences,
                c.MethodCallCount,
                c.FunctionCallCount,
                c.PropertyReadCount,
                c.PropertyWriteCount,
                c.PropertyReadWriteCount,
                c.SignalCount))
            .ToList();

        return new DependencyMatrixDto(
            snap.CommitHash,
            metric,
            metricLayer,
            appliedResolutions,
            orderedModules.Count,
            page,
            pageSize,
            totalDirectional,
            pagedModules,
            visibleCells);
    }

    public async Task<DependencyPathResultDto?> FindDependencyPathsAsync(
        Guid projectId,
        string? commitSha,
        string sourceType,
        string sourceId,
        string targetType,
        string targetId,
        int maxDepth,
        int maxPaths,
        bool includeReverse,
        IReadOnlyList<string>? relationKinds,
        bool includeSymbolRefs,
        CancellationToken cancellationToken = default)
    {
        var snap = await ResolveSnapshotAsync(projectId, commitSha, cancellationToken);
        if (snap is null) return null;

        var meta = await ResolveLatestMetadataRunAsync(projectId, snap.CommitHash, cancellationToken);
        var graphSnap = await context.DependencyGraphSnapshots.AsNoTracking()
            .Where(g => g.ProjectId == projectId && g.SnapshotId == snap.Id)
            .OrderByDescending(g => g.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var projectRoot = meta is null
            ? string.Empty
            : await context.CodeModules.AsNoTracking()
                .Where(m => m.SnapshotId == snap.Id && m.MetadataRunId == meta.Id && m.ProjectRootPath != null && m.ProjectRootPath != "")
                .Select(m => m.ProjectRootPath!)
                .FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

        var allowedKinds = NormalizeSet(relationKinds);

        // Build directed adjacency list matching requested level
        var adj = new Dictionary<string, List<DependencyPathEdgeDto>>(StringComparer.OrdinalIgnoreCase);
        var reverseAdj = new Dictionary<string, List<DependencyPathEdgeDto>>(StringComparer.OrdinalIgnoreCase);

        void AddEdge(DependencyPathEdgeDto edge)
        {
            if (string.Equals(edge.SourceKey, edge.TargetKey, StringComparison.OrdinalIgnoreCase)) return;
            if (!adj.TryGetValue(edge.SourceKey, out var fwd)) adj[edge.SourceKey] = fwd = [];
            if (!fwd.Any(existing => existing.TargetKey.Equals(edge.TargetKey, StringComparison.OrdinalIgnoreCase) && existing.RelationKind == edge.RelationKind && existing.RelationshipLayer == edge.RelationshipLayer))
                fwd.Add(edge);

            if (!reverseAdj.TryGetValue(edge.TargetKey, out var rev)) reverseAdj[edge.TargetKey] = rev = [];
            if (!rev.Any(existing => existing.SourceKey.Equals(edge.SourceKey, StringComparison.OrdinalIgnoreCase) && existing.RelationKind == edge.RelationKind && existing.RelationshipLayer == edge.RelationshipLayer))
                rev.Add(edge);
        }

        string effectiveSourceKey = sourceId;
        string effectiveTargetKey = targetId;

        if (sourceType == "module" && targetType == "module")
        {
            if (graphSnap is not null)
            {
                var gNodes = await context.DependencyGraphNodes.AsNoTracking()
                    .Where(n => n.GraphSnapshotId == graphSnap.Id)
                    .ToDictionaryAsync(n => n.NodeKey, n => new { Path = NormalizePathKey(n.FilePath ?? n.NodeKey), Mod = CodeModuleProjection.ModuleKeyFor(n.FilePath ?? n.NodeKey, projectRoot) }, StringComparer.OrdinalIgnoreCase, cancellationToken);

                var gEdges = await context.DependencyGraphEdges.AsNoTracking()
                    .Where(e => e.GraphSnapshotId == graphSnap.Id)
                    .ToListAsync(cancellationToken);

                foreach (var e in gEdges)
                {
                    if (allowedKinds.Count > 0 && !allowedKinds.Contains(e.Relation)) continue;
                    if (!gNodes.TryGetValue(e.SourceNodeKey, out var s) || !gNodes.TryGetValue(e.TargetNodeKey, out var t)) continue;
                    AddEdge(new DependencyPathEdgeDto(s.Mod, t.Mod, CodeModuleProjection.LabelFor(s.Mod), CodeModuleProjection.LabelFor(t.Mod), "file", e.Relation, CodeResolutionStatuses.Resolved, s.Path, null));
                }
            }

            if (includeSymbolRefs && meta is not null)
            {
                var modEdges = await context.CodeModuleEdges.AsNoTracking()
                    .Where(e => e.SnapshotId == snap.Id && e.MetadataRunId == meta.Id)
                    .ToListAsync(cancellationToken);
                foreach (var e in modEdges)
                {
                    if (allowedKinds.Count > 0 && !allowedKinds.Contains(e.RelationKind)) continue;
                    AddEdge(new DependencyPathEdgeDto(e.SourceModuleKey, e.TargetModuleKey, CodeModuleProjection.LabelFor(e.SourceModuleKey), CodeModuleProjection.LabelFor(e.TargetModuleKey), "symbol", e.RelationKind, CodeResolutionStatuses.Resolved, null, null));
                }
            }
        }
        else if (sourceType == "symbol" && targetType == "symbol" && meta is not null)
        {
            var symMap = await context.CodeSymbols.AsNoTracking()
                .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id)
                .Select(s => new { s.StableSymbolId, s.QualifiedName, s.Name, s.FilePath })
                .ToDictionaryAsync(s => s.StableSymbolId, StringComparer.OrdinalIgnoreCase, cancellationToken);

            var refs = await context.CodeReferences.AsNoTracking()
                .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id && r.SourceSymbolId != null && r.TargetSymbolId != null)
                .ToListAsync(cancellationToken);

            foreach (var r in refs)
            {
                if (allowedKinds.Count > 0 && !allowedKinds.Contains(r.ReferenceKind)) continue;
                var sLabel = symMap.TryGetValue(r.SourceSymbolId!, out var sInfo) ? sInfo.QualifiedName : r.SourceSymbolId!;
                var tLabel = symMap.TryGetValue(r.TargetSymbolId!, out var tInfo) ? tInfo.QualifiedName : r.TargetSymbolId!;
                AddEdge(new DependencyPathEdgeDto(
                    r.SourceSymbolId!, r.TargetSymbolId!, sLabel, tLabel,
                    "symbol", r.ReferenceKind, r.ResolutionStatus, r.SourceFilePath,
                    new CodeRangeDto(r.RangeStartLine, r.RangeStartColumn, r.RangeEndLine, r.RangeEndColumn)));
            }
        }
        else
        {
            // File-level (or mixed symbol/module -> resolve endpoints to file paths)
            if (sourceType == "symbol" && meta is not null)
            {
                var p = await context.CodeSymbols.AsNoTracking()
                    .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id && s.StableSymbolId == sourceId)
                    .Select(s => s.FilePath)
                    .FirstOrDefaultAsync(cancellationToken);
                if (!string.IsNullOrWhiteSpace(p)) effectiveSourceKey = NormalizePathKey(p);
            }
            else effectiveSourceKey = NormalizePathKey(sourceId);

            if (targetType == "symbol" && meta is not null)
            {
                var p = await context.CodeSymbols.AsNoTracking()
                    .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id && s.StableSymbolId == targetId)
                    .Select(s => s.FilePath)
                    .FirstOrDefaultAsync(cancellationToken);
                if (!string.IsNullOrWhiteSpace(p)) effectiveTargetKey = NormalizePathKey(p);
            }
            else effectiveTargetKey = NormalizePathKey(targetId);

            if (graphSnap is not null)
            {
                var gNodes = await context.DependencyGraphNodes.AsNoTracking()
                    .Where(n => n.GraphSnapshotId == graphSnap.Id)
                    .ToDictionaryAsync(n => n.NodeKey, n => new { Path = NormalizePathKey(n.FilePath ?? n.NodeKey), n.Label }, StringComparer.OrdinalIgnoreCase, cancellationToken);

                var gEdges = await context.DependencyGraphEdges.AsNoTracking()
                    .Where(e => e.GraphSnapshotId == graphSnap.Id)
                    .ToListAsync(cancellationToken);

                foreach (var e in gEdges)
                {
                    if (allowedKinds.Count > 0 && !allowedKinds.Contains(e.Relation)) continue;
                    if (!gNodes.TryGetValue(e.SourceNodeKey, out var s) || !gNodes.TryGetValue(e.TargetNodeKey, out var t)) continue;
                    AddEdge(new DependencyPathEdgeDto(s.Path, t.Path, s.Label, t.Label, "file", e.Relation, CodeResolutionStatuses.Resolved, s.Path, null));
                }
            }

            if (includeSymbolRefs && meta is not null)
            {
                var refs = await context.CodeReferences.AsNoTracking()
                    .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id && r.TargetFilePath != null && r.ResolutionStatus == CodeResolutionStatuses.Resolved)
                    .Select(r => new { r.SourceFilePath, r.TargetFilePath, r.ReferenceKind, r.ResolutionStatus, r.RangeStartLine, r.RangeStartColumn, r.RangeEndLine, r.RangeEndColumn })
                    .ToListAsync(cancellationToken);

                foreach (var r in refs)
                {
                    if (allowedKinds.Count > 0 && !allowedKinds.Contains(r.ReferenceKind)) continue;
                    var sp = NormalizePathKey(r.SourceFilePath);
                    var tp = NormalizePathKey(r.TargetFilePath!);
                    AddEdge(new DependencyPathEdgeDto(
                        sp, tp, Path.GetFileName(sp), Path.GetFileName(tp),
                        "symbol", r.ReferenceKind, r.ResolutionStatus, sp,
                        new CodeRangeDto(r.RangeStartLine, r.RangeStartColumn, r.RangeEndLine, r.RangeEndColumn)));
                }
            }
        }

        var (status, reason, visitedCount, forwardPaths) = RunBoundedBfsPaths(adj, effectiveSourceKey, effectiveTargetKey, maxDepth, maxPaths, PathFinderTraversalBudget);

        string? reverseStatus = null;
        IReadOnlyList<DependencyPathDto> reversePaths = [];
        if (includeReverse)
        {
            var rev = RunBoundedBfsPaths(adj, effectiveTargetKey, effectiveSourceKey, maxDepth, maxPaths, PathFinderTraversalBudget);
            reverseStatus = rev.Status;
            reversePaths = rev.Paths;
        }

        return new DependencyPathResultDto(
            snap.CommitHash,
            status,
            reason,
            sourceType,
            sourceId,
            targetType,
            targetId,
            maxDepth,
            visitedCount,
            PathFinderTraversalBudget,
            forwardPaths,
            reverseStatus,
            reversePaths);
    }

    public async Task<ArchitectureHotspotsDto?> GetArchitectureHotspotsAsync(
        Guid projectId,
        string? commitSha,
        int limit,
        string? baseCommitSha,
        CancellationToken cancellationToken = default)
    {
        var snap = await ResolveSnapshotAsync(projectId, commitSha, cancellationToken);
        if (snap is null) return null;

        var meta = await ResolveLatestMetadataRunAsync(projectId, snap.CommitHash, cancellationToken);
        var graphSnap = await context.DependencyGraphSnapshots.AsNoTracking()
            .Where(g => g.ProjectId == projectId && g.SnapshotId == snap.Id)
            .OrderByDescending(g => g.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var modules = meta is null
            ? []
            : await context.CodeModules.AsNoTracking()
                .Where(m => m.SnapshotId == snap.Id && m.MetadataRunId == meta.Id)
                .ToListAsync(cancellationToken);
        var moduleMap = modules.ToDictionary(m => m.ModuleKey, StringComparer.OrdinalIgnoreCase);
        var projectRoot = modules.Select(m => m.ProjectRootPath).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? string.Empty;

        var rawNodes = graphSnap is null
            ? []
            : await context.DependencyGraphNodes.AsNoTracking()
                .Where(n => n.GraphSnapshotId == graphSnap.Id)
                .ToListAsync(cancellationToken);
        var rawEdges = graphSnap is null
            ? []
            : await context.DependencyGraphEdges.AsNoTracking()
                .Where(e => e.GraphSnapshotId == graphSnap.Id)
                .ToListAsync(cancellationToken);

        var nodeDtos = rawNodes.Select(ToFeatureNode).ToList();
        var nodeByKey = nodeDtos.ToDictionary(n => n.NodeKey, StringComparer.OrdinalIgnoreCase);

        var highestFanIn = nodeDtos
            .Where(n => n.InDegree > 0)
            .OrderByDescending(n => n.InDegree).ThenBy(n => n.FilePath, StringComparer.Ordinal)
            .Take(limit)
            .Select(n => new HotspotFileDto(n.NodeKey, NormalizePathKey(n.FilePath), GraphNodeSubtypes.Classify(n.NodeType, n.FilePath), CodeModuleProjection.ModuleKeyFor(n.FilePath, projectRoot), n.InDegree, n.InDegree, n.OutDegree, n.InCycle))
            .ToList();

        var highestFanOut = nodeDtos
            .Where(n => n.OutDegree > 0)
            .OrderByDescending(n => n.OutDegree).ThenBy(n => n.FilePath, StringComparer.Ordinal)
            .Take(limit)
            .Select(n => new HotspotFileDto(n.NodeKey, NormalizePathKey(n.FilePath), GraphNodeSubtypes.Classify(n.NodeType, n.FilePath), CodeModuleProjection.ModuleKeyFor(n.FilePath, projectRoot), n.OutDegree, n.InDegree, n.OutDegree, n.InCycle))
            .ToList();

        var mostReferencedFunctions = new List<HotspotSymbolDto>();
        var mostAccessedVariables = new List<HotspotSymbolDto>();

        if (meta is not null)
        {
            var topFuncIds = await context.CodeReferences.AsNoTracking()
                .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id && r.TargetSymbolId != null &&
                            (r.ReferenceKind == CodeReferenceKinds.MethodCall || r.ReferenceKind == CodeReferenceKinds.FunctionCall))
                .GroupBy(r => r.TargetSymbolId!)
                .Select(g => new { SymbolId = g.Key, Count = g.Count() })
                .OrderByDescending(x => x.Count)
                .Take(limit)
                .ToListAsync(cancellationToken);

            var topVarRefs = await context.CodeReferences.AsNoTracking()
                .Where(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id && r.TargetSymbolId != null &&
                            (r.ReferenceKind == CodeReferenceKinds.PropertyRead ||
                             r.ReferenceKind == CodeReferenceKinds.PropertyWrite ||
                             r.ReferenceKind == CodeReferenceKinds.PropertyReadWrite))
                .GroupBy(r => r.TargetSymbolId!)
                .Select(g => new
                {
                    SymbolId = g.Key,
                    Total = g.Count(),
                    Reads = g.Count(x => x.ReferenceKind == CodeReferenceKinds.PropertyRead),
                    Writes = g.Count(x => x.ReferenceKind == CodeReferenceKinds.PropertyWrite),
                    ReadWrites = g.Count(x => x.ReferenceKind == CodeReferenceKinds.PropertyReadWrite)
                })
                .OrderByDescending(x => x.Total)
                .Take(limit)
                .ToListAsync(cancellationToken);

            var allTopIds = topFuncIds.Select(x => x.SymbolId).Concat(topVarRefs.Select(x => x.SymbolId)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var symLookup = allTopIds.Count == 0
                ? new Dictionary<string, Domain.Entities.Metadata.CodeSymbol>(StringComparer.OrdinalIgnoreCase)
                : await context.CodeSymbols.AsNoTracking()
                    .Where(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id && allTopIds.Contains(s.StableSymbolId))
                    .ToDictionaryAsync(s => s.StableSymbolId, StringComparer.OrdinalIgnoreCase, cancellationToken);

            foreach (var item in topFuncIds)
            {
                if (!symLookup.TryGetValue(item.SymbolId, out var sym)) continue;
                mostReferencedFunctions.Add(new HotspotSymbolDto(
                    sym.StableSymbolId, sym.Name, sym.QualifiedName, sym.SymbolKind, NormalizePathKey(sym.FilePath),
                    sym.ModuleKey ?? CodeModuleProjection.ModuleKeyFor(sym.FilePath, projectRoot), item.Count, 0, 0, 0));
            }

            foreach (var item in topVarRefs)
            {
                if (!symLookup.TryGetValue(item.SymbolId, out var sym)) continue;
                mostAccessedVariables.Add(new HotspotSymbolDto(
                    sym.StableSymbolId, sym.Name, sym.QualifiedName, sym.SymbolKind, NormalizePathKey(sym.FilePath),
                    sym.ModuleKey ?? CodeModuleProjection.ModuleKeyFor(sym.FilePath, projectRoot), item.Total, item.Reads, item.Writes, item.ReadWrites));
            }
        }

        // Shared resources
        var incomingByTarget = rawEdges
            .GroupBy(e => e.TargetNodeKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(e => e.SourceNodeKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);

        var sharedResources = nodeDtos
            .Where(n => GraphNodeSubtypes.Classify(n.NodeType, n.FilePath) is not (GraphNodeSubtypes.GdScript or GraphNodeSubtypes.CSharp or GraphNodeSubtypes.Project))
            .Select(n =>
            {
                var callers = incomingByTarget.GetValueOrDefault(n.NodeKey) ?? [];
                var callerMods = callers
                    .Select(ck => nodeByKey.TryGetValue(ck, out var cn) ? CodeModuleProjection.ModuleKeyFor(cn.FilePath, projectRoot) : "root")
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList();
                return new SharedResourceSummaryDto(NormalizePathKey(n.FilePath), GraphNodeSubtypes.Classify(n.NodeType, n.FilePath), CodeModuleProjection.ModuleKeyFor(n.FilePath, projectRoot), callers.Count, callerMods);
            })
            .Where(r => r.ReferencingFileCount >= 2)
            .OrderByDescending(r => r.ReferencingFileCount)
            .Take(limit)
            .ToList();

        // Cyclic modules
        var cycleGroups = ComputeCycleGroups(nodeByKey, rawEdges, projectRoot);
        var cyclicModCounts = cycleGroups
            .SelectMany(g => g.Modules)
            .GroupBy(m => m, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                moduleMap.TryGetValue(g.Key, out var mod);
                return new HotspotModuleDto(g.Key, mod?.Label ?? CodeModuleProjection.LabelFor(g.Key), g.Count(), mod?.FileCount ?? 0, true, 0);
            })
            .OrderByDescending(m => m.MetricCount)
            .Take(limit)
            .ToList();

        // Critical finding modules
        var latestReportId = await context.HealthReports.AsNoTracking()
            .Where(h => h.ProjectId == projectId && h.SnapshotId == snap.Id)
            .OrderByDescending(h => h.CreatedAt)
            .Select(h => (Guid?)h.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var criticalModList = new List<HotspotModuleDto>();
        if (latestReportId is not null)
        {
            var critPaths = await context.HealthIssues.AsNoTracking()
                .Where(f => f.ReportId == latestReportId.Value && f.Severity == "critical" && f.FilePath != null)
                .Select(f => f.FilePath!)
                .ToListAsync(cancellationToken);

            criticalModList = critPaths
                .Select(p => CodeModuleProjection.ModuleKeyFor(p, projectRoot))
                .GroupBy(m => m, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    moduleMap.TryGetValue(g.Key, out var mod);
                    return new HotspotModuleDto(g.Key, mod?.Label ?? CodeModuleProjection.LabelFor(g.Key), g.Count(), mod?.FileCount ?? 0, cyclicModCounts.Any(c => c.ModuleKey.Equals(g.Key, StringComparison.OrdinalIgnoreCase)), g.Count());
                })
                .OrderByDescending(m => m.CriticalFindingCount)
                .Take(limit)
                .ToList();
        }

        // Frequently changed files (derived from revision comparison / file hash changes across recent snapshots)
        var frequentlyChanged = new List<HotspotFileDto>();
        var recentMetaRuns = await context.MetadataRuns.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.Status == Domain.Enums.RunStatus.Completed)
            .OrderByDescending(m => m.CreatedAt)
            .Take(10)
            .Select(m => m.Id)
            .ToListAsync(cancellationToken);

        if (recentMetaRuns.Count >= 2)
        {
            var scriptHashes = await context.Scripts.AsNoTracking()
                .Where(s => recentMetaRuns.Contains(s.MetadataRunId))
                .Select(s => new { s.FilePath, s.FileHash })
                .ToListAsync(cancellationToken);

            var churnCounts = scriptHashes
                .GroupBy(s => NormalizePathKey(s.FilePath), StringComparer.OrdinalIgnoreCase)
                .Select(g => new { Path = g.Key, DistinctVersions = g.Select(x => x.FileHash).Where(h => !string.IsNullOrEmpty(h)).Distinct(StringComparer.Ordinal).Count() })
                .Where(x => x.DistinctVersions >= 2)
                .OrderByDescending(x => x.DistinctVersions).ThenBy(x => x.Path, StringComparer.Ordinal)
                .Take(limit)
                .ToList();

            foreach (var c in churnCounts)
            {
                var node = nodeDtos.FirstOrDefault(n => NormalizePathKey(n.FilePath).Equals(c.Path, StringComparison.OrdinalIgnoreCase));
                frequentlyChanged.Add(new HotspotFileDto(
                    node?.NodeKey ?? c.Path, c.Path, GraphNodeSubtypes.Classify("script", c.Path),
                    CodeModuleProjection.ModuleKeyFor(c.Path, projectRoot), c.DistinctVersions,
                    node?.InDegree ?? 0, node?.OutDegree ?? 0, node?.InCycle ?? false));
            }
        }

        // Potentially affected modules after a revision change
        var potentiallyAffected = new List<HotspotModuleDto>();
        string? resolvedBaseSha = null;
        if (!string.IsNullOrWhiteSpace(baseCommitSha))
        {
            var comp = await CompareRevisionsAsync(projectId, baseCommitSha, snap.CommitHash, DateTimeOffset.UtcNow, cancellationToken);
            if (comp is not null)
            {
                resolvedBaseSha = comp.BaseCommitSha;
                var changedFiles = new HashSet<string>(
                    comp.SceneChanges.Select(d => NormalizePathKey(d.ScenePath))
                        .Concat(comp.AddedFiles.Select(NormalizePathKey))
                        .Concat(comp.RemovedFiles.Select(NormalizePathKey)),
                    StringComparer.OrdinalIgnoreCase);
                var impactedModules = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in changedFiles)
                {
                    var mod = CodeModuleProjection.ModuleKeyFor(f, projectRoot);
                    impactedModules[mod] = impactedModules.GetValueOrDefault(mod) + 1;
                }
                foreach (var e in rawEdges)
                {
                    if (nodeByKey.TryGetValue(e.TargetNodeKey, out var tgt) && changedFiles.Contains(NormalizePathKey(tgt.FilePath)) &&
                        nodeByKey.TryGetValue(e.SourceNodeKey, out var src))
                    {
                        var mod = CodeModuleProjection.ModuleKeyFor(src.FilePath, projectRoot);
                        impactedModules[mod] = impactedModules.GetValueOrDefault(mod) + 1;
                    }
                }
                potentiallyAffected = impactedModules
                    .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                    .Take(limit)
                    .Select(kv =>
                    {
                        moduleMap.TryGetValue(kv.Key, out var mod);
                        return new HotspotModuleDto(kv.Key, mod?.Label ?? CodeModuleProjection.LabelFor(kv.Key), kv.Value, mod?.FileCount ?? 0, false, 0);
                    })
                    .ToList();
            }
        }

        return new ArchitectureHotspotsDto(
            snap.CommitHash,
            resolvedBaseSha,
            "These metrics are factual structural observations derived from deterministic analysis and are not automatic proof of poor architecture.",
            highestFanIn,
            highestFanOut,
            mostReferencedFunctions,
            mostAccessedVariables,
            sharedResources,
            cyclicModCounts,
            criticalModList,
            frequentlyChanged,
            potentiallyAffected);
    }

    public async Task<AiContextExportEstimateDto?> EstimateAiContextExportAsync(
        Guid projectId,
        AiContextExportRequest request,
        CancellationToken cancellationToken = default)
    {
        var snap = await ResolveSnapshotAsync(projectId, request.CommitSha, cancellationToken);
        if (snap is null) return null;

        var meta = await ResolveLatestMetadataRunAsync(projectId, snap.CommitHash, cancellationToken);
        var graphSnap = await context.DependencyGraphSnapshots.AsNoTracking()
            .Where(g => g.ProjectId == projectId && g.SnapshotId == snap.Id)
            .OrderByDescending(g => g.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var scope = (request.Scope ?? "full_project").Trim().ToLowerInvariant();
        var format = (request.Format ?? "json").Trim().ToLowerInvariant();
        var preset = (request.Preset ?? "compact").Trim().ToLowerInvariant();

        var totalNodes = graphSnap?.NodeCount ?? 0;
        var totalEdges = graphSnap?.EdgeCount ?? 0;
        var totalSymbols = meta is null ? 0 : await context.CodeSymbols.AsNoTracking().CountAsync(s => s.SnapshotId == snap.Id && s.MetadataRunId == meta.Id, cancellationToken);
        var totalRefs = meta is null ? 0 : await context.CodeReferences.AsNoTracking().CountAsync(r => r.SnapshotId == snap.Id && r.MetadataRunId == meta.Id, cancellationToken);

        int estimatedFiles = totalNodes;
        int estimatedRecords = totalNodes + totalEdges + totalSymbols + totalRefs;

        if (scope == "modules" && request.ModuleKeys is { Count: > 0 } && meta is not null)
        {
            var keys = request.ModuleKeys.ToArray();
            var modRows = await context.CodeModules.AsNoTracking()
                .Where(m => m.SnapshotId == snap.Id && m.MetadataRunId == meta.Id && keys.Contains(m.ModuleKey))
                .ToListAsync(cancellationToken);
            estimatedFiles = Math.Max(1, modRows.Sum(m => m.FileCount));
            estimatedRecords = Math.Max(estimatedFiles, modRows.Sum(m => m.FileCount + m.SymbolCount + m.ReferenceCount));
        }
        else if (scope == "filtered_graph" && request.GraphFilter is not null)
        {
            var probe = await QueryFilteredGraphAsync(projectId, request.GraphFilter with { CommitSha = snap.CommitHash, Page = 1, PageSize = 1 }, cancellationToken);
            if (probe is not null)
            {
                estimatedFiles = probe.TotalMatchingNodes;
                estimatedRecords = probe.TotalMatchingNodes + probe.TotalMatchingFileEdges + probe.TotalMatchingSymbolReferences;
            }
        }
        else if (scope is "file" or "symbol" or "neighborhood" or "change_impact" or "findings")
        {
            var factor = Math.Clamp(request.TraversalDepth, 1, 6);
            estimatedFiles = Math.Min(totalNodes, Math.Max(1, 5 * factor));
            estimatedRecords = Math.Min(Math.Max(estimatedRecords, 10), 120 * factor);
        }

        var bytesPerRecord = preset == "detailed" ? 240L : 140L;
        if (format == "xml") bytesPerRecord = (long)(bytesPerRecord * 1.35);
        else if (format == "markdown") bytesPerRecord = (long)(bytesPerRecord * 0.9);
        else if (format == "zip") bytesPerRecord = (long)(bytesPerRecord * 0.35);

        var estimatedBytes = Math.Max(2048L, estimatedRecords * bytesPerRecord);
        if (request.IncludeSourceExcerpts) estimatedBytes += estimatedFiles * 1200L;
        if (request.IncludeFullSource) estimatedBytes += estimatedFiles * 4500L;

        // Rough ~4 characters/bytes per token heuristic for UTF-8 code/JSON
        var uncompressedBytes = format == "zip" ? estimatedBytes * 3 : estimatedBytes;
        var estimatedTokens = (int)Math.Min(int.MaxValue, Math.Max(100, uncompressedBytes / 4));

        var recommendsZip = estimatedBytes > 2L * 1024 * 1024 || estimatedRecords > 2000;
        var warnings = new List<string>();
        if (recommendsZip && format != "zip")
            warnings.Add("Large dataset detected — consider selecting the Structured ZIP Context Pack format for selective AI inspection.");
        if (request.IncludeFullSource || request.IncludeSourceExcerpts)
            warnings.Add("Exported source content is scanned and best-effort redacted for secrets, but automated redaction cannot guarantee every secret is detected. Review before uploading to an external AI service.");

        return new AiContextExportEstimateDto(
            snap.CommitHash,
            scope,
            format,
            estimatedRecords,
            estimatedFiles,
            estimatedBytes,
            estimatedTokens,
            IsEstimate: true,
            RecommendsZipPack: recommendsZip,
            Warnings: warnings);
    }

    // --- Helpers ---

    private static string NormalizePathKey(string? raw)
        => (raw ?? string.Empty).Trim().Replace('\\', '/').TrimStart('/');

    private static HashSet<string> NormalizeSet(IEnumerable<string>? values)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (values is null) return set;
        foreach (var v in values)
        {
            if (!string.IsNullOrWhiteSpace(v))
                set.Add(v.Trim());
        }
        return set;
    }

    private sealed class SymbolEdgeAccumulator(
        IndexedNodeInfo source,
        IndexedNodeInfo target,
        string relationKind,
        string initialStatus,
        string? samplePath,
        int? sampleLine)
    {
        public int Total { get; private set; }
        public int MethodCalls { get; private set; }
        public int FunctionCalls { get; private set; }
        public int PropertyReads { get; private set; }
        public int PropertyWrites { get; private set; }
        public int PropertyReadWrites { get; private set; }
        public int Signals { get; private set; }
        private string _status = initialStatus;

        public void Add(string kind, string status)
        {
            Total++;
            if (status == CodeResolutionStatuses.Resolved) _status = CodeResolutionStatuses.Resolved;
            switch (kind)
            {
                case CodeReferenceKinds.MethodCall: MethodCalls++; break;
                case CodeReferenceKinds.FunctionCall: FunctionCalls++; break;
                case CodeReferenceKinds.PropertyRead: PropertyReads++; break;
                case CodeReferenceKinds.PropertyWrite: PropertyWrites++; break;
                case CodeReferenceKinds.PropertyReadWrite: PropertyReadWrites++; break;
                case CodeReferenceKinds.SignalEmit:
                case CodeReferenceKinds.SignalConnect:
                case CodeReferenceKinds.SignalDisconnect:
                case CodeReferenceKinds.CallbackReference:
                    Signals++;
                    break;
            }
        }

        public FilteredGraphEdgeDto ToDto() => new(
            source.NodeKey,
            target.NodeKey,
            "symbol",
            relationKind,
            FileEdgeCount: 0,
            SymbolReferenceCount: Total,
            MethodCallCount: MethodCalls,
            FunctionCallCount: FunctionCalls,
            PropertyReadCount: PropertyReads,
            PropertyWriteCount: PropertyWrites,
            PropertyReadWriteCount: PropertyReadWrites,
            SignalCount: Signals,
            ResolutionStatus: _status,
            SampleSourceFilePath: samplePath,
            SampleStartLine: sampleLine,
            IsMissingTarget: target.IsMissing,
            InCycle: source.InCycle && target.InCycle,
            IsCrossModule: !string.Equals(source.ModuleKey, target.ModuleKey, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class MatrixCellAccumulator(string sourceModuleKey, string targetModuleKey)
    {
        public string SourceModuleKey { get; } = sourceModuleKey;
        public string TargetModuleKey { get; } = targetModuleKey;
        public int FileDependencyCount { get; set; }
        public int TotalSymbolReferences { get; private set; }
        public int MethodCallCount { get; private set; }
        public int FunctionCallCount { get; private set; }
        public int PropertyReadCount { get; private set; }
        public int PropertyWriteCount { get; private set; }
        public int PropertyReadWriteCount { get; private set; }
        public int SignalCount { get; private set; }

        public void AddSymbolReference(string kind)
        {
            // Compound read/write counts ONCE in TotalSymbolReferences — never double-counted!
            TotalSymbolReferences++;
            switch (kind)
            {
                case CodeReferenceKinds.MethodCall: MethodCallCount++; break;
                case CodeReferenceKinds.FunctionCall: FunctionCallCount++; break;
                case CodeReferenceKinds.PropertyRead: PropertyReadCount++; break;
                case CodeReferenceKinds.PropertyWrite: PropertyWriteCount++; break;
                case CodeReferenceKinds.PropertyReadWrite: PropertyReadWriteCount++; break;
                case CodeReferenceKinds.SignalEmit:
                case CodeReferenceKinds.SignalConnect:
                case CodeReferenceKinds.SignalDisconnect:
                case CodeReferenceKinds.CallbackReference:
                    SignalCount++;
                    break;
            }
        }
    }

    private static (string Status, string? Reason, int VisitedCount, IReadOnlyList<DependencyPathDto> Paths) RunBoundedBfsPaths(
        Dictionary<string, List<DependencyPathEdgeDto>> adj,
        string sourceKey,
        string targetKey,
        int maxDepth,
        int maxPaths,
        int traversalBudget)
    {
        if (string.Equals(sourceKey, targetKey, StringComparison.OrdinalIgnoreCase))
            return ("found", null, 1, [new DependencyPathDto(0, [])]);

        var results = new List<DependencyPathDto>();
        var queue = new Queue<(string Node, List<DependencyPathEdgeDto> Path, HashSet<string> InPath)>();
        var initialSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sourceKey };
        queue.Enqueue((sourceKey, [], initialSet));

        var expanded = 0;
        var hitBudget = false;
        var hitDepthLimitWithRemainingFrontier = false;
        int? shortestFoundDepth = null;
        var bestDepthSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [sourceKey] = 0 };

        while (queue.Count > 0 && results.Count < maxPaths)
        {
            if (expanded >= traversalBudget)
            {
                hitBudget = true;
                break;
            }

            var (curr, path, inPath) = queue.Dequeue();
            expanded++;

            if (shortestFoundDepth.HasValue && path.Count > shortestFoundDepth.Value + 1)
                break;

            if (!adj.TryGetValue(curr, out var edges) || edges.Count == 0)
                continue;

            if (path.Count >= maxDepth)
            {
                hitDepthLimitWithRemainingFrontier = true;
                continue;
            }

            foreach (var edge in edges)
            {
                if (inPath.Contains(edge.TargetKey)) continue; // Cycle-safe!

                var nextPath = new List<DependencyPathEdgeDto>(path.Count + 1);
                nextPath.AddRange(path);
                nextPath.Add(edge);

                if (string.Equals(edge.TargetKey, targetKey, StringComparison.OrdinalIgnoreCase))
                {
                    shortestFoundDepth ??= nextPath.Count;
                    results.Add(new DependencyPathDto(nextPath.Count, nextPath));
                    if (results.Count >= maxPaths) break;
                    continue;
                }

                // Prune paths significantly deeper than shortest known arrival to avoid combinatorial blowup
                if (bestDepthSeen.TryGetValue(edge.TargetKey, out var seenDepth) && nextPath.Count > seenDepth + 1)
                    continue;
                if (!bestDepthSeen.ContainsKey(edge.TargetKey))
                    bestDepthSeen[edge.TargetKey] = nextPath.Count;

                var nextSet = new HashSet<string>(inPath, StringComparer.OrdinalIgnoreCase) { edge.TargetKey };
                queue.Enqueue((edge.TargetKey, nextPath, nextSet));
            }
        }

        if (results.Count > 0)
            return ("found", null, expanded, results);

        if (hitBudget)
            return ("search_incomplete", $"Traversal stopped after reaching the node expansion budget ({traversalBudget}). Narrow the filter or increase depth to verify further paths.", expanded, []);

        if (hitDepthLimitWithRemainingFrontier)
            return ("search_incomplete", $"No path was found within maxDepth={maxDepth}, but deeper edges remain unexplored.", expanded, []);

        return ("not_found", "No directed dependency path exists between the selected components in the indexed graph.", expanded, []);
    }

    private static List<CircularDependencyGroupDto> ComputeCycleGroups(
        Dictionary<string, GraphNodeItemDto> nodeMap,
        IReadOnlyList<Domain.Entities.Analysis.DependencyGraphEdge> edges,
        string projectRoot)
    {
        var adj = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in edges)
        {
            if (!adj.TryGetValue(e.SourceNodeKey, out var list)) adj[e.SourceNodeKey] = list = [];
            list.Add(e.TargetNodeKey);
        }

        var index = 0;
        var indices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lowlink = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var onStack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        var sccs = new List<List<string>>();

        void StrongConnect(string v)
        {
            indices[v] = index;
            lowlink[v] = index;
            index++;
            stack.Push(v);
            onStack.Add(v);

            if (adj.TryGetValue(v, out var neighbors))
            {
                foreach (var w in neighbors)
                {
                    if (!indices.ContainsKey(w))
                    {
                        StrongConnect(w);
                        lowlink[v] = Math.Min(lowlink[v], lowlink[w]);
                    }
                    else if (onStack.Contains(w))
                    {
                        lowlink[v] = Math.Min(lowlink[v], indices[w]);
                    }
                }
            }

            if (lowlink[v] == indices[v])
            {
                var component = new List<string>();
                string w;
                do
                {
                    w = stack.Pop();
                    onStack.Remove(w);
                    component.Add(w);
                } while (!w.Equals(v, StringComparison.OrdinalIgnoreCase));

                if (component.Count > 1)
                {
                    component.Sort(StringComparer.OrdinalIgnoreCase);
                    sccs.Add(component);
                }
            }
        }

        foreach (var key in nodeMap.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (!indices.ContainsKey(key))
                StrongConnect(key);
        }

        return sccs
            .OrderByDescending(c => c.Count)
            .Take(25)
            .Select((comp, idx) =>
            {
                var files = comp.Select(k => nodeMap.TryGetValue(k, out var n) ? NormalizePathKey(n.FilePath) : k).ToList();
                var mods = files.Select(f => CodeModuleProjection.ModuleKeyFor(f, projectRoot)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(m => m, StringComparer.Ordinal).ToList();
                return new CircularDependencyGroupDto(idx + 1, comp, files, mods);
            })
            .ToList();
    }

    private static HashSet<string> FindCyclicModules(IReadOnlyList<(string Src, string Tgt)> edges)
    {
        var adj = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var nodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (s, t) in edges)
        {
            nodes.Add(s);
            nodes.Add(t);
            if (!adj.TryGetValue(s, out var list)) adj[s] = list = [];
            list.Add(t);
        }

        var idx = 0;
        var indices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var low = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var onStack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        var cyclic = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(string v)
        {
            indices[v] = low[v] = idx++;
            stack.Push(v);
            onStack.Add(v);
            if (adj.TryGetValue(v, out var list))
            {
                foreach (var w in list)
                {
                    if (!indices.ContainsKey(w))
                    {
                        Visit(w);
                        low[v] = Math.Min(low[v], low[w]);
                    }
                    else if (onStack.Contains(w))
                    {
                        low[v] = Math.Min(low[v], indices[w]);
                    }
                }
            }
            if (low[v] == indices[v])
            {
                var comp = new List<string>();
                string w;
                do { w = stack.Pop(); onStack.Remove(w); comp.Add(w); } while (!w.Equals(v, StringComparison.OrdinalIgnoreCase));
                if (comp.Count > 1)
                {
                    foreach (var item in comp) cyclic.Add(item);
                }
            }
        }

        foreach (var n in nodes)
            if (!indices.ContainsKey(n)) Visit(n);

        return cyclic;
    }
}
