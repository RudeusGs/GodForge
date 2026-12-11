using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Domain.Entities.Metadata;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Analysis.Gdscript;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories;

/// <summary>
/// The code intelligence queries of the project intelligence store.
/// </summary>
/// <remarks>
/// <para>
/// Every query is bound to a single immutable revision: the metadata run of
/// the requested snapshot. The graph, the source and the symbols therefore
/// always describe the same commit, and a stale revision can never leak into
/// a newer analysis.
/// </para>
/// <para>
/// All queries are paginated or explicitly bounded. The frontend never
/// receives the complete symbol graph of a project in one response.
/// </para>
/// </remarks>
public sealed partial class ProjectIntelligenceStore
{
    /// <summary>
    /// The maximum number of modules returned by the architecture overview.
    /// </summary>
    private const int MaxArchitectureModules = 400;

    /// <summary>
    /// The maximum number of module edges returned by the architecture overview.
    /// </summary>
    private const int MaxArchitectureEdges = 1200;

    /// <summary>
    /// The maximum number of evidence references returned for one relationship.
    /// </summary>
    private const int MaxRelationshipEvidence = 200;

    /// <summary>
    /// The maximum number of call hierarchy nodes per direction.
    /// </summary>
    private const int MaxCallHierarchyNodes = 150;

    /// <summary>
    /// The maximum depth of a call hierarchy traversal.
    /// </summary>
    private const int MaxCallHierarchyDepth = 4;

    /// <summary>
    /// Loads the architecture overview of a revision.
    /// </summary>
    public async Task<ArchitectureOverviewDto?> GetArchitectureOverviewAsync(
        Guid projectId,
        string? commitSha,
        CancellationToken cancellationToken = default)
    {
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return null;

        var snap = await context.RepositorySnapshots.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == meta.SnapshotId, cancellationToken);
        if (snap is null) return null;

        var modules = await context.CodeModules.AsNoTracking()
            .Where(m => m.SnapshotId == meta.SnapshotId && m.MetadataRunId == meta.Id)
            .OrderBy(m => m.ModuleKey)
            .Take(MaxArchitectureModules)
            .ToListAsync(cancellationToken);

        var edges = await context.CodeModuleEdges.AsNoTracking()
            .Where(e => e.SnapshotId == meta.SnapshotId && e.MetadataRunId == meta.Id)
            .OrderBy(e => e.SourceModuleKey).ThenBy(e => e.TargetModuleKey).ThenBy(e => e.RelationKind)
            .Take(MaxArchitectureEdges)
            .ToListAsync(cancellationToken);

        var symbolCount = await context.CodeSymbols.AsNoTracking()
            .Where(s => s.SnapshotId == meta.SnapshotId && s.MetadataRunId == meta.Id).CountAsync(cancellationToken);
        var referenceCount = await context.CodeReferences.AsNoTracking()
            .Where(r => r.SnapshotId == meta.SnapshotId && r.MetadataRunId == meta.Id).CountAsync(cancellationToken);
        var unresolvedCount = await context.CodeReferences.AsNoTracking()
            .Where(r => r.SnapshotId == meta.SnapshotId && r.MetadataRunId == meta.Id &&
                (r.ResolutionStatus == CodeResolutionStatuses.Unresolved ||
                 r.ResolutionStatus == CodeResolutionStatuses.Dynamic ||
                 r.ResolutionStatus == CodeResolutionStatuses.MultipleCandidates))
            .CountAsync(cancellationToken);

        var project = await context.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);
        var mainScene = await context.Dependencies.AsNoTracking()
            .Where(d => d.MetadataRunId == meta.Id && d.Relation == "main_scene")
            .Select(d => d.TargetPath)
            .FirstOrDefaultAsync(cancellationToken);

        var parserVersion = await context.CodeSymbols.AsNoTracking()
            .Where(s => s.SnapshotId == meta.SnapshotId && s.MetadataRunId == meta.Id)
            .Select(s => s.ParserVersion)
            .FirstOrDefaultAsync(cancellationToken);
        var resolverVersion = await context.CodeReferences.AsNoTracking()
            .Where(r => r.SnapshotId == meta.SnapshotId && r.MetadataRunId == meta.Id)
            .Select(r => r.ResolverVersion)
            .FirstOrDefaultAsync(cancellationToken);

        var autoloads = await context.CodeSymbols.AsNoTracking()
            .Where(s => s.SnapshotId == meta.SnapshotId && s.MetadataRunId == meta.Id && s.SymbolKind == CodeSymbolKinds.Autoload)
            .OrderBy(s => s.Name)
            .Select(s => s.Name)
            .ToListAsync(cancellationToken);

        return new ArchitectureOverviewDto(
            snap.CommitHash,
            modules.Select(m => m.ProjectRootPath).FirstOrDefault(p => !string.IsNullOrEmpty(p)),
            project?.Name,
            mainScene,
            autoloads,
            parserVersion ?? GodotParserEngine.CurrentParserVersion,
            resolverVersion ?? "1.0.0",
            modules.Select(ToModuleDto).ToList(),
            edges.Select(e => new CodeModuleEdgeDto(
                e.SourceModuleKey, e.TargetModuleKey, e.RelationKind, e.ReferenceCount, e.FileEdgeCount)).ToList(),
            symbolCount,
            referenceCount,
            unresolvedCount);
    }

    /// <summary>
    /// Searches the symbol table of a revision.
    /// </summary>
    /// <remarks>
    /// The search is executed in the database with a prefix and a contains
    /// predicate, so a large project never loads its whole symbol table into
    /// memory. Only declarations of the requested revision are considered.
    /// </remarks>
    public async Task<PagedResult<CodeSymbolDto>> SearchSymbolsAsync(
        Guid projectId,
        string? commitSha,
        string? query,
        string? symbolKind,
        string? moduleKey,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return new PagedResult<CodeSymbolDto>([], page, pageSize, 0);

        var symbolQuery = context.CodeSymbols.AsNoTracking().Where(s => s.MetadataRunId == meta.Id);

        if (!string.IsNullOrWhiteSpace(symbolKind))
        {
            var kinds = symbolKind.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            symbolQuery = symbolQuery.Where(s => kinds.Contains(s.SymbolKind));
        }

        if (!string.IsNullOrWhiteSpace(moduleKey))
        {
            var module = moduleKey.Trim();
            symbolQuery = symbolQuery.Where(s => s.ModuleKey == module);
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            symbolQuery = symbolQuery.Where(s =>
                s.Name.StartsWith(term) ||
                s.QualifiedName.Contains(term) ||
                s.Name.Contains(term));
        }

        var total = await symbolQuery.CountAsync(cancellationToken);
        var items = await symbolQuery
            .OrderBy(s => s.Name).ThenBy(s => s.FilePath)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<CodeSymbolDto>(items.Select(ToSymbolDto).ToList(), page, pageSize, total);
    }

    /// <summary>
    /// Resolves the declaration(s) of a symbol.
    /// </summary>
    /// <remarks>
    /// This is the "go to definition" query. It uses the stable symbol
    /// identity, so a symbol is never resolved by its bare name. When the
    /// identity is unknown but a qualified name is given, the candidates are
    /// returned so the caller can present a candidate selector instead of
    /// silently picking one.
    /// </remarks>
    public async Task<SymbolDefinitionDto?> GetSymbolDefinitionAsync(
        Guid projectId,
        string? commitSha,
        string? symbolId,
        string? qualifiedName,
        CancellationToken cancellationToken = default)
    {
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return null;

        List<CodeSymbol> candidates;
        if (!string.IsNullOrWhiteSpace(symbolId))
        {
            candidates = await context.CodeSymbols.AsNoTracking()
                .Where(s => s.MetadataRunId == meta.Id && s.StableSymbolId == symbolId)
                .ToListAsync(cancellationToken);
        }
        else if (!string.IsNullOrWhiteSpace(qualifiedName))
        {
            var name = qualifiedName.Trim();
            candidates = await context.CodeSymbols.AsNoTracking()
                .Where(s => s.MetadataRunId == meta.Id && (s.QualifiedName == name || s.Name == name))
                .OrderBy(s => s.QualifiedName).ThenBy(s => s.FilePath)
                .ToListAsync(cancellationToken);
        }
        else
        {
            return null;
        }

        if (candidates.Count == 0) return null;

        var primary = candidates[0];
        return new SymbolDefinitionDto(ToSymbolDto(primary), candidates.Select(ToSymbolDto).ToList());
    }

    /// <summary>
    /// Finds all indexed references to a symbol within the authorized revision.
    /// </summary>
    public async Task<SymbolReferencesDto?> GetSymbolReferencesAsync(
        Guid projectId,
        string? commitSha,
        string symbolId,
        string? referenceKind,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return null;

        var symbol = await context.CodeSymbols.AsNoTracking()
            .FirstOrDefaultAsync(s => s.MetadataRunId == meta.Id && s.StableSymbolId == symbolId, cancellationToken);
        if (symbol is null) return null;

        var query = context.CodeReferences.AsNoTracking()
            .Where(r => r.MetadataRunId == meta.Id && r.TargetSymbolId == symbolId);

        if (!string.IsNullOrWhiteSpace(referenceKind))
        {
            var kinds = referenceKind.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            query = query.Where(r => kinds.Contains(r.ReferenceKind));
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(r => r.SourceFilePath).ThenBy(r => r.RangeStartLine).ThenBy(r => r.RangeStartColumn)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);

        return new SymbolReferencesDto(
            symbol.StableSymbolId,
            symbol.Name,
            symbol.QualifiedName,
            symbol.SymbolKind,
            symbol.FilePath,
            ToRange(symbol.IdentifierStartLine, symbol.IdentifierStartColumn, symbol.IdentifierEndLine, symbol.IdentifierEndColumn),
            items.Select(ToReferenceDto).ToList(),
            total > pageSize * page,
            total);
    }

    /// <summary>
    /// Loads the evidence of the relationship between two files.
    /// </summary>
    /// <remarks>
    /// Every reference that connects the two files is returned together with
    /// the symbols that establish it, so the inspector can show the exact code
    /// behind the edge rather than only the edge itself.
    /// </remarks>
    public async Task<RelationshipEvidenceDto?> GetRelationshipEvidenceAsync(
        Guid projectId,
        string? commitSha,
        string sourceFilePath,
        string targetFilePath,
        CancellationToken cancellationToken = default, string? kind = null, bool resolvedOnly = false, int page = 1)
    {
        page = Math.Clamp(page, 1, int.MaxValue / MaxRelationshipEvidence);
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return null;

        var source = sourceFilePath.Trim();
        var target = targetFilePath.Trim();

        var query = context.CodeReferences.AsNoTracking().Where(r => r.MetadataRunId == meta.Id && r.SnapshotId == meta.SnapshotId &&
            r.SourceFilePath == source && r.TargetFilePath == target);
        if (!string.IsNullOrWhiteSpace(kind)) query = query.Where(r => r.ReferenceKind == kind);
        if (resolvedOnly) query = query.Where(r => r.ResolutionStatus == CodeResolutionStatuses.Resolved);
        var total = await query.CountAsync(cancellationToken);
        var types = await query.Select(r => r.ReferenceKind).Distinct().Take(2).ToListAsync(cancellationToken);
        var statuses = await query.Select(r => r.ResolutionStatus).Distinct().Take(2).ToListAsync(cancellationToken);
        var all = await query.OrderBy(r => r.RangeStartLine).ThenBy(r => r.RangeStartColumn).ThenBy(r => r.ReferenceId)
            .Skip((page - 1) * MaxRelationshipEvidence).Take(MaxRelationshipEvidence).ToListAsync(cancellationToken);
        if (all.Count == 0) return null;

        var symbolIds = all
            .SelectMany(r => new[] { r.SourceSymbolId, r.TargetSymbolId })
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var symbols = await context.CodeSymbols.AsNoTracking()
            .Where(s => s.MetadataRunId == meta.Id && s.SnapshotId == meta.SnapshotId && symbolIds.Contains(s.StableSymbolId))
            .ToListAsync(cancellationToken);

        var sourceSymbols = symbols.Where(s => s.FilePath == source).ToList();
        var targetSymbols = symbols.Where(s => s.FilePath == target).ToList();

        var resolutionStatus = statuses.Count == 1 ? statuses[0] : "mixed";

        return new RelationshipEvidenceDto(
            source,
            target,
            types.Count == 1 ? types[0] : "mixed",
            total,
            resolutionStatus,
            all.Select(ToReferenceDto).ToList(),
            sourceSymbols.Select(ToSymbolDto).ToList(),
            targetSymbols.Select(ToSymbolDto).ToList(), page, MaxRelationshipEvidence, kind, resolvedOnly);
    }

    /// <summary>
    /// Loads the underlying file relationships of an aggregated module edge.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A module edge is a projection of real file-level relationships. This
    /// query makes the projection reversible: the aggregated edge is drilled
    /// down to the file pairs it summarizes, and each file pair can then be
    /// drilled down to the exact code reference through
    /// <see cref="GetRelationshipEvidenceQuery"/>.
    /// </para>
    /// <para>
    /// The result is bounded. When the underlying file relationships exceed
    /// the budget, the payload is marked as truncated so the caller can state
    /// the truncation instead of silently hiding relationships.
    /// </para>
    /// </remarks>
    public async Task<ModuleRelationshipEvidenceDto?> GetModuleRelationshipEvidenceAsync(
        Guid projectId,
        string? commitSha,
        string sourceModuleKey,
        string targetModuleKey,
        CancellationToken cancellationToken = default, int page = 1)
    {
        const int pageSize = 100;
        page = Math.Clamp(page, 1, int.MaxValue / pageSize);
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return null;
        var source = sourceModuleKey.Trim();
        var target = targetModuleKey.Trim();
        var targetModule = await context.CodeModules.AsNoTracking()
            .FirstOrDefaultAsync(m => m.MetadataRunId == meta.Id && m.ModuleKey == target, cancellationToken);
        if (targetModule is null || source == target || !await context.CodeModules.AsNoTracking().AnyAsync(m => m.MetadataRunId == meta.Id && m.ModuleKey == source, cancellationToken)) return null;
        var query = context.CodeReferences.AsNoTracking().Where(r => r.MetadataRunId == meta.Id &&
            r.SnapshotId == meta.SnapshotId && r.TargetFilePath != null && r.ModuleKey == source &&
            r.ResolutionStatus == CodeResolutionStatuses.Resolved);
        // Filter by the same canonical module membership used by the analyzer, BEFORE aggregation or paging.
        var targetPaths = new List<string>();
        await foreach (var path in query.Select(r => r.TargetFilePath!).Distinct().AsAsyncEnumerable().WithCancellation(cancellationToken))
            if (CodeModuleProjection.ModuleKeyFor(path, targetModule.ProjectRootPath) == target) targetPaths.Add(path);
        if (targetPaths.Count == 0) return null;
        query = query.Where(r => targetPaths.Contains(r.TargetFilePath!));
        var grouped = query.GroupBy(r => new { r.SourceFilePath, r.TargetFilePath, r.ReferenceKind })
            .Select(g => new { g.Key.SourceFilePath, g.Key.TargetFilePath, g.Key.ReferenceKind, Count = g.Count() });
        var countsByKind = await query.GroupBy(r => r.ReferenceKind)
            .Select(g => new { Kind = g.Key, Count = g.Count() })
            .OrderBy(g => g.Kind).ToListAsync(cancellationToken);
        var kindCounts = new List<RelationshipKindCountDto>();
        foreach (var count in countsByKind)
        {
            var pairs = await query.Where(r => r.ReferenceKind == count.Kind)
                .Select(r => new { r.SourceFilePath, r.TargetFilePath }).Distinct().CountAsync(cancellationToken);
            kindCounts.Add(new RelationshipKindCountDto(count.Kind, count.Count, pairs));
        }
        if (kindCounts.Count == 0) return null;
        var pairCount = await query.Select(r => new { r.SourceFilePath, r.TargetFilePath }).Distinct().CountAsync(cancellationToken);
        var groupCount = kindCounts.Sum(k => k.FileRelationshipCount);
        var total = kindCounts.Sum(k => k.ReferenceCount);
        var rows = await grouped.OrderByDescending(g => g.Count).ThenBy(g => g.SourceFilePath).ThenBy(g => g.TargetFilePath).ThenBy(g => g.ReferenceKind)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new ModuleRelationshipEvidenceDto(source, target, kindCounts.Count == 1 ? kindCounts[0].RelationKind : "mixed",
            total, groupCount, (long)page * pageSize < groupCount,
            rows.Select(g => new ModuleFileRelationshipDto(g.SourceFilePath, g.TargetFilePath!, g.ReferenceKind, g.Count, CodeResolutionStatuses.Resolved)).ToList(),
            kindCounts, pairCount, page, pageSize);
    }

    /// <summary>
    /// Builds the bounded call hierarchy of a function.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The traversal is bounded in depth and in node count, and it visits every
    /// node at most once, so a recursive call cannot produce an infinite
    /// traversal.
    /// </para>
    /// <para>
    /// The result is a <em>static</em> call graph. It never implies that an
    /// outgoing call always executes or that the layout reflects an execution
    /// order.
    /// </para>
    /// </remarks>
    public async Task<CallHierarchyDto?> GetCallHierarchyAsync(
        Guid projectId,
        string? commitSha,
        string symbolId,
        int depth,
        CancellationToken cancellationToken = default)
    {
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return null;

        var root = await context.CodeSymbols.AsNoTracking()
            .FirstOrDefaultAsync(s => s.MetadataRunId == meta.Id && s.StableSymbolId == symbolId, cancellationToken);
        if (root is null) return null;

        var effectiveDepth = Math.Clamp(depth <= 0 ? 1 : depth, 1, MaxCallHierarchyDepth);

        var callers = await TraverseCallsAsync(meta.Id, meta.SnapshotId, root.StableSymbolId, effectiveDepth, true, cancellationToken);
        var callees = await TraverseCallsAsync(meta.Id, meta.SnapshotId, root.StableSymbolId, effectiveDepth, false, cancellationToken);
        return new CallHierarchyDto(root.StableSymbolId, root.Name, root.QualifiedName, root.FilePath,
            effectiveDepth, callers.Truncated || callees.Truncated, callers.Nodes, callees.Nodes);
    }

    /// <summary>
    /// Loads the signal relationships of a revision.
    /// </summary>
    public async Task<PagedResult<SignalRelationshipDto>> GetSignalRelationshipsAsync(
        Guid projectId, string? commitSha, string? signalName, CancellationToken cancellationToken = default, int page = 1)
    {
        const int pageSize = 10, evidenceLimit = 100;
        page = Math.Clamp(page, 1, int.MaxValue / pageSize);
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return new PagedResult<SignalRelationshipDto>([], page, pageSize, 0);
        var query = context.CodeSymbols.AsNoTracking().Where(s => s.MetadataRunId == meta.Id && s.SnapshotId == meta.SnapshotId && s.SymbolKind == CodeSymbolKinds.Signal);
        if (!string.IsNullOrWhiteSpace(signalName))
        {
            var term = signalName.Trim().ToLowerInvariant();
            query = query.Where(s => s.Name.ToLower().Contains(term) || s.FilePath.ToLower().Contains(term));
        }
        var total = await query.CountAsync(cancellationToken);
        var signals = await query.OrderBy(s => s.Name).ThenBy(s => s.FilePath).ThenBy(s => s.StableSymbolId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var references = context.CodeReferences.AsNoTracking().Where(r => r.MetadataRunId == meta.Id && r.SnapshotId == meta.SnapshotId);
        var allConnections = references.Where(r => r.ReferenceKind == CodeReferenceKinds.SignalConnect);
        var results = new List<SignalRelationshipDto>();
        foreach (var signal in signals)
        {
            var emissions = references.Where(r => r.TargetSymbolId == signal.StableSymbolId && r.ReferenceKind == CodeReferenceKinds.SignalEmit);
            var connections = allConnections.Where(r => r.TargetSymbolId == signal.StableSymbolId);
            var emissionCount = await emissions.CountAsync(cancellationToken);
            var connectionCount = await connections.CountAsync(cancellationToken);
            var sigEmissions = await emissions.OrderBy(r => r.SourceFilePath).ThenBy(r => r.RangeStartLine).ThenBy(r => r.RangeStartColumn).ThenBy(r => r.ReferenceId).Take(evidenceLimit).ToListAsync(cancellationToken);
            var sigConnections = await connections.OrderBy(r => r.SourceFilePath).ThenBy(r => r.RangeStartLine).ThenBy(r => r.RangeStartColumn).ThenBy(r => r.ReferenceId).Take(evidenceLimit).ToListAsync(cancellationToken);
            var connectionIds = sigConnections.Select(r => r.ReferenceId).ToArray();
            // Keep the existing conservative same-line association, but only query relevant connections/callbacks.
            var sigCallbacks = await references.Where(c => c.ReferenceKind == CodeReferenceKinds.CallbackReference &&
                allConnections.Any(sc => connectionIds.Contains(sc.ReferenceId) && sc.SourceFilePath == c.SourceFilePath && sc.RangeStartLine == c.RangeStartLine &&
                    allConnections.Count(other => other.SourceFilePath == sc.SourceFilePath && other.RangeStartLine == sc.RangeStartLine) == 1))
                .OrderBy(c => c.SourceFilePath).ThenBy(c => c.RangeStartLine).ThenBy(c => c.RangeStartColumn).ThenBy(c => c.ReferenceId)
                .Take(evidenceLimit + 1).ToListAsync(cancellationToken);
            var truncated = emissionCount > evidenceLimit || connectionCount > evidenceLimit || sigCallbacks.Count > evidenceLimit;
            sigCallbacks = sigCallbacks.Take(evidenceLimit).ToList();
            results.Add(new SignalRelationshipDto(signal.Name, signal.FilePath, signal.StableSymbolId, signal.Signature,
                sigEmissions.Select(ToReferenceDto).ToList(), sigConnections.Select(ToReferenceDto).ToList(), sigCallbacks.Select(ToReferenceDto).ToList(),
                sigCallbacks.Where(c => c.TargetFilePath is not null).Select(c => c.TargetFilePath!).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                emissionCount, connectionCount, truncated));
        }
        return new PagedResult<SignalRelationshipDto>(results, page, pageSize, total);
    }

    /// <summary>
    /// Loads the usages of a variable or property.
    /// </summary>
    /// <remarks>
    /// The declaration identity comes from the stable symbol id, so a local
    /// variable that shadows a member variable is never merged with it.
    /// </remarks>
    public async Task<VariableUsageDto?> GetVariableUsageAsync(
        Guid projectId, string? commitSha, string symbolId, CancellationToken cancellationToken = default, int page = 1)
    {
        const int pageSize = 100;
        page = Math.Clamp(page, 1, int.MaxValue / pageSize);
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return null;
        var symbol = await context.CodeSymbols.AsNoTracking().FirstOrDefaultAsync(s => s.MetadataRunId == meta.Id && s.StableSymbolId == symbolId, cancellationToken);
        if (symbol is null) return null;
        var query = context.CodeReferences.AsNoTracking().Where(r => r.MetadataRunId == meta.Id && r.SnapshotId == meta.SnapshotId && r.TargetSymbolId == symbolId &&
            (r.ReferenceKind == CodeReferenceKinds.PropertyRead || r.ReferenceKind == CodeReferenceKinds.PropertyWrite || r.ReferenceKind == CodeReferenceKinds.PropertyReadWrite));
        var counts = await query.GroupBy(r => r.ReferenceKind).Select(g => new { Kind = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Kind, g => g.Count, cancellationToken);
        var references = await query.OrderBy(r => r.SourceFilePath).ThenBy(r => r.RangeStartLine).ThenBy(r => r.RangeStartColumn).ThenBy(r => r.ReferenceId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new VariableUsageDto(symbol.StableSymbolId, symbol.Name, symbol.QualifiedName, symbol.SymbolKind, symbol.DeclaredType, symbol.FilePath,
            ToRange(symbol.IdentifierStartLine, symbol.IdentifierStartColumn, symbol.IdentifierEndLine, symbol.IdentifierEndColumn),
            references.Where(r => r.ReferenceKind == CodeReferenceKinds.PropertyRead).Select(ToReferenceDto).ToList(),
            references.Where(r => r.ReferenceKind == CodeReferenceKinds.PropertyWrite).Select(ToReferenceDto).ToList(),
            references.Where(r => r.ReferenceKind == CodeReferenceKinds.PropertyReadWrite).Select(ToReferenceDto).ToList(),
            references.Where(r => r.SourceFilePath != symbol.FilePath).Select(r => r.SourceFilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            counts.GetValueOrDefault(CodeReferenceKinds.PropertyRead), counts.GetValueOrDefault(CodeReferenceKinds.PropertyWrite),
            counts.GetValueOrDefault(CodeReferenceKinds.PropertyReadWrite), counts.Values.Sum(), page, pageSize);
    }

    /// <summary>
    /// Traverses the call graph in one direction, bounded in depth and size.
    /// </summary>
    private async Task<(List<CallHierarchyNodeDto> Nodes, bool Truncated)> TraverseCallsAsync(
        Guid metadataRunId, Guid snapshotId, string rootSymbolId, int depth, bool incoming, CancellationToken ct)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { rootSymbolId };
        var frontier = new[] { rootSymbolId };
        var result = new List<CallHierarchyNodeDto>();
        var truncated = false;
        for (var distance = 1; distance <= depth && frontier.Length > 0; distance++)
        {
            var seen = visited.ToArray();
            var query = context.CodeReferences.AsNoTracking().Where(r => r.MetadataRunId == metadataRunId && r.SnapshotId == snapshotId &&
                r.SourceSymbolId != null && r.TargetSymbolId != null &&
                (r.ResolutionStatus == CodeResolutionStatuses.Resolved || r.ResolutionStatus == CodeResolutionStatuses.Inferred) &&
                (r.ReferenceKind == CodeReferenceKinds.MethodCall || r.ReferenceKind == CodeReferenceKinds.FunctionCall));
            query = incoming ? query.Where(r => frontier.Contains(r.TargetSymbolId!) && !seen.Contains(r.SourceSymbolId!))
                : query.Where(r => frontier.Contains(r.SourceSymbolId!) && !seen.Contains(r.TargetSymbolId!));
            var remaining = MaxCallHierarchyNodes - result.Count;
            var candidates = incoming ? query.Select(r => new { Id = r.SourceSymbolId!, r.ResolutionStatus })
                : query.Select(r => new { Id = r.TargetSymbolId!, r.ResolutionStatus });
            var neighbours = await candidates.GroupBy(r => r.Id)
                .Select(g => new { Id = g.Key, Resolved = g.Any(r => r.ResolutionStatus == CodeResolutionStatuses.Resolved) })
                .OrderByDescending(g => g.Resolved).ThenBy(g => g.Id).Take(remaining + 1).ToListAsync(ct);
            if (neighbours.Count > remaining) { truncated = true; neighbours = neighbours.Take(remaining).ToList(); }
            var ids = neighbours.Select(n => n.Id).ToArray();
            if (ids.Length == 0) break;
            var symbols = await context.CodeSymbols.AsNoTracking().Where(s => s.MetadataRunId == metadataRunId && s.SnapshotId == snapshotId && ids.Contains(s.StableSymbolId))
                .ToDictionaryAsync(s => s.StableSymbolId, StringComparer.Ordinal, ct);
            foreach (var neighbour in neighbours)
            {
                visited.Add(neighbour.Id);
                if (!symbols.TryGetValue(neighbour.Id, out var symbol)) continue;
                result.Add(new CallHierarchyNodeDto(symbol.StableSymbolId, symbol.Name, symbol.QualifiedName, symbol.SymbolKind,
                    symbol.FilePath, symbol.ModuleKey, symbol.DeclaredType,
                    neighbour.Resolved ? CodeResolutionStatuses.Resolved : CodeResolutionStatuses.Inferred, distance,
                    ToRange(symbol.IdentifierStartLine, symbol.IdentifierStartColumn, symbol.IdentifierEndLine, symbol.IdentifierEndColumn)));
            }
            frontier = ids;
            if (truncated) break;
        }
        return (result, truncated);
    }

    private static CodeRangeDto ToRange(int startLine, int startColumn, int endLine, int endColumn)
        => new(startLine, startColumn, endLine, endColumn);

    private static CodeSymbolDto ToSymbolDto(CodeSymbol s)
        => new(
            s.StableSymbolId,
            s.FilePath,
            s.SymbolKind,
            s.Name,
            s.QualifiedName,
            s.ParentSymbolId,
            s.ScopePath,
            s.DeclaredType,
            s.Signature,
            ToRange(s.DeclarationStartLine, s.DeclarationStartColumn, s.DeclarationEndLine, s.DeclarationEndColumn),
            ToRange(s.IdentifierStartLine, s.IdentifierStartColumn, s.IdentifierEndLine, s.IdentifierEndColumn),
            s.ModuleKey);

    private static CodeReferenceDto ToReferenceDto(CodeReference r)
        => new(
            r.ReferenceId,
            r.SourceFilePath,
            r.SourceSymbolId,
            r.TargetSymbolId,
            r.TargetFilePath,
            r.TargetName,
            r.ReferenceKind,
            r.ResolutionStatus,
            r.EvidenceJson,
            r.CandidateCount,
            ToRange(r.RangeStartLine, r.RangeStartColumn, r.RangeEndLine, r.RangeEndColumn),
            ToRange(r.IdentifierStartLine, r.IdentifierStartColumn, r.IdentifierEndLine, r.IdentifierEndColumn),
            r.ModuleKey);

    private static CodeModuleDto ToModuleDto(CodeModule m)
        => new(
            m.ModuleKey,
            m.Label,
            m.DetectionBasis,
            m.FileCount,
            m.SceneCount,
            m.ScriptCount,
            m.ResourceCount,
            m.AssetCount,
            m.SymbolCount,
            m.ReferenceCount);
}
