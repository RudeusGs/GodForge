using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Domain.Entities.Analysis;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Metadata;
using GodForge.Domain.Entities.Search;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Analysis.Gdscript;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories;

public sealed partial class ProjectIntelligenceStore(
    GodForgeDbContext context,
    IObjectStorageService? objectStorage = null) : IProjectIntelligenceStore, IProjectExplorationStore
{
    internal static string FormatMetadataVersionStamp(string parserVersion, string? resolverVersion)
    {
        var p = string.IsNullOrWhiteSpace(parserVersion) ? "unknown" : parserVersion.Trim();
        var r = string.IsNullOrWhiteSpace(resolverVersion) ? "none" : resolverVersion.Trim();
        var stamp = $"p{p}|r{r}";
        return stamp.Length <= 20 ? stamp : stamp[..20];
    }

    internal static bool TryParseMetadataVersionStamp(string? schemaVersion, out string parserVersion, out string? resolverVersion)
    {
        parserVersion = string.Empty;
        resolverVersion = null;
        if (string.IsNullOrWhiteSpace(schemaVersion)) return false;
        var sep = schemaVersion.IndexOf("|r", StringComparison.Ordinal);
        if (!schemaVersion.StartsWith('p') || sep <= 1) return false;
        parserVersion = schemaVersion[1..sep];
        var rawResolver = schemaVersion[(sep + 2)..];
        resolverVersion = string.Equals(rawResolver, "none", StringComparison.Ordinal) ? null : rawResolver;
        return !string.IsNullOrWhiteSpace(parserVersion);
    }

    private async Task<bool> HasCompatibleMetadataIdentityAsync(
        MetadataRun existingMeta,
        string expectedParserVersion,
        string? expectedResolverVersion,
        CancellationToken cancellationToken)
    {
        if (!TryParseMetadataVersionStamp(existingMeta.SchemaVersion, out var persistedParser, out var persistedResolver))
        {
            return false;
        }

        if (!string.Equals(persistedParser, expectedParserVersion, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.Equals(persistedResolver, expectedResolverVersion, StringComparison.Ordinal))
        {
            return false;
        }

        var hasMismatchedSymbol = await context.CodeSymbols.AsNoTracking()
            .AnyAsync(
                s => s.MetadataRunId == existingMeta.Id && s.ParserVersion != expectedParserVersion,
                cancellationToken);
        if (hasMismatchedSymbol)
        {
            return false;
        }

        var hasMismatchedReference = await context.CodeReferences.AsNoTracking()
            .AnyAsync(
                r => r.MetadataRunId == existingMeta.Id && r.ResolverVersion != expectedResolverVersion,
                cancellationToken);
        if (hasMismatchedReference)
        {
            return false;
        }

        return true;
    }

    private async Task RetireIncompatibleSnapshotMetadataAsync(
        Guid snapshotId,
        Guid incompatibleMetaRunId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Safely remove stale snapshot-scoped metadata rows and retire the superseded MetadataRun
        // before rebuilding so snapshot unique indexes stay consistent and old runs are never relabeled.
        await context.CodeModuleEdges.Where(x => x.SnapshotId == snapshotId).ExecuteDeleteAsync(cancellationToken);
        await context.CodeReferences.Where(x => x.SnapshotId == snapshotId).ExecuteDeleteAsync(cancellationToken);
        await context.CodeSymbols.Where(x => x.SnapshotId == snapshotId).ExecuteDeleteAsync(cancellationToken);
        await context.CodeModules.Where(x => x.SnapshotId == snapshotId).ExecuteDeleteAsync(cancellationToken);
        await context.ParserDiagnostics.Where(x => x.MetadataRunId == incompatibleMetaRunId).ExecuteDeleteAsync(cancellationToken);
        await context.Dependencies.Where(x => x.SnapshotId == snapshotId).ExecuteDeleteAsync(cancellationToken);
        await context.Assets.Where(x => x.SnapshotId == snapshotId).ExecuteDeleteAsync(cancellationToken);
        await context.Resources.Where(x => x.SnapshotId == snapshotId).ExecuteDeleteAsync(cancellationToken);
        await context.Scripts.Where(x => x.SnapshotId == snapshotId).ExecuteDeleteAsync(cancellationToken);
        await context.Scenes.Where(x => x.SnapshotId == snapshotId).ExecuteDeleteAsync(cancellationToken);
        await context.MetadataRuns
            .Where(m => m.Id == incompatibleMetaRunId && m.Status == RunStatus.Completed)
            .ExecuteUpdateAsync(
                s => s.SetProperty(m => m.Status, RunStatus.Failed)
                      .SetProperty(m => m.CompletedAt, now),
                cancellationToken);
    }

    public async Task<Guid> PersistParsedMetadataAsync(
        Guid projectId,
        Guid repositoryId,
        Guid snapshotId,
        Guid? jobId,
        string commitSha,
        GodotParseResult parseResult,
        EvaluatedHealthResult healthResult,
        DateTimeOffset now,
        CancellationToken cancellationToken = default,
        string executionMode = "full")
    {
        var expectedStamp = FormatMetadataVersionStamp(parseResult.ParserVersion, parseResult.ResolverVersion);
        var existingMeta = await context.MetadataRuns
            .AsNoTracking()
            .FirstOrDefaultAsync(
                m => m.ProjectId == projectId && m.SnapshotId == snapshotId && m.Status == RunStatus.Completed,
                cancellationToken);
        if (existingMeta is not null)
        {
            if (await HasCompatibleMetadataIdentityAsync(existingMeta, parseResult.ParserVersion, parseResult.ResolverVersion, cancellationToken))
            {
                return existingMeta.Id;
            }

            await RetireIncompatibleSnapshotMetadataAsync(snapshotId, existingMeta.Id, now, cancellationToken);
        }

        var metadataRun = MetadataRun.Create(projectId, repositoryId, snapshotId, jobId, executionMode, now, expectedStamp);
        await context.MetadataRuns.AddAsync(metadataRun, cancellationToken);

        var searchDocs = new List<SearchDocument>();

        // 1. Scenes, Nodes, References, Connections
        foreach (var s in parseResult.Scenes)
        {
            var scene = Scene.Create(
                repositoryId, snapshotId, metadataRun.Id, s.FilePath, s.SceneName,
                s.FormatVersion, s.Uid, s.LoadSteps, s.RootNodeName, s.RootNodeType,
                s.Nodes.Count, s.FileHash, now);
            await context.Scenes.AddAsync(scene, cancellationToken);

            foreach (var n in s.Nodes)
            {
                var propsJson = n.Properties.Count > 0 ? JsonSerializer.Serialize(n.Properties) : null;
                var importantJson = n.Properties.Count > 0
                    ? JsonSerializer.Serialize(n.Properties.Take(8).ToDictionary(k => k.Key, v => v.Value))
                    : null;
                var warnings = n.References.Count(r => !r.TargetExists);
                var node = SceneNode.Create(
                    scene.Id, n.NodePath, n.NodeName, n.NodeType, n.ParentPath, n.Depth, n.NodeOrder,
                    n.ScriptPath, n.Groups.Count > 0 ? n.Groups.ToList() : null, importantJson, propsJson, warnings);
                await context.SceneNodes.AddAsync(node, cancellationToken);

                foreach (var r in n.References)
                {
                    await context.SceneNodeReferences.AddAsync(
                        SceneNodeReference.Create(node.Id, r.PropertyName, r.ReferenceType, r.TargetPath, r.TargetUid, r.TargetExists, now),
                        cancellationToken);
                }
            }

            foreach (var c in s.Connections)
            {
                await context.SceneConnections.AddAsync(
                    SceneConnection.Create(scene.Id, c.SignalName, c.FromNodePath, c.ToNodePath, c.MethodName, c.Flags, now),
                    cancellationToken);
            }

            searchDocs.Add(SearchDocument.Create(
                projectId, repositoryId, snapshotId, "scene", scene.Id,
                s.SceneName, s.RootNodeType, string.Join(" ", s.Nodes.Select(n => n.NodeName).Take(40)),
                s.FilePath, null, null, now));
        }

        // 2. Scripts & Symbols
        foreach (var sc in parseResult.Scripts)
        {
            var script = Script.Create(
                repositoryId, snapshotId, metadataRun.Id, sc.FilePath, sc.ClassName, sc.ExtendsType,
                sc.LineCount, sc.PublicMethodCount, sc.SignalCount, sc.ExportedPropertyCount, sc.FileHash, null);
            await context.Scripts.AddAsync(script, cancellationToken);

            foreach (var sym in sc.Symbols)
            {
                await context.ScriptSymbols.AddAsync(
                    ScriptSymbol.Create(script.Id, sym.SymbolType, sym.Name, sym.Signature, sym.LineNumber, null),
                    cancellationToken);
            }

            searchDocs.Add(SearchDocument.Create(
                projectId, repositoryId, snapshotId, "script", script.Id,
                sc.ClassName ?? Path.GetFileName(sc.FilePath), sc.ExtendsType,
                string.Join(" ", sc.Symbols.Select(x => x.Name).Take(40)), sc.FilePath, null, null, now));
        }

        // 3. Resources
        foreach (var res in parseResult.Resources)
        {
            var propsJson = res.Properties.Count > 0 ? JsonSerializer.Serialize(res.Properties) : null;
            var resource = Resource.Create(repositoryId, snapshotId, metadataRun.Id, res.FilePath, res.ResourceType, res.Uid, res.FileHash, propsJson);
            await context.Resources.AddAsync(resource, cancellationToken);
        }

        // 4. Assets & Imports
        foreach (var a in parseResult.Assets)
        {
            var importJson = a.ImportMetadata is not null ? JsonSerializer.Serialize(a.ImportMetadata) : null;
            var asset = Asset.Create(
                repositoryId, snapshotId, metadataRun.Id, a.FilePath, a.FileName, a.AssetType,
                a.FileSizeBytes, a.MimeType, a.DimensionsJson, null, a.FileHash, importJson);
            await context.Assets.AddAsync(asset, cancellationToken);

            if (a.ImportMetadata is not null)
            {
                await context.AssetImports.AddAsync(
                    AssetImport.Create(asset.Id, a.ImportMetadata.Importer, a.ImportMetadata.ImportType, a.ImportMetadata.Uid, a.ImportMetadata.SourceFile, a.ImportMetadata.DestFiles.ToList(), null),
                    cancellationToken);
            }

            searchDocs.Add(SearchDocument.Create(
                projectId, repositoryId, snapshotId, "asset", asset.Id,
                a.FileName, a.AssetType, a.MimeType, a.FilePath, null, null, now));
        }

        // 5. Dependencies & Diagnostics
        foreach (var dep in parseResult.Dependencies)
        {
            await context.Dependencies.AddAsync(
                Dependency.Create(repositoryId, snapshotId, metadataRun.Id, dep.SourceType, dep.SourcePath, dep.TargetType, dep.TargetPath, dep.Relation, dep.IsMissing, now),
                cancellationToken);
        }

        // 5b. Canonical code intelligence: symbols, references, modules and
        //     aggregated module relationships.
        //
        //     This is the single authoritative source of the semantic analysis.
        //     Every downstream view (architecture graph, inspector, search,
        //     navigation) is derived from these rows, so no view can disagree
        //     with another about the architecture of the revision.
        await PersistCodeIntelligenceAsync(
            repositoryId,
            snapshotId,
            metadataRun.Id,
            parseResult,
            now,
            cancellationToken);

        foreach (var diag in parseResult.Diagnostics)
        {
            await context.ParserDiagnostics.AddAsync(
                ParserDiagnostic.Create(metadataRun.Id, snapshotId, diag.FilePath, diag.Severity, diag.Code, diag.Message, diag.Line, diag.Column, null, now),
                cancellationToken);
        }

        metadataRun.MarkAsCompleted(
            parseResult.TotalFileCount,
            parseResult.Scenes.Count,
            parseResult.Assets.Count,
            parseResult.Scripts.Count,
            parseResult.Resources.Count,
            parseResult.Dependencies.Count,
            now);

        // 6. Sync FindingState records (track first/last seen & automatically reopen recurring resolved findings!)
        var existingStates = await context.FindingStates
            .Where(f => f.ProjectId == projectId)
            .ToDictionaryAsync(f => f.StableFindingKey, StringComparer.Ordinal, cancellationToken);

        foreach (var finding in healthResult.Findings)
        {
            if (existingStates.TryGetValue(finding.StableFindingKey, out var state))
            {
                var prev = state.Status;
                state.RecordOccurrence(commitSha, now);
                if (prev == FindingWorkflowStatus.Resolved && state.Status == FindingWorkflowStatus.Reopened)
                {
                    await context.FindingStatusHistories.AddAsync(
                        FindingStatusHistory.Create(state.Id, FindingState.ToApiString(prev), "reopened", Guid.Empty, "Finding recurred in new revision.", commitSha, now),
                        cancellationToken);
                }
            }
            else
            {
                var priority = finding.Severity switch { "critical" => "high", "warning" => "medium", _ => "low" };
                var created = FindingState.Create(projectId, finding.StableFindingKey, finding.RuleCode, finding.FilePath, finding.NodePath, commitSha, priority, now);
                await context.FindingStates.AddAsync(created, cancellationToken);
                existingStates[finding.StableFindingKey] = created;
            }

            searchDocs.Add(SearchDocument.Create(
                projectId, repositoryId, snapshotId, "finding", existingStates[finding.StableFindingKey].Id,
                finding.RuleCode, finding.Severity, finding.Message, finding.FilePath, null, null, now));
        }

        // 6b. Persist immutable FindingOccurrence rows and update BranchFindingState for all branches containing this immutable commit.
        var analyzedSnap = await context.RepositorySnapshots.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == snapshotId, cancellationToken);
        var normalizedSnapBranch = string.IsNullOrWhiteSpace(analyzedSnap?.BranchName)
            ? null
            : analyzedSnap.BranchName.StartsWith("refs/heads/", StringComparison.Ordinal)
                ? analyzedSnap.BranchName[11..]
                : analyzedSnap.BranchName.Trim();
        var analyzedRepo = await context.GitRepositories.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == repositoryId, cancellationToken);

        // Use immutable Git commit timestamp (never solely snapshot creation time) for monotonic revision ordering.
        var commitRecord = await context.GitCommits.AsNoTracking()
            .FirstOrDefaultAsync(c => c.RepositoryId == repositoryId && c.Hash == commitSha, cancellationToken);
        var evaluatedRevisionAt = commitRecord?.CommittedAt ?? analyzedSnap?.CreatedAt ?? now;

        // Support the same immutable commit appearing on multiple branches (e.g. fast-forward merge to main).
        var allBranchRefs = await context.GitRefs.AsNoTracking()
            .Where(r => r.RepositoryId == repositoryId && r.Type == "branch")
            .ToListAsync(cancellationToken);
        var branchHeadMap = allBranchRefs.ToDictionary(r => r.Name, r => r.CommitHash, StringComparer.Ordinal);

        var targetBranches = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(normalizedSnapBranch))
            targetBranches.Add(normalizedSnapBranch);
        foreach (var br in allBranchRefs)
        {
            if (string.Equals(br.CommitHash, commitSha, StringComparison.OrdinalIgnoreCase))
                targetBranches.Add(br.Name);
        }

        var occurrenceRunId = jobId ?? metadataRun.Id;
        var observedKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var finding in healthResult.Findings)
        {
            observedKeys.Add(finding.StableFindingKey);
            await context.FindingOccurrences.AddAsync(
                FindingOccurrence.Create(
                    projectId, repositoryId, snapshotId, occurrenceRunId, commitSha, normalizedSnapBranch,
                    finding.StableFindingKey, finding.RuleCode, finding.RuleVersion, healthResult.RuleSetVersion,
                    finding.Severity, finding.Category, finding.FilePath, finding.NodePath, null,
                    finding.Message, finding.EvidenceJson, finding.IsSuppressed, now),
                cancellationToken);
        }

        if (targetBranches.Count > 0)
        {
            var branchList = targetBranches.ToList();
            var existingBranchRows = await context.BranchFindingStates
                .Where(b => b.ProjectId == projectId && branchList.Contains(b.BranchName))
                .ToListAsync(cancellationToken);
            var existingByBranchAndKey = existingBranchRows
                .ToDictionary(b => (b.BranchName, b.StableFindingKey));

            // Load latest prior occurrence rule metadata per finding key for rule-evaluation & version-compatibility checks.
            var trackedFindingKeys = existingBranchRows.Select(b => b.StableFindingKey).Distinct(StringComparer.Ordinal).ToList();
            var priorOccurrenceMeta = trackedFindingKeys.Count == 0
                ? new Dictionary<string, (string RuleCode, string RuleSetVersion, string? FilePath)>(StringComparer.Ordinal)
                : (await context.FindingOccurrences.AsNoTracking()
                    .Where(o => o.ProjectId == projectId && trackedFindingKeys.Contains(o.StableFindingKey))
                    .OrderByDescending(o => o.ObservedAt)
                    .Select(o => new { o.StableFindingKey, o.RuleCode, o.RuleSetVersion, o.FilePath })
                    .ToListAsync(cancellationToken))
                  .GroupBy(o => o.StableFindingKey, StringComparer.Ordinal)
                  .ToDictionary(g => g.Key, g => (g.First().RuleCode, g.First().RuleSetVersion, g.First().FilePath), StringComparer.Ordinal);

            // Never assume every canonical rule ran: use only explicitly recorded rule evaluations.
            var ruleEvaluationMap = (healthResult.RuleEvaluations ?? [])
                .GroupBy(r => r.RuleCode, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var evaluatedRules = healthResult.EvaluatedRuleCodes ?? new HashSet<string>(StringComparer.Ordinal);

            var isTruncatedOrLimited = parseResult.Diagnostics.Any(d =>
                d.Code == "GODOT_PROJECT_FILE_MISSING" ||
                d.Code.Contains("TRUNCATED", StringComparison.OrdinalIgnoreCase) ||
                d.Code.Contains("LIMIT", StringComparison.OrdinalIgnoreCase) ||
                d.Code.Contains("INCOMPLETE", StringComparison.OrdinalIgnoreCase) ||
                d.Code.Contains("QUOTA", StringComparison.OrdinalIgnoreCase));

            var isCompleteValidRun =
                string.Equals(parseResult.ValidationStatus, "valid", StringComparison.OrdinalIgnoreCase) &&
                parseResult.HasProjectGodot &&
                parseResult.TotalFileCount > 0 &&
                !isTruncatedOrLimited;

            var erroredFilePaths = parseResult.Diagnostics
                .Where(d => (string.Equals(d.Severity, "error", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(d.Severity, "critical", StringComparison.OrdinalIgnoreCase)) &&
                            !string.IsNullOrWhiteSpace(d.FilePath))
                .Select(d => d.FilePath!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            static bool MajorVersionMatches(string? priorVersion, string currentVersion)
            {
                if (string.IsNullOrWhiteSpace(currentVersion)) return false;
                if (string.IsNullOrWhiteSpace(priorVersion)) return true;
                return string.Equals(priorVersion.Trim().Split('.')[0], currentVersion.Trim().Split('.')[0], StringComparison.Ordinal);
            }

            bool IsRuleSufficientlyEvaluated(string? ruleCode, string? findingFilePath)
            {
                if (string.IsNullOrWhiteSpace(ruleCode)) return false;
                if (ruleEvaluationMap.TryGetValue(ruleCode, out var rec))
                {
                    if (string.Equals(rec.Status, RuleEvaluationStatus.Completed, StringComparison.Ordinal))
                        return isCompleteValidRun;
                    if (string.Equals(rec.Status, RuleEvaluationStatus.Partial, StringComparison.Ordinal))
                    {
                        // Partial evaluation (e.g. an unrelated file failed parsing) can verify absence ONLY if
                        // the workspace was not truncated AND this finding's own file did not fail parsing.
                        if (!isCompleteValidRun) return false;
                        if (!string.IsNullOrWhiteSpace(findingFilePath) &&
                            rec.FailedFilePaths is not null &&
                            rec.FailedFilePaths.Contains(findingFilePath))
                            return false;
                        // If a global/file-less rule was partial, we cannot prove absence safely.
                        return !string.IsNullOrWhiteSpace(findingFilePath);
                    }
                    // Skipped, unsupported, or failed rule evaluation never verifies absence.
                    return false;
                }

                // Fallback when caller supplied explicit EvaluatedRuleCodes without detailed RuleEvaluations.
                return isCompleteValidRun && evaluatedRules.Contains(ruleCode);
            }

            foreach (var branch in branchList)
            {
                var currentHeadSha = branchHeadMap.GetValueOrDefault(branch);
                var isAuthoritativeHead = string.IsNullOrWhiteSpace(currentHeadSha) ||
                                          string.Equals(currentHeadSha, commitSha, StringComparison.OrdinalIgnoreCase);

                foreach (var finding in healthResult.Findings)
                {
                    if (existingByBranchAndKey.TryGetValue((branch, finding.StableFindingKey), out var bState))
                    {
                        // Never let an older/non-HEAD commit analysis overwrite already-evaluated authoritative branch HEAD state.
                        if (!isAuthoritativeHead && !string.IsNullOrWhiteSpace(currentHeadSha) &&
                            string.Equals(bState.LastEvaluatedCommitSha, currentHeadSha, StringComparison.OrdinalIgnoreCase))
                            continue;

                        bState.RecordObservedOnBranch(commitSha, finding.IsSuppressed, now, evaluatedRevisionAt);
                    }
                    else
                    {
                        var createdBranchState = BranchFindingState.CreateObserved(
                            projectId, repositoryId, branch, finding.StableFindingKey,
                            existingStates.GetValueOrDefault(finding.StableFindingKey)?.Id,
                            commitSha, finding.IsSuppressed, now, evaluatedRevisionAt);
                        await context.BranchFindingStates.AddAsync(createdBranchState, cancellationToken);
                        existingByBranchAndKey[(branch, finding.StableFindingKey)] = createdBranchState;
                    }
                }

                // Mark previously open findings on THIS branch that are absent as VerifiedFixed ONLY when:
                // 1) This revision is authoritative (not stale behind already-evaluated branch HEAD),
                // 2) The parse run is valid, complete, non-truncated, and covered the Godot project,
                // 3) The exact finding rule actually completed (or partially covered this non-errored file),
                // 4) Rule-set major versions are compatible, and
                // 5) The relevant file had no parse error/critical diagnostic.
                foreach (var bState in existingBranchRows.Where(b => string.Equals(b.BranchName, branch, StringComparison.Ordinal)))
                {
                    if (observedKeys.Contains(bState.StableFindingKey) ||
                        bState.Status is not (BranchFindingStatus.Open or BranchFindingStatus.InProgress or BranchFindingStatus.Reopened))
                        continue;

                    if (!isAuthoritativeHead && !string.IsNullOrWhiteSpace(currentHeadSha) &&
                        string.Equals(bState.LastEvaluatedCommitSha, currentHeadSha, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var legacyMeta = existingStates.GetValueOrDefault(bState.StableFindingKey);
                    var hasOccMeta = priorOccurrenceMeta.TryGetValue(bState.StableFindingKey, out var occMeta);
                    var ruleCode = legacyMeta?.RuleCode ?? (hasOccMeta ? occMeta.RuleCode : null);
                    var priorRuleSetVersion = hasOccMeta ? occMeta.RuleSetVersion : null;
                    var findingFilePath = legacyMeta?.FilePath ?? (hasOccMeta ? occMeta.FilePath : null);

                    var ruleEvaluated = IsRuleSufficientlyEvaluated(ruleCode, findingFilePath);
                    var versionCompatible = MajorVersionMatches(priorRuleSetVersion, healthResult.RuleSetVersion);
                    var fileHadParseError = !string.IsNullOrWhiteSpace(findingFilePath) && erroredFilePaths.Contains(findingFilePath);
                    var regionEvaluated = ruleEvaluated && versionCompatible && !fileHadParseError;

                    bState.MarkVerifiedAbsentOnBranch(commitSha, healthResult.RuleSetVersion, regionEvaluated, now, evaluatedRevisionAt);
                }
            }
        }

        // 7. Refresh SearchDocuments and Project cached HealthScore ONLY for authoritative current default-branch HEAD.
        // Historical or out-of-order re-analyses must NEVER overwrite authoritative current-branch quality or search indexes.
        var isDefaultBranchAnalysis = targetBranches.Count == 0 ||
                                      analyzedRepo is null ||
                                      targetBranches.Contains(analyzedRepo.DefaultBranch);
        var defaultBranchHeadSha = analyzedRepo is not null
            ? branchHeadMap.GetValueOrDefault(analyzedRepo.DefaultBranch)
            : null;
        var isAuthoritativeDefaultHead =
            string.IsNullOrWhiteSpace(defaultBranchHeadSha) ||
            string.Equals(defaultBranchHeadSha, commitSha, StringComparison.OrdinalIgnoreCase);

        if (isDefaultBranchAnalysis && isAuthoritativeDefaultHead)
        {
            // Secondary chronological guard when GitRefs has not yet recorded HEAD: do not overwrite a newer indexed commit.
            var latestIndexedCommitAt = await (
                from sir in context.SearchIndexRuns.AsNoTracking()
                join snap in context.RepositorySnapshots.AsNoTracking() on sir.SnapshotId equals snap.Id
                join gc in context.GitCommits.AsNoTracking() on new { snap.RepositoryId, Hash = snap.CommitHash } equals new { gc.RepositoryId, gc.Hash }
                where sir.ProjectId == projectId && sir.Status == RunStatus.Completed
                orderby gc.CommittedAt descending
                select (DateTimeOffset?)gc.CommittedAt
            ).FirstOrDefaultAsync(cancellationToken);

            var isNotOlderThanLatestIndexed = !latestIndexedCommitAt.HasValue || evaluatedRevisionAt >= latestIndexedCommitAt.Value;
            if (isNotOlderThanLatestIndexed)
            {
                var oldDocs = await context.SearchDocuments.Where(d => d.ProjectId == projectId).ToListAsync(cancellationToken);
                if (oldDocs.Count > 0) context.SearchDocuments.RemoveRange(oldDocs);
                if (searchDocs.Count > 0) await context.SearchDocuments.AddRangeAsync(searchDocs, cancellationToken);

                var indexRun = SearchIndexRun.Create(projectId, snapshotId, jobId, now);
                indexRun.MarkAsCompleted(searchDocs.Count, now);
                await context.SearchIndexRuns.AddAsync(indexRun, cancellationToken);

                // 8. Update Project cached HealthScore strictly for authoritative default-branch HEAD.
                var project = await context.Projects.FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);
                project?.UpdateHealthScore(healthResult.OverallScore, now);
            }
        }

        return metadataRun.Id;
    }

    /// <summary>
    /// Persists the canonical code intelligence of a revision.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The symbol table, the reference table, the module projection and the
    /// aggregated module relationships are all produced by the same
    /// deterministic pipeline. They are written together so the persisted
    /// revision is internally consistent: a reference never points at a
    /// symbol that was not written in the same run.
    /// </para>
    /// <para>
    /// Every row is bound to the snapshot, so the graph, the source and the
    /// symbols always describe the same immutable revision.
    /// </para>
    /// </remarks>
    private async Task PersistCodeIntelligenceAsync(
        Guid repositoryId,
        Guid snapshotId,
        Guid metadataRunId,
        GodotParseResult parseResult,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var projectRootPath = parseResult.ProjectRootPath;

        // 1. Modules. They are written first so every symbol and reference can
        //    be attributed to the module it belongs to.
        var moduleKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in parseResult.Modules ?? [])
        {
            moduleKeys.Add(module.ModuleKey);
            await context.CodeModules.AddAsync(
                CodeModule.Create(
                    repositoryId, snapshotId, metadataRunId,
                    module.ModuleKey, module.Label, module.DetectionBasis,
                    module.FileCount, module.SceneCount, module.ScriptCount,
                    module.ResourceCount, module.AssetCount, module.SymbolCount,
                    module.ReferenceCount, projectRootPath),
                cancellationToken);
        }

        // 2. Symbol declarations.
        foreach (var symbol in parseResult.Symbols ?? [])
        {
            var moduleKey = CodeModuleProjection.ModuleKeyFor(symbol.FilePath, projectRootPath);
            await context.CodeSymbols.AddAsync(
                CodeSymbol.Create(
                    repositoryId, snapshotId, metadataRunId,
                    symbol.SymbolId, symbol.FilePath, projectRootPath,
                    symbol.Kind, symbol.Name, symbol.QualifiedName,
                    symbol.ParentSymbolId, symbol.ScopePath,
                    symbol.DeclaredType, symbol.Signature,
                    symbol.DeclarationRange.StartLine, symbol.DeclarationRange.StartColumn,
                    symbol.DeclarationRange.EndLine, symbol.DeclarationRange.EndColumn,
                    symbol.IdentifierRange.StartLine, symbol.IdentifierRange.StartColumn,
                    symbol.IdentifierRange.EndLine, symbol.IdentifierRange.EndColumn,
                    symbol.IsDefinition, symbol.ContainerHash, moduleKey,
                    parseResult.ParserVersion),
                cancellationToken);
        }

        // 3. Symbol references.
        foreach (var reference in parseResult.References ?? [])
        {
            var moduleKey = CodeModuleProjection.ModuleKeyFor(reference.SourceFilePath, projectRootPath);
            await context.CodeReferences.AddAsync(
                CodeReference.Create(
                    repositoryId, snapshotId, metadataRunId,
                    reference.ReferenceId, reference.SourceFilePath,
                    reference.SourceSymbolId, reference.TargetSymbolId,
                    reference.TargetFilePath, reference.TargetName,
                    reference.ReferenceKind, reference.ResolutionStatus,
                    reference.EvidenceJson, reference.CandidateCount,
                    reference.Range.StartLine, reference.Range.StartColumn,
                    reference.Range.EndLine, reference.Range.EndColumn,
                    reference.IdentifierRange.StartLine, reference.IdentifierRange.StartColumn,
                    reference.IdentifierRange.EndLine, reference.IdentifierRange.EndColumn,
                    moduleKey, parseResult.ResolverVersion),
                cancellationToken);
        }

        // 4. Aggregated module relationships.
        foreach (var edge in parseResult.ModuleEdges ?? [])
        {
            await context.CodeModuleEdges.AddAsync(
                CodeModuleEdge.Create(
                    repositoryId, snapshotId, metadataRunId,
                    edge.SourceModuleKey, edge.TargetModuleKey, edge.RelationKind,
                    edge.ReferenceCount, edge.FileEdgeCount),
                cancellationToken);
        }
    }

    public async Task<GodotParseResult?> LoadParsedMetadataAsync(
        Guid projectId,
        Guid repositoryId,
        string commitSha,
        string expectedParserVersion,
        CancellationToken cancellationToken = default,
        string? expectedResolverVersion = null)
    {
        var snap = await context.RepositorySnapshots.AsNoTracking()
            .FirstOrDefaultAsync(s => s.RepositoryId == repositoryId && s.CommitHash == commitSha, cancellationToken);
        if (snap is null) return null;

        var analysisRun = await context.AnalysisRuns.AsNoTracking()
            .Where(r => r.ProjectId == projectId && r.RepositoryId == repositoryId && r.SnapshotId == snap.Id && r.Status == RunStatus.Completed && r.MetadataRunId != null)
            .OrderByDescending(r => r.CompletedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (analysisRun?.MetadataRunId is null || !string.Equals(analysisRun.ParserVersion, expectedParserVersion, StringComparison.Ordinal))
            return null;

        var metaRunId = analysisRun.MetadataRunId.Value;
        var metaRun = await context.MetadataRuns.AsNoTracking().FirstOrDefaultAsync(m => m.Id == metaRunId, cancellationToken);
        if (metaRun is null || metaRun.Status != RunStatus.Completed) return null;

        // Verify persisted parser/resolver identity before reusing metadata; never relabel an older index with current versions.
        if (!await HasCompatibleMetadataIdentityAsync(metaRun, expectedParserVersion, expectedResolverVersion, cancellationToken))
            return null;

        TryParseMetadataVersionStamp(metaRun.SchemaVersion, out var persistedParserVersion, out var persistedResolverVersion);

        var scenes = await context.Scenes.AsNoTracking().Where(s => s.MetadataRunId == metaRunId).OrderBy(s => s.FilePath).ToListAsync(cancellationToken);
        var sceneIds = scenes.Select(s => s.Id).ToList();
        var nodes = sceneIds.Count > 0
            ? await context.SceneNodes.AsNoTracking().Where(n => sceneIds.Contains(n.SceneId)).OrderBy(n => n.NodeOrder).ToListAsync(cancellationToken)
            : [];
        var nodeIds = nodes.Select(n => n.Id).ToList();
        var refs = nodeIds.Count > 0
            ? await context.SceneNodeReferences.AsNoTracking().Where(r => nodeIds.Contains(r.SceneNodeId)).ToListAsync(cancellationToken)
            : [];
        var connections = sceneIds.Count > 0
            ? await context.SceneConnections.AsNoTracking().Where(c => sceneIds.Contains(c.SceneId)).ToListAsync(cancellationToken)
            : [];

        var refsByNode = refs.GroupBy(r => r.SceneNodeId).ToDictionary(g => g.Key, g => g.ToList());
        var nodesByScene = nodes.GroupBy(n => n.SceneId).ToDictionary(g => g.Key, g => g.ToList());
        var connsByScene = connections.GroupBy(c => c.SceneId).ToDictionary(g => g.Key, g => g.ToList());

        var parsedScenes = scenes.Select(s =>
        {
            var sNodes = (nodesByScene.TryGetValue(s.Id, out var nl) ? nl : []).Select(n =>
            {
                var props = new Dictionary<string, string>(StringComparer.Ordinal);
                if (!string.IsNullOrWhiteSpace(n.PropertiesJson))
                {
                    try
                    {
                        var deserialized = JsonSerializer.Deserialize<Dictionary<string, string>>(n.PropertiesJson);
                        if (deserialized is not null)
                            foreach (var kv in deserialized) props[kv.Key] = kv.Value;
                    }
                    catch (JsonException) { }
                }
                var nRefs = (refsByNode.TryGetValue(n.Id, out var rl) ? rl : [])
                    .Select(r => new ParsedNodeReference(r.PropertyName, r.ReferenceType, r.TargetPath, r.TargetUid, r.TargetExists))
                    .ToList();
                return new ParsedSceneNode(n.NodePath, n.NodeName, n.NodeType, n.ParentPath ?? "", n.Depth, n.NodeOrder, n.ScriptPath, n.Groups ?? [], props, nRefs);
            }).ToList();

            var sConns = (connsByScene.TryGetValue(s.Id, out var cl) ? cl : [])
                .Select(c => new ParsedSceneConnection(c.SignalName, c.FromNodePath, c.ToNodePath, c.MethodName, c.Flags))
                .ToList();

            return new ParsedScene(s.FilePath, s.SceneName, s.FormatVersion, s.Uid, s.LoadSteps, s.RootNodeName, s.RootNodeType, s.FileHash ?? "", sNodes, sConns);
        }).ToList();

        var scripts = await context.Scripts.AsNoTracking().Where(s => s.MetadataRunId == metaRunId).OrderBy(s => s.FilePath).ToListAsync(cancellationToken);
        var scriptIds = scripts.Select(s => s.Id).ToList();
        var symbols = scriptIds.Count > 0
            ? await context.ScriptSymbols.AsNoTracking().Where(sym => scriptIds.Contains(sym.ScriptId)).ToListAsync(cancellationToken)
            : [];
        var symbolsByScript = symbols.GroupBy(s => s.ScriptId).ToDictionary(g => g.Key, g => g.ToList());
        var parsedScripts = scripts.Select(s => new ParsedScript(
            s.FilePath, s.ClassName, s.ExtendsType, s.LineCount, s.PublicMethodCount, s.SignalCount, s.ExportedPropertyCount, s.FileHash ?? "",
            (symbolsByScript.TryGetValue(s.Id, out var sl) ? sl : []).Select(sym => new ParsedScriptSymbol(sym.SymbolType, sym.Name, sym.Signature, sym.LineNumber ?? 0)).ToList())).ToList();

        var resources = await context.Resources.AsNoTracking().Where(r => r.MetadataRunId == metaRunId).OrderBy(r => r.FilePath).ToListAsync(cancellationToken);
        var parsedResources = resources.Select(r =>
        {
            var props = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(r.PropertiesJson))
            {
                try
                {
                    var d = JsonSerializer.Deserialize<Dictionary<string, string>>(r.PropertiesJson);
                    if (d is not null) foreach (var kv in d) props[kv.Key] = kv.Value;
                }
                catch (JsonException) { }
            }
            return new ParsedResource(r.FilePath, r.ResourceType, r.Uid, r.FileHash ?? "", props);
        }).ToList();

        var assets = await context.Assets.AsNoTracking().Where(a => a.MetadataRunId == metaRunId).OrderBy(a => a.FilePath).ToListAsync(cancellationToken);
        var assetIds = assets.Select(a => a.Id).ToList();
        var imports = assetIds.Count > 0
            ? await context.AssetImports.AsNoTracking().Where(i => assetIds.Contains(i.AssetId)).ToDictionaryAsync(i => i.AssetId, cancellationToken)
            : new Dictionary<Guid, AssetImport>();
        var parsedAssets = assets.Select(a =>
        {
            ParsedAssetImport? imp = imports.TryGetValue(a.Id, out var ai)
                ? new ParsedAssetImport(ai.Importer, ai.ImportType, ai.Uid, ai.SourceFile, ai.DestFiles ?? [])
                : null;
            return new ParsedAsset(a.FilePath, a.FileName, a.AssetType, a.FileSizeBytes, a.MimeType ?? "application/octet-stream", a.FileHash ?? "", imp);
        }).ToList();

        var deps = await context.Dependencies.AsNoTracking().Where(d => d.MetadataRunId == metaRunId).ToListAsync(cancellationToken);
        var parsedDeps = deps.Select(d => new ParsedDependency(d.SourceType, d.SourcePath, d.TargetType, d.TargetPath, d.Relation, d.IsMissing)).ToList();

        var diags = await context.ParserDiagnostics.AsNoTracking().Where(d => d.MetadataRunId == metaRunId).ToListAsync(cancellationToken);
        var parsedDiags = diags.Select(d => new ParsedDiagnostic(d.FilePath ?? "", d.Severity, d.Code, d.Message, d.Line, d.Column)).ToList();

        var project = await context.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);
        var mainScene = parsedDeps.FirstOrDefault(d => d.Relation == "main_scene")?.TargetPath;
        var hasProjectGodot = !parsedDiags.Any(d => d.Code == "GODOT_PROJECT_FILE_MISSING");
        var validationStatus = !hasProjectGodot ? "invalid"
            : parsedDiags.Any(d => d.Code is "GODOT_SECRET_DETECTED" or "GODOT_RESOURCE_PATH_INVALID") ? "suspicious"
            : parsedDiags.Any(d => d.Severity is "critical" or "warning") ? "warning"
            : "valid";

        return new GodotParseResult(
            persistedParserVersion,
            validationStatus,
            hasProjectGodot,
            project?.Name,
            project?.GodotVersion,
            mainScene,
            analysisRun.InputHash ?? "",
            metaRun.FileCount,
            parsedAssets.Sum(a => a.FileSizeBytes),
            parsedScenes,
            parsedScripts,
            parsedResources,
            parsedAssets,
            parsedDeps,
            parsedDiags,
            ResolverVersion: persistedResolverVersion);
    }

    public async Task<IReadOnlySet<string>> GetActiveSuppressionKeysAsync(Guid projectId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var items = await context.HealthIssueSuppressions.AsNoTracking()
            .Where(s => s.ProjectId == projectId && s.RevokedAt == null && (s.SuppressedUntil == null || s.SuppressedUntil > now))
            .ToListAsync(cancellationToken);

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in items)
        {
            keys.Add(s.RuleCode);
            keys.Add($"{s.RuleCode}|{s.FilePath ?? ""}|{s.NodePath ?? ""}");
        }
        return keys;
    }

    public async Task<HealthIssueSuppression> AddSuppressionAsync(HealthIssueSuppression suppression, CancellationToken cancellationToken = default)
    {
        await context.HealthIssueSuppressions.AddAsync(suppression, cancellationToken);
        return suppression;
    }

    public Task<HealthIssueSuppression?> GetSuppressionAsync(Guid projectId, Guid suppressionId, CancellationToken cancellationToken = default)
        => context.HealthIssueSuppressions.FirstOrDefaultAsync(s => s.ProjectId == projectId && s.Id == suppressionId, cancellationToken);

    public async Task<PagedResult<RevisionSummaryDto>> GetRevisionsAsync(Guid projectId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var repo = await context.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, cancellationToken);
        if (repo is null) return new PagedResult<RevisionSummaryDto>([], page, pageSize, 0);

        var query = context.RepositorySnapshots.AsNoTracking().Where(s => s.RepositoryId == repo.Id);
        var total = await query.CountAsync(cancellationToken);
        var snapshots = await query.OrderByDescending(s => s.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var snapIds = snapshots.Select(s => s.Id).ToList();

        var reports = await context.HealthReports.AsNoTracking()
            .Where(r => r.ProjectId == projectId && snapIds.Contains(r.SnapshotId))
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(cancellationToken);
        var metaRuns = await context.MetadataRuns.AsNoTracking()
            .Where(m => m.ProjectId == projectId && snapIds.Contains(m.SnapshotId))
            .OrderByDescending(m => m.CreatedAt)
            .ToListAsync(cancellationToken);
        var analysisRuns = await context.AnalysisRuns.AsNoTracking()
            .Where(a => a.ProjectId == projectId && snapIds.Contains(a.SnapshotId))
            .OrderByDescending(a => a.StartedAt)
            .ToListAsync(cancellationToken);

        var items = snapshots.Select(s =>
        {
            var r = reports.FirstOrDefault(x => x.SnapshotId == s.Id);
            var m = metaRuns.FirstOrDefault(x => x.SnapshotId == s.Id);
            var a = analysisRuns.FirstOrDefault(x => x.SnapshotId == s.Id);
            return new RevisionSummaryDto(
                s.Id,
                s.CommitHash,
                s.CommitHash.Length >= 8 ? s.CommitHash[..8] : s.CommitHash,
                s.BranchName,
                s.Status.ToString(),
                r?.Score,
                r?.CriticalCount ?? 0,
                r?.WarningCount ?? 0,
                r?.InfoCount ?? 0,
                m?.SceneCount ?? 0,
                m?.ScriptCount ?? 0,
                m?.AssetCount ?? 0,
                m?.DependencyCount ?? 0,
                a?.ParserVersion,
                a?.RuleSetVersion,
                a?.ExecutionMode,
                s.CreatedAt);
        }).ToList();

        return new PagedResult<RevisionSummaryDto>(items, page, pageSize, total);
    }

    public async Task<RevisionSummaryDto?> GetRevisionSummaryAsync(Guid projectId, string commitSha, CancellationToken cancellationToken = default)
    {
        var snap = await ResolveSnapshotAsync(projectId, commitSha, cancellationToken);
        if (snap is null) return null;

        var r = await context.HealthReports.AsNoTracking().Where(x => x.ProjectId == projectId && x.SnapshotId == snap.Id).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        var m = await context.MetadataRuns.AsNoTracking().Where(x => x.ProjectId == projectId && x.SnapshotId == snap.Id).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        var a = await context.AnalysisRuns.AsNoTracking().Where(x => x.ProjectId == projectId && x.SnapshotId == snap.Id).OrderByDescending(x => x.StartedAt).FirstOrDefaultAsync(cancellationToken);

        return new RevisionSummaryDto(
            snap.Id, snap.CommitHash, snap.CommitHash.Length >= 8 ? snap.CommitHash[..8] : snap.CommitHash,
            snap.BranchName, snap.Status.ToString(), r?.Score, r?.CriticalCount ?? 0, r?.WarningCount ?? 0, r?.InfoCount ?? 0,
            m?.SceneCount ?? 0, m?.ScriptCount ?? 0, m?.AssetCount ?? 0, m?.DependencyCount ?? 0,
            a?.ParserVersion, a?.RuleSetVersion, a?.ExecutionMode, snap.CreatedAt);
    }

    public async Task<RevisionValidationDto?> GetRevisionValidationAsync(Guid projectId, string commitSha, CancellationToken cancellationToken = default)
    {
        var snap = await ResolveSnapshotAsync(projectId, commitSha, cancellationToken);
        if (snap is null) return null;

        var meta = await context.MetadataRuns.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.SnapshotId == snap.Id)
            .OrderByDescending(m => m.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (meta is null) return null;

        var diags = await context.ParserDiagnostics.AsNoTracking()
            .Where(d => d.MetadataRunId == meta.Id)
            .OrderBy(d => d.FilePath).ThenBy(d => d.Code)
            .Select(d => new ValidationDiagnosticDto(d.FilePath, d.Severity, d.Code, d.Message, d.Line, d.Column))
            .ToListAsync(cancellationToken);

        var status = diags.Any(d => d.Code is "GODOT_PROJECT_FILE_MISSING" or "REPOSITORY_SIZE_LIMIT_EXCEEDED") ? "invalid"
            : diags.Any(d => d.Code is "GODOT_SECRET_DETECTED" or "GODOT_SYMLINK_ESCAPE" or "GODOT_RESOURCE_PATH_INVALID") ? "suspicious"
            : diags.Any(d => d.Severity is "critical" or "warning") ? "warning"
            : "valid";

        var project = await context.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);
        return new RevisionValidationDto(
            snap.CommitHash, status, GodotParserEngine.CurrentParserVersion, project?.GodotVersion, project?.Name,
            meta.FileCount, meta.SceneCount, meta.ScriptCount, meta.AssetCount, meta.ResourceCount, meta.DependencyCount,
            diags, meta.CompletedAt ?? meta.CreatedAt);
    }

    public async Task<PagedResult<SceneSummaryDto>> GetScenesAsync(Guid projectId, string commitSha, string? search, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return new PagedResult<SceneSummaryDto>([], page, pageSize, 0);

        var query = context.Scenes.AsNoTracking().Where(s => s.MetadataRunId == meta.Id);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(s => s.SceneName.ToLower().Contains(term) || s.FilePath.ToLower().Contains(term));
        }

        var total = await query.CountAsync(cancellationToken);
        var scenes = await query.OrderBy(s => s.FilePath).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var sceneIds = scenes.Select(s => s.Id).ToList();
        var connCounts = await context.SceneConnections.AsNoTracking()
            .Where(c => sceneIds.Contains(c.SceneId))
            .GroupBy(c => c.SceneId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        var report = await context.HealthReports.AsNoTracking()
            .Where(r => r.ProjectId == projectId && r.SnapshotId == meta.SnapshotId)
            .OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        var findingCounts = report is null
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : (await context.HealthIssues.AsNoTracking().Where(i => i.ReportId == report.Id && i.FilePath != null).ToListAsync(cancellationToken))
                .GroupBy(i => i.FilePath!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var items = scenes.Select(s => new SceneSummaryDto(
            s.Id, s.FilePath, s.SceneName, s.FormatVersion, s.Uid, s.RootNodeName, s.RootNodeType,
            s.NodeCount, connCounts.GetValueOrDefault(s.Id), findingCounts.GetValueOrDefault(s.FilePath), s.ParsedAt)).ToList();

        return new PagedResult<SceneSummaryDto>(items, page, pageSize, total);
    }

    public async Task<SceneDetailDto?> GetSceneDetailAsync(Guid projectId, string commitSha, Guid sceneId, CancellationToken cancellationToken = default)
    {
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return null;

        var scene = await context.Scenes.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sceneId && s.MetadataRunId == meta.Id, cancellationToken);
        if (scene is null) return null;

        var nodes = await context.SceneNodes.AsNoTracking().Where(n => n.SceneId == scene.Id).OrderBy(n => n.NodeOrder).ToListAsync(cancellationToken);
        var nodeIds = nodes.Select(n => n.Id).ToList();
        var refs = await context.SceneNodeReferences.AsNoTracking().Where(r => nodeIds.Contains(r.SceneNodeId)).ToListAsync(cancellationToken);
        var refsByNode = refs.GroupBy(r => r.SceneNodeId).ToDictionary(g => g.Key, g => g.Select(r => new SceneNodeReferenceDto(r.PropertyName, r.ReferenceType, r.TargetPath, r.TargetUid, r.TargetExists)).ToList());
        var conns = await context.SceneConnections.AsNoTracking().Where(c => c.SceneId == scene.Id).OrderBy(c => c.SignalName).ToListAsync(cancellationToken);

        var health = await GetRevisionHealthAsync(projectId, commitSha, cancellationToken);
        var related = health?.Findings.Where(f => string.Equals(f.FilePath, scene.FilePath, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];

        var nodeDtos = nodes.Select(n =>
        {
            var props = string.IsNullOrWhiteSpace(n.PropertiesJson)
                ? new Dictionary<string, string>()
                : JsonSerializer.Deserialize<Dictionary<string, string>>(n.PropertiesJson) ?? new Dictionary<string, string>();
            return new SceneNodeDto(
                n.Id, n.NodePath, n.NodeName, n.NodeType, n.ParentPath, n.Depth, n.NodeOrder, n.ScriptPath,
                n.Groups ?? [], props, refsByNode.GetValueOrDefault(n.Id) ?? [], n.WarningCount);
        }).ToList();

        var summary = new SceneSummaryDto(scene.Id, scene.FilePath, scene.SceneName, scene.FormatVersion, scene.Uid, scene.RootNodeName, scene.RootNodeType, scene.NodeCount, conns.Count, related.Count, scene.ParsedAt);
        var connDtos = conns.Select(c => new SceneConnectionDto(c.Id, c.SignalName, c.FromNodePath, c.ToNodePath, c.MethodName, c.Flags)).ToList();

        return new SceneDetailDto(summary, nodeDtos, connDtos, related);
    }

    public async Task<IReadOnlyList<ScriptSummaryDto>> GetScriptsAsync(Guid projectId, string commitSha, string? search, CancellationToken cancellationToken = default)
    {
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return [];

        var query = context.Scripts.AsNoTracking().Where(s => s.MetadataRunId == meta.Id);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(s => s.FilePath.ToLower().Contains(term) || (s.ClassName != null && s.ClassName.ToLower().Contains(term)));
        }

        var scripts = await query.OrderBy(s => s.FilePath).Take(200).ToListAsync(cancellationToken);
        var ids = scripts.Select(s => s.Id).ToList();
        var symbols = await context.ScriptSymbols.AsNoTracking().Where(x => ids.Contains(x.ScriptId)).OrderBy(x => x.LineNumber).ToListAsync(cancellationToken);
        var symMap = symbols.GroupBy(s => s.ScriptId).ToDictionary(g => g.Key, g => g.Select(x => new ScriptSymbolDto(x.SymbolType, x.Name, x.Signature, x.LineNumber)).ToList());

        return scripts.Select(s => new ScriptSummaryDto(
            s.Id, s.FilePath, s.ClassName, s.ExtendsType, s.LineCount, s.PublicMethodCount, s.SignalCount, s.ExportedPropertyCount,
            symMap.GetValueOrDefault(s.Id) ?? [])).ToList();
    }

    public async Task<PagedResult<ProjectAssetDto>> GetAssetsAsync(
        Guid projectId,
        string commitSha,
        string? assetType,
        string? search,
        bool? onlyOrphans,
        bool? onlyDuplicates,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default,
        Guid? actorId = null,
        string? moduleKey = null,
        string? folderPrefix = null,
        long? minSizeBytes = null,
        long? maxSizeBytes = null,
        int? minWidth = null,
        int? maxWidth = null,
        int? minHeight = null,
        int? maxHeight = null,
        string? sortBy = null)
    {
        var meta = await ResolveLatestMetadataRunAsync(projectId, commitSha, cancellationToken);
        if (meta is null) return new PagedResult<ProjectAssetDto>([], page, pageSize, 0);

        var allAssets = await context.Assets.AsNoTracking().Where(a => a.MetadataRunId == meta.Id).OrderBy(a => a.FilePath).ToListAsync(cancellationToken);
        var deps = await context.Dependencies.AsNoTracking().Where(d => d.MetadataRunId == meta.Id).ToListAsync(cancellationToken);
        var refsByTarget = deps.GroupBy(d => d.TargetPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.SourcePath).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList(), StringComparer.OrdinalIgnoreCase);
        var hashCounts = allAssets.Where(a => a.FileSizeBytes > 0)
            .GroupBy(a => a.FileHash, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var projectRoot = await context.CodeModules.AsNoTracking()
            .Where(m => m.SnapshotId == meta.SnapshotId && m.MetadataRunId == meta.Id && m.ProjectRootPath != null)
            .Select(m => m.ProjectRootPath!)
            .FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

        // Per-file findings count on this revision
        var latestReportId = await context.HealthReports.AsNoTracking()
            .Where(h => h.ProjectId == projectId && h.SnapshotId == meta.SnapshotId)
            .OrderByDescending(h => h.CreatedAt)
            .Select(h => (Guid?)h.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var findingCountsByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (latestReportId.HasValue)
        {
            var findingPaths = await context.HealthIssues.AsNoTracking()
                .Where(i => i.ReportId == latestReportId.Value && i.FilePath != null && !i.IsSuppressed)
                .Select(i => i.FilePath!)
                .ToListAsync(cancellationToken);
            foreach (var fp in findingPaths)
            {
                var norm = fp.Trim().Replace('\\', '/');
                if (norm.StartsWith("res://", StringComparison.OrdinalIgnoreCase)) norm = norm[6..];
                norm = norm.TrimStart('/');
                findingCountsByPath[norm] = findingCountsByPath.GetValueOrDefault(norm) + 1;
            }
        }

        // Security: only project Vault metadata for protected assets the current actor is authorized to read!
        var rawVaultAssets = await context.VaultAssets.AsNoTracking()
            .Where(v => v.ProjectId == projectId && v.DeletedAt == null)
            .ToListAsync(cancellationToken);

        var vaultAssets = new Dictionary<string, VaultAsset>(StringComparer.OrdinalIgnoreCase);
        if (rawVaultAssets.Count > 0)
        {
            HashSet<Guid> grantedAssetIds = [];
            if (actorId.HasValue)
            {
                var nowUtc = DateTimeOffset.UtcNow;
                var granted = await context.VaultAssetPermissions.AsNoTracking()
                    .Where(p => p.SubjectType == "user" && p.SubjectId == actorId.Value && p.RevokedAt == null && (!p.ExpiresAt.HasValue || p.ExpiresAt.Value > nowUtc))
                    .Select(p => p.VaultAssetId)
                    .ToListAsync(cancellationToken);
                grantedAssetIds = [.. granted];
            }

            foreach (var va in rawVaultAssets)
            {
                var visible = !actorId.HasValue
                    || va.Visibility is "public" or "organization" or "project"
                    || va.OwnerUserId == actorId.Value
                    || (va.Visibility == "selected" && grantedAssetIds.Contains(va.Id));
                if (visible)
                    vaultAssets[va.LogicalPath] = va;
            }
        }

        var projected = allAssets.Select(a =>
        {
            var resPath = $"res://{a.FilePath}";
            var usedBy = refsByTarget.GetValueOrDefault(resPath) ?? [];
            var isDup = a.FileSizeBytes > 0 && hashCounts.GetValueOrDefault(a.FileHash) > 1;
            var isOrphan = usedBy.Count == 0 && !a.FileName.Equals("icon.svg", StringComparison.OrdinalIgnoreCase) && !a.FileName.Equals("icon.png", StringComparison.OrdinalIgnoreCase);
            vaultAssets.TryGetValue(resPath, out var va);
            if (va is null) vaultAssets.TryGetValue(a.FilePath, out va);

            int? width = null, height = null;
            if (!string.IsNullOrWhiteSpace(a.DimensionsJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(a.DimensionsJson);
                    if (doc.RootElement.TryGetProperty("width", out var w) && w.TryGetInt32(out var wi)) width = wi;
                    if (doc.RootElement.TryGetProperty("height", out var h) && h.TryGetInt32(out var hi)) height = hi;
                }
                catch (JsonException) { }
            }

            var modKey = CodeModuleProjection.ModuleKeyFor(a.FilePath, projectRoot);
            var fCount = findingCountsByPath.GetValueOrDefault(a.FilePath);

            return new ProjectAssetDto(
                a.Id, a.FilePath, a.FileName, a.AssetType, a.FileSizeBytes, a.MimeType, a.FileHash,
                usedBy.Count, usedBy, isDup, isOrphan, va?.Id, va?.Visibility,
                width, height, modKey, fCount);
        }).AsEnumerable();

        if (!string.IsNullOrWhiteSpace(assetType))
            projected = projected.Where(a => a.AssetType.Equals(assetType.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            projected = projected.Where(a => a.FilePath.Contains(term, StringComparison.OrdinalIgnoreCase) || a.FileName.Contains(term, StringComparison.OrdinalIgnoreCase));
        }
        if (onlyOrphans == true) projected = projected.Where(a => a.IsOrphan);
        if (onlyDuplicates == true) projected = projected.Where(a => a.IsDuplicate);
        if (!string.IsNullOrWhiteSpace(moduleKey))
        {
            var mk = moduleKey.Trim();
            projected = projected.Where(a => string.Equals(a.ModuleKey, mk, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(folderPrefix))
        {
            var fp = folderPrefix.Trim().Replace('\\', '/').Trim('/');
            if (fp.Length > 0)
                projected = projected.Where(a => a.FilePath.StartsWith(fp + "/", StringComparison.OrdinalIgnoreCase) || a.FilePath.Equals(fp, StringComparison.OrdinalIgnoreCase));
        }
        if (minSizeBytes.HasValue) projected = projected.Where(a => a.FileSizeBytes >= minSizeBytes.Value);
        if (maxSizeBytes.HasValue) projected = projected.Where(a => a.FileSizeBytes <= maxSizeBytes.Value);
        if (minWidth.HasValue) projected = projected.Where(a => a.Width.HasValue && a.Width.Value >= minWidth.Value);
        if (maxWidth.HasValue) projected = projected.Where(a => a.Width.HasValue && a.Width.Value <= maxWidth.Value);
        if (minHeight.HasValue) projected = projected.Where(a => a.Height.HasValue && a.Height.Value >= minHeight.Value);
        if (maxHeight.HasValue) projected = projected.Where(a => a.Height.HasValue && a.Height.Value <= maxHeight.Value);

        projected = (sortBy ?? "name").Trim().ToLowerInvariant() switch
        {
            "size" or "size_desc" => projected.OrderByDescending(a => a.FileSizeBytes).ThenBy(a => a.FilePath, StringComparer.OrdinalIgnoreCase),
            "size_asc" => projected.OrderBy(a => a.FileSizeBytes).ThenBy(a => a.FilePath, StringComparer.OrdinalIgnoreCase),
            "usage" or "usage_desc" => projected.OrderByDescending(a => a.UsageCount).ThenBy(a => a.FilePath, StringComparer.OrdinalIgnoreCase),
            "usage_asc" => projected.OrderBy(a => a.UsageCount).ThenBy(a => a.FilePath, StringComparer.OrdinalIgnoreCase),
            _ => projected.OrderBy(a => a.FilePath, StringComparer.OrdinalIgnoreCase)
        };

        var list = projected.ToList();
        var paged = list.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return new PagedResult<ProjectAssetDto>(paged, page, pageSize, list.Count);
    }

    public async Task<FeatureGraphDto?> GetFeatureGraphAsync(Guid projectId, string? commitSha, string moduleKey,
        int filePage, string? focusNodeKey, int relationshipPage, CancellationToken cancellationToken = default)
    {
        const int filePageSize = 50, relationshipPageSize = 50;
        filePage = Math.Clamp(filePage, 1, int.MaxValue / filePageSize);
        relationshipPage = Math.Clamp(relationshipPage, 1, int.MaxValue / relationshipPageSize);
        var snap = await ResolveSnapshotAsync(projectId, commitSha, cancellationToken);
        if (snap is null) return null;
        var meta = await ResolveLatestMetadataRunAsync(projectId, snap.CommitHash, cancellationToken);
        if (meta is null || snap.Id != meta.SnapshotId) return null;
        var module = await context.CodeModules.AsNoTracking().FirstOrDefaultAsync(m => m.MetadataRunId == meta.Id && m.ModuleKey == moduleKey, cancellationToken);
        if (module is null) return null;
        var graph = await context.DependencyGraphSnapshots.AsNoTracking()
            .Where(g => g.ProjectId == projectId && g.SnapshotId == snap.Id)
            .OrderByDescending(g => g.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (graph is null) return null;
        var nodeQuery = context.DependencyGraphNodes.AsNoTracking().Where(n => n.GraphSnapshotId == graph.Id);
        var keys = new List<string>(filePageSize);
        var total = 0;
        // Only stream identity/path columns. Keep one page in memory; never take a global graph sample.
        await foreach (var n in nodeQuery.OrderBy(n => n.NodeKey).Select(n => new { n.NodeKey, n.FilePath })
            .AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            if (n.FilePath is null || CodeModuleProjection.ModuleKeyFor(n.FilePath, module.ProjectRootPath) != moduleKey) continue;
            if (total >= (filePage - 1) * filePageSize && keys.Count < filePageSize) keys.Add(n.NodeKey);
            total++;
        }
        var files = await nodeQuery.Where(n => keys.Contains(n.NodeKey)).OrderBy(n => n.NodeKey).ToListAsync(cancellationToken);
        // A focus is valid only on the current module page. No cross-scope arbitrary key.
        var focus = files.FirstOrDefault(n => n.NodeKey == focusNodeKey) ?? files.FirstOrDefault(n => n.NodeType == "script") ?? files.FirstOrDefault();
        var edges = new List<DependencyGraphEdge>();
        var related = new List<DependencyGraphNode>();
        var relationshipCount = 0;
        if (focus is not null)
        {
            var query = context.DependencyGraphEdges.AsNoTracking().Where(e => e.GraphSnapshotId == graph.Id &&
                (e.SourceNodeKey == focus.NodeKey || e.TargetNodeKey == focus.NodeKey));
            relationshipCount = await query.CountAsync(cancellationToken);
            edges = await query.OrderBy(e => e.SourceNodeKey).ThenBy(e => e.TargetNodeKey).ThenBy(e => e.Relation).ThenBy(e => e.Id)
                .Skip((relationshipPage - 1) * relationshipPageSize).Take(relationshipPageSize).ToListAsync(cancellationToken);
            var relatedKeys = edges.SelectMany(e => new[] { e.SourceNodeKey, e.TargetNodeKey }).Distinct().ToArray();
            related = await nodeQuery.Where(n => relatedKeys.Contains(n.NodeKey)).ToListAsync(cancellationToken);
        }
        return new FeatureGraphDto(snap.CommitHash, moduleKey, filePage, filePageSize, total, focus?.NodeKey,
            relationshipPage, relationshipPageSize, relationshipCount, files.Select(ToFeatureNode).ToList(),
            related.Concat(files).DistinctBy(n => n.NodeKey).Select(ToFeatureNode).ToList(),
            edges.Select(e => new GraphEdgeItemDto(e.SourceNodeKey, e.TargetNodeKey, e.Relation, e.Weight)).ToList());
    }

    private static GraphNodeItemDto ToFeatureNode(DependencyGraphNode n)
    {
        int incoming = 0, outgoing = 0;
        bool missing = false, cycle = false;
        if (!string.IsNullOrWhiteSpace(n.MetricsJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(n.MetricsJson);
                if (doc.RootElement.TryGetProperty("inDegree", out var i)) incoming = i.GetInt32();
                if (doc.RootElement.TryGetProperty("outDegree", out var o)) outgoing = o.GetInt32();
                if (doc.RootElement.TryGetProperty("isMissing", out var m)) missing = m.GetBoolean();
                if (doc.RootElement.TryGetProperty("inCycle", out var c)) cycle = c.GetBoolean();
            }
            catch (JsonException) { }
        }
        return new GraphNodeItemDto(n.NodeKey, n.NodeType, n.FilePath ?? n.NodeKey, n.Label, incoming, outgoing, missing, cycle);
    }

    public async Task<BoundedDependencyGraphDto?> GetDependencyGraphAsync(
        Guid projectId, string? commitSha, string? nodeType, string? search, string? rootNodeKey, int depth, bool impactMode, CancellationToken cancellationToken = default)
    {
        var snap = await ResolveSnapshotAsync(projectId, commitSha, cancellationToken);
        if (snap is null) return null;

        var graphSnap = await context.DependencyGraphSnapshots.AsNoTracking()
            .Where(g => g.ProjectId == projectId && g.SnapshotId == snap.Id)
            .OrderByDescending(g => g.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (graphSnap is null) return null;

        var allNodes = await context.DependencyGraphNodes.AsNoTracking()
            .Where(n => n.GraphSnapshotId == graphSnap.Id)
            .OrderBy(n => n.NodeKey)
            .ToListAsync(cancellationToken);
        var allEdges = await context.DependencyGraphEdges.AsNoTracking()
            .Where(e => e.GraphSnapshotId == graphSnap.Id)
            .OrderBy(e => e.SourceNodeKey).ThenBy(e => e.TargetNodeKey)
            .ToListAsync(cancellationToken);

        var maxDepth = Math.Clamp(depth <= 0 ? 3 : depth, 1, 6);
        const int maxReturnNodes = 150;

        HashSet<string>? selectedKeys = null;
        var impactedKeys = new List<string>();

        if (!string.IsNullOrWhiteSpace(rootNodeKey))
        {
            selectedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rootNodeKey };
            var frontier = new Queue<(string Key, int Dist)>();
            frontier.Enqueue((rootNodeKey, 0));

            while (frontier.Count > 0 && selectedKeys.Count < maxReturnNodes)
            {
                var (curr, dist) = frontier.Dequeue();
                if (dist >= maxDepth) continue;
                var neighbors = impactMode
                    ? allEdges.Where(e => e.TargetNodeKey.Equals(curr, StringComparison.OrdinalIgnoreCase)).Select(e => e.SourceNodeKey)
                    : allEdges.Where(e => e.SourceNodeKey.Equals(curr, StringComparison.OrdinalIgnoreCase)).Select(e => e.TargetNodeKey)
                        .Concat(allEdges.Where(e => e.TargetNodeKey.Equals(curr, StringComparison.OrdinalIgnoreCase)).Select(e => e.SourceNodeKey));

                foreach (var next in neighbors)
                {
                    if (selectedKeys.Add(next))
                    {
                        if (impactMode) impactedKeys.Add(next);
                        frontier.Enqueue((next, dist + 1));
                    }
                }
            }
        }

        var filteredNodes = allNodes.AsEnumerable();
        if (selectedKeys is not null)
            filteredNodes = filteredNodes.Where(n => selectedKeys.Contains(n.NodeKey));
        if (!string.IsNullOrWhiteSpace(nodeType))
            filteredNodes = filteredNodes.Where(n => n.NodeType.Equals(nodeType.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            filteredNodes = filteredNodes.Where(n => n.Label.Contains(term, StringComparison.OrdinalIgnoreCase) || (n.FilePath != null && n.FilePath.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        var nodeList = filteredNodes.Take(maxReturnNodes).ToList();
        var truncated = allNodes.Count > nodeList.Count;
        var visibleKeys = new HashSet<string>(nodeList.Select(n => n.NodeKey), StringComparer.OrdinalIgnoreCase);

        var nodeDtos = nodeList.Select(n =>
        {
            int inDeg = 0, outDeg = 0;
            bool isMissing = false, inCycle = false;
            if (!string.IsNullOrWhiteSpace(n.MetricsJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(n.MetricsJson);
                    if (doc.RootElement.TryGetProperty("inDegree", out var i)) inDeg = i.GetInt32();
                    if (doc.RootElement.TryGetProperty("outDegree", out var o)) outDeg = o.GetInt32();
                    if (doc.RootElement.TryGetProperty("isMissing", out var m)) isMissing = m.GetBoolean();
                    if (doc.RootElement.TryGetProperty("inCycle", out var c)) inCycle = c.GetBoolean();
                }
                catch (JsonException) { }
            }
            return new GraphNodeItemDto(n.NodeKey, n.NodeType, n.FilePath ?? n.NodeKey, n.Label, inDeg, outDeg, isMissing, inCycle);
        }).ToList();

        var edgeDtos = allEdges
            .Where(e => visibleKeys.Contains(e.SourceNodeKey) && visibleKeys.Contains(e.TargetNodeKey))
            .Select(e => new GraphEdgeItemDto(e.SourceNodeKey, e.TargetNodeKey, e.Relation, e.Weight))
            .ToList();

        return new BoundedDependencyGraphDto(
            graphSnap.Id, snap.CommitHash, graphSnap.GraphHash,
            graphSnap.NodeCount, graphSnap.EdgeCount, graphSnap.CycleCount,
            truncated, rootNodeKey, impactMode, nodeDtos, edgeDtos, impactedKeys);
    }

    public async Task<RevisionHealthDto?> GetRevisionHealthAsync(Guid projectId, string? commitSha, CancellationToken cancellationToken = default)
    {
        var snap = await ResolveSnapshotAsync(projectId, commitSha, cancellationToken);
        if (snap is null) return null;

        var report = await context.HealthReports.AsNoTracking()
            .Where(r => r.ProjectId == projectId && r.SnapshotId == snap.Id)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (report is null) return null;

        var run = await context.AnalysisRuns.AsNoTracking().FirstOrDefaultAsync(a => a.Id == report.AnalysisRunId, cancellationToken);
        var issues = await context.HealthIssues.AsNoTracking().Where(i => i.ReportId == report.Id).ToListAsync(cancellationToken);
        var states = await context.FindingStates.AsNoTracking()
            .Where(f => f.ProjectId == projectId)
            .ToDictionaryAsync(f => f.StableFindingKey, StringComparer.Ordinal, cancellationToken);

        int structScore = report.Score, depScore = report.Score, assetScore = report.Score, secScore = report.Score, maintScore = report.Score;
        int? reparsedFileCount = null, reusedFileCount = null;
        double? parseDurationMs = null;
        string? fallbackReason = null;
        if (!string.IsNullOrWhiteSpace(report.SummaryJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(report.SummaryJson);
                if (doc.RootElement.TryGetProperty("categories", out var cat))
                {
                    if (cat.TryGetProperty("structure", out var s)) structScore = s.GetInt32();
                    if (cat.TryGetProperty("dependency", out var d)) depScore = d.GetInt32();
                    if (cat.TryGetProperty("asset", out var a)) assetScore = a.GetInt32();
                    if (cat.TryGetProperty("security", out var sec)) secScore = sec.GetInt32();
                    if (cat.TryGetProperty("maintainability", out var m)) maintScore = m.GetInt32();
                }
                if (doc.RootElement.TryGetProperty("reparsedFileCount", out var rf) && rf.ValueKind == JsonValueKind.Number) reparsedFileCount = rf.GetInt32();
                if (doc.RootElement.TryGetProperty("reusedFileCount", out var ru) && ru.ValueKind == JsonValueKind.Number) reusedFileCount = ru.GetInt32();
                if (doc.RootElement.TryGetProperty("parseDurationMs", out var pd) && pd.ValueKind == JsonValueKind.Number) parseDurationMs = pd.GetDouble();
                if (doc.RootElement.TryGetProperty("fallbackReason", out var fb) && fb.ValueKind == JsonValueKind.String) fallbackReason = fb.GetString();
            }
            catch (JsonException) { }
        }

        var findingDtos = issues.Select(i =>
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
            states.TryGetValue(stableKey, out var st);
            return new HealthFindingItemDto(
                i.Id, stableKey, i.IssueType, category, i.Severity, i.FilePath, i.NodePath, i.Message, recommendation,
                i.IsSuppressed, st is not null ? FindingState.ToApiString(st.Status) : "open", st?.Priority ?? (i.Severity == "critical" ? "high" : "medium"),
                st?.AssigneeUserId, st?.DueDate, i.CreatedAt);
        }).ToList();

        return new RevisionHealthDto(
            report.Id, snap.CommitHash, report.Score, structScore, depScore, assetScore, secScore, maintScore,
            report.TotalIssues, report.CriticalCount, report.WarningCount, report.InfoCount,
            run?.ParserVersion ?? "unknown",
            run?.RuleSetVersion ?? "unknown",
            run?.AnalysisProfileKey ?? "current-default-v1",
            run?.ExecutionMode ?? "full",
            report.CreatedAt, findingDtos,
            reparsedFileCount, reusedFileCount, parseDurationMs, fallbackReason);
    }

    public async Task<RevisionComparisonDto?> CompareRevisionsAsync(
        Guid projectId, string baseCommitSha, string headCommitSha, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var baseSnap = await ResolveSnapshotAsync(projectId, baseCommitSha, cancellationToken);
        var headSnap = await ResolveSnapshotAsync(projectId, headCommitSha, cancellationToken);
        if (baseSnap is null || headSnap is null) return null;

        var baseMeta = await context.MetadataRuns.AsNoTracking().Where(m => m.ProjectId == projectId && m.SnapshotId == baseSnap.Id).OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        var headMeta = await context.MetadataRuns.AsNoTracking().Where(m => m.ProjectId == projectId && m.SnapshotId == headSnap.Id).OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(cancellationToken);

        var baseHealth = await GetRevisionHealthAsync(projectId, baseSnap.CommitHash, cancellationToken);
        var headHealth = await GetRevisionHealthAsync(projectId, headSnap.CommitHash, cancellationToken);

        var sceneDiffs = new List<SceneDiffEntryDto>();
        var addedFiles = new List<string>();
        var removedFiles = new List<string>();
        var addedDeps = new List<string>();
        var removedDeps = new List<string>();

        if (baseMeta is not null && headMeta is not null)
        {
            var baseScenes = await context.Scenes.AsNoTracking().Where(s => s.MetadataRunId == baseMeta.Id).ToDictionaryAsync(s => s.FilePath, StringComparer.OrdinalIgnoreCase, cancellationToken);
            var headScenes = await context.Scenes.AsNoTracking().Where(s => s.MetadataRunId == headMeta.Id).ToDictionaryAsync(s => s.FilePath, StringComparer.OrdinalIgnoreCase, cancellationToken);

            var allScenePaths = baseScenes.Keys.Union(headScenes.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.Ordinal);
            foreach (var sp in allScenePaths)
            {
                var inBase = baseScenes.TryGetValue(sp, out var bs);
                var inHead = headScenes.TryGetValue(sp, out var hs);
                if (!inBase && inHead)
                {
                    addedFiles.Add(sp);
                    var hNodes = await context.SceneNodes.AsNoTracking().Where(n => n.SceneId == hs!.Id).Select(n => n.NodePath).ToListAsync(cancellationToken);
                    sceneDiffs.Add(new(sp, "added", hNodes, [], [], [], []));
                }
                else if (inBase && !inHead)
                {
                    removedFiles.Add(sp);
                    var bNodes = await context.SceneNodes.AsNoTracking().Where(n => n.SceneId == bs!.Id).Select(n => n.NodePath).ToListAsync(cancellationToken);
                    sceneDiffs.Add(new(sp, "removed", [], bNodes, [], [], []));
                }
                else if (inBase && inHead && bs!.FileHash != hs!.FileHash)
                {
                    var bNodes = await context.SceneNodes.AsNoTracking().Where(n => n.SceneId == bs.Id).ToDictionaryAsync(n => n.NodePath, StringComparer.Ordinal, cancellationToken);
                    var hNodes = await context.SceneNodes.AsNoTracking().Where(n => n.SceneId == hs.Id).ToDictionaryAsync(n => n.NodePath, StringComparer.Ordinal, cancellationToken);
                    var addN = hNodes.Keys.Except(bNodes.Keys, StringComparer.Ordinal).OrderBy(x => x).ToList();
                    var remN = bNodes.Keys.Except(hNodes.Keys, StringComparer.Ordinal).OrderBy(x => x).ToList();
                    var modN = hNodes.Keys.Intersect(bNodes.Keys, StringComparer.Ordinal)
                        .Where(k => hNodes[k].NodeType != bNodes[k].NodeType || hNodes[k].ScriptPath != bNodes[k].ScriptPath || hNodes[k].PropertiesJson != bNodes[k].PropertiesJson)
                        .OrderBy(x => x).ToList();

                    var bConns = (await context.SceneConnections.AsNoTracking().Where(c => c.SceneId == bs.Id).ToListAsync(cancellationToken))
                        .Select(c => $"{c.FromNodePath}.{c.SignalName}->{c.ToNodePath}.{c.MethodName}").ToHashSet(StringComparer.Ordinal);
                    var hConns = (await context.SceneConnections.AsNoTracking().Where(c => c.SceneId == hs.Id).ToListAsync(cancellationToken))
                        .Select(c => $"{c.FromNodePath}.{c.SignalName}->{c.ToNodePath}.{c.MethodName}").ToHashSet(StringComparer.Ordinal);

                    sceneDiffs.Add(new(sp, "modified", addN, remN, modN, hConns.Except(bConns).OrderBy(x => x).ToList(), bConns.Except(hConns).OrderBy(x => x).ToList()));
                }
            }

            var bDepSet = (await context.Dependencies.AsNoTracking().Where(d => d.MetadataRunId == baseMeta.Id).ToListAsync(cancellationToken))
                .Select(d => $"{d.SourcePath} --{d.Relation}--> {d.TargetPath}").ToHashSet(StringComparer.Ordinal);
            var hDepSet = (await context.Dependencies.AsNoTracking().Where(d => d.MetadataRunId == headMeta.Id).ToListAsync(cancellationToken))
                .Select(d => $"{d.SourcePath} --{d.Relation}--> {d.TargetPath}").ToHashSet(StringComparer.Ordinal);
            addedDeps = hDepSet.Except(bDepSet).OrderBy(x => x).Take(200).ToList();
            removedDeps = bDepSet.Except(hDepSet).OrderBy(x => x).Take(200).ToList();
        }

        var baseKeys = (baseHealth?.Findings ?? []).ToDictionary(f => f.StableFindingKey, StringComparer.Ordinal);
        var headKeys = (headHealth?.Findings ?? []).ToDictionary(f => f.StableFindingKey, StringComparer.Ordinal);
        var newFindings = headKeys.Where(kv => !baseKeys.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();
        var resolvedFindings = baseKeys.Where(kv => !headKeys.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();

        var existingDiff = await context.SceneDiffs
            .FirstOrDefaultAsync(
                d => d.RepositoryId == baseSnap.RepositoryId &&
                     d.BaseCommit == baseSnap.CommitHash &&
                     d.HeadCommit == headSnap.CommitHash &&
                     d.ScenePath == "*",
                cancellationToken);

        var baseRuleSet = baseHealth?.RuleSetVersion;
        var headRuleSet = headHealth?.RuleSetVersion;
        var baseParser = baseHealth?.ParserVersion;
        var headParser = headHealth?.ParserVersion;
        var hasBothHealth = baseHealth is not null && headHealth is not null;
        var ruleSetCompatible = hasBothHealth &&
            string.Equals(baseRuleSet, headRuleSet, StringComparison.OrdinalIgnoreCase);
        string? compatibilityWarning = null;
        if (!hasBothHealth)
        {
            compatibilityWarning = "One or both revisions have not completed deterministic health evaluation; Health Score delta is unavailable.";
        }
        else if (!ruleSetCompatible)
        {
            compatibilityWarning = $"Incompatible health rule-set versions ({baseRuleSet ?? "unknown"} vs {headRuleSet ?? "unknown"}); Health Score and finding deltas may reflect rule changes rather than code fixes.";
        }

        var diffRecord = existingDiff ?? SceneDiff.Create(baseSnap.RepositoryId, baseSnap.CommitHash, headSnap.CommitHash, "*", now);
        var dto = new RevisionComparisonDto(
            diffRecord.Id,
            baseSnap.CommitHash,
            headSnap.CommitHash,
            baseHealth?.OverallScore,
            headHealth?.OverallScore,
            hasBothHealth ? headHealth!.OverallScore - baseHealth!.OverallScore : 0,
            sceneDiffs,
            addedFiles,
            removedFiles,
            addedDeps,
            removedDeps,
            newFindings,
            resolvedFindings,
            now,
            baseRuleSet,
            headRuleSet,
            baseParser,
            headParser,
            ruleSetCompatible,
            compatibilityWarning);

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(dto);
        if (objectStorage is not null)
        {
            var objectKey = $"comparisons/{projectId:N}/{diffRecord.Id:N}.json";
            await using var stream = new MemoryStream(jsonBytes);
            await objectStorage.PutObjectAsync(objectKey, stream, "application/json", cancellationToken);
            diffRecord.MarkAsReady(objectKey);
        }
        else
        {
            diffRecord.MarkAsReady($"inline://{diffRecord.Id:N}");
        }
        if (existingDiff is null)
        {
            await context.SceneDiffs.AddAsync(diffRecord, cancellationToken);
        }
        return dto;
    }

    public async Task<RevisionComparisonDto?> GetComparisonByIdAsync(Guid projectId, Guid comparisonId, CancellationToken cancellationToken = default)
    {
        var repo = await context.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, cancellationToken);
        if (repo is null) return null;
        var record = await context.SceneDiffs.AsNoTracking().FirstOrDefaultAsync(d => d.Id == comparisonId && d.RepositoryId == repo.Id, cancellationToken);
        if (record is null || string.IsNullOrWhiteSpace(record.DiffJsonPath)) return null;
        if (record.DiffJsonPath.TrimStart().StartsWith('{'))
            return JsonSerializer.Deserialize<RevisionComparisonDto>(record.DiffJsonPath);
        if (objectStorage is null) return null;
        var bytes = await objectStorage.GetObjectBytesAsync(record.DiffJsonPath, cancellationToken);
        return bytes is null ? null : JsonSerializer.Deserialize<RevisionComparisonDto>(bytes);
    }

    public async Task<PagedResult<SearchResultItemDto>> SearchAuthorizedAsync(
        Guid userId, string query, Guid? projectId, string? entityType, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        // Enforce tenant authorization INSIDE the SQL query before pagination (AC-FR-15-01)
        var allowedProjectIds = await (
            from pm in context.ProjectMembers.AsNoTracking()
            join om in context.OrganizationMembers.AsNoTracking() on new { pm.OrganizationId, pm.UserId } equals new { om.OrganizationId, om.UserId }
            join p in context.Projects.AsNoTracking() on pm.ProjectId equals p.Id
            where pm.UserId == userId && pm.Status == MembershipStatus.Active && om.Status == MembershipStatus.Active &&
                  p.DeletedAt == null && p.Status != ProjectStatus.Deleted && p.Status != ProjectStatus.Deleting
            select pm.ProjectId
        ).Distinct().ToListAsync(cancellationToken);

        if (projectId.HasValue)
        {
            if (!allowedProjectIds.Contains(projectId.Value))
                return new PagedResult<SearchResultItemDto>([], page, pageSize, 0);
            allowedProjectIds = [projectId.Value];
        }

        if (allowedProjectIds.Count == 0)
            return new PagedResult<SearchResultItemDto>([], page, pageSize, 0);

        var projectMeta = await context.Projects.AsNoTracking()
            .Where(p => allowedProjectIds.Contains(p.Id))
            .Select(p => new { p.Id, p.OrganizationId, p.Name })
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        var term = query.Trim().ToLowerInvariant();
        var normalizedType = string.IsNullOrWhiteSpace(entityType) ? null : entityType.Trim().ToLowerInvariant();

        static string BuildRouteHint(Guid orgId, Guid projId, string type, string? path, string title)
        {
            var prefix = $"/organizations/{orgId}/projects/{projId}";
            return type switch
            {
                "work_item" => $"{prefix}/work?item={Uri.EscapeDataString(path ?? title)}",
                "finding" => string.IsNullOrWhiteSpace(path)
                    ? $"{prefix}/findings"
                    : $"{prefix}/findings?search={Uri.EscapeDataString(path)}",
                "scene" => string.IsNullOrWhiteSpace(path)
                    ? $"{prefix}/scenes"
                    : $"{prefix}/scenes?path={Uri.EscapeDataString(path)}",
                "script" => string.IsNullOrWhiteSpace(path)
                    ? $"{prefix}/repository"
                    : $"{prefix}/repository?path={Uri.EscapeDataString(path)}",
                "asset" => string.IsNullOrWhiteSpace(path)
                    ? $"{prefix}/assets"
                    : $"{prefix}/assets?path={Uri.EscapeDataString(path)}",
                _ => prefix
            };
        }

        if (string.Equals(normalizedType, "work_item", StringComparison.Ordinal))
        {
            var wiQuery = context.WorkItems.AsNoTracking()
                .Where(w => allowedProjectIds.Contains(w.ProjectId) &&
                    (w.Key.ToLower().Contains(term) || w.Title.ToLower().Contains(term)));
            var wiTotal = await wiQuery.CountAsync(cancellationToken);
            var wiRows = await wiQuery.OrderByDescending(w => w.UpdatedAt)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(w => new { w.Id, w.ProjectId, w.Key, w.Title, w.Status, w.UpdatedAt })
                .ToListAsync(cancellationToken);
            var wiItems = wiRows.Select(w =>
            {
                var pm = projectMeta.GetValueOrDefault(w.ProjectId);
                return new SearchResultItemDto(
                    w.Id, w.ProjectId, "work_item", w.Id,
                    $"{w.Key} · {w.Title}", w.Status.ToString(), w.Key, w.UpdatedAt,
                    pm?.OrganizationId, pm?.Name,
                    pm is null ? null : BuildRouteHint(pm.OrganizationId, w.ProjectId, "work_item", w.Key, w.Key));
            }).ToList();
            return new PagedResult<SearchResultItemDto>(wiItems, page, pageSize, wiTotal);
        }

        var docQuery = context.SearchDocuments.AsNoTracking()
            .Where(d => allowedProjectIds.Contains(d.ProjectId) &&
                (d.Title.ToLower().Contains(term) ||
                 (d.Path != null && d.Path.ToLower().Contains(term)) ||
                 (d.Subtitle != null && d.Subtitle.ToLower().Contains(term)) ||
                 (d.Content != null && d.Content.ToLower().Contains(term))));

        if (normalizedType is not null)
            docQuery = docQuery.Where(d => d.EntityType == normalizedType);

        var total = await docQuery.CountAsync(cancellationToken);
        var rawDocs = await docQuery.OrderByDescending(d => d.UpdatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(d => new { d.Id, d.ProjectId, d.EntityType, d.EntityId, d.Title, d.Subtitle, d.Path, d.UpdatedAt })
            .ToListAsync(cancellationToken);

        var items = rawDocs.Select(d =>
        {
            var pm = projectMeta.GetValueOrDefault(d.ProjectId);
            return new SearchResultItemDto(
                d.Id, d.ProjectId, d.EntityType, d.EntityId, d.Title, d.Subtitle, d.Path, d.UpdatedAt,
                pm?.OrganizationId, pm?.Name,
                pm is null ? null : BuildRouteHint(pm.OrganizationId, d.ProjectId, d.EntityType, d.Path, d.Title));
        }).ToList();

        // Include matching Work Items on page 1 when no specific entityType filter is active.
        if (normalizedType is null && page == 1 && items.Count < pageSize)
        {
            var remaining = Math.Min(5, pageSize - items.Count);
            var wiMatches = await context.WorkItems.AsNoTracking()
                .Where(w => allowedProjectIds.Contains(w.ProjectId) &&
                    (w.Key.ToLower().Contains(term) || w.Title.ToLower().Contains(term)))
                .OrderByDescending(w => w.UpdatedAt)
                .Take(remaining)
                .Select(w => new { w.Id, w.ProjectId, w.Key, w.Title, w.Status, w.UpdatedAt })
                .ToListAsync(cancellationToken);
            total += wiMatches.Count;
            foreach (var w in wiMatches)
            {
                var pm = projectMeta.GetValueOrDefault(w.ProjectId);
                items.Add(new SearchResultItemDto(
                    w.Id, w.ProjectId, "work_item", w.Id,
                    $"{w.Key} · {w.Title}", w.Status.ToString(), w.Key, w.UpdatedAt,
                    pm?.OrganizationId, pm?.Name,
                    pm is null ? null : BuildRouteHint(pm.OrganizationId, w.ProjectId, "work_item", w.Key, w.Key)));
            }
        }

        return new PagedResult<SearchResultItemDto>(items, page, pageSize, total);
    }

    private async Task<Domain.Entities.Repo.RepositorySnapshot?> ResolveSnapshotAsync(Guid projectId, string? commitSha, CancellationToken ct)
    {
        var repo = await context.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
        if (repo is null) return null;

        if (string.IsNullOrWhiteSpace(commitSha) || commitSha.Equals("latest", StringComparison.OrdinalIgnoreCase))
        {
            return await context.RepositorySnapshots.AsNoTracking()
                .Where(s => s.RepositoryId == repo.Id)
                .OrderByDescending(s => s.CreatedAt)
                .FirstOrDefaultAsync(ct);
        }

        var normalized = commitSha.Trim();
        return await context.RepositorySnapshots.AsNoTracking()
            .Where(s => s.RepositoryId == repo.Id && (s.CommitHash == normalized || s.CommitHash.StartsWith(normalized)))
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    private async Task<MetadataRun?> ResolveLatestMetadataRunAsync(Guid projectId, string? commitSha, CancellationToken ct)
    {
        var snap = await ResolveSnapshotAsync(projectId, commitSha, ct);
        if (snap is null) return null;
        return await context.MetadataRuns.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.SnapshotId == snap.Id)
            .OrderByDescending(m => m.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }
}
