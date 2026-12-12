using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Enums;

namespace GodForge.Application.Features.Delivery.Services;

/// <summary>
/// Deterministic O(V + E) Critical Path Method (CPM) engine operating strictly on
/// work-item blocking dependencies (WorkItemDependencyType.Blocks).
/// Never converts story points into days, never double-counts parent aggregates,
/// never conflates source-code dependencies with task scheduling, and explicitly
/// discloses theoretical lower-bound scheduling without resource leveling.
/// </summary>
public static class CriticalPathCalculator
{
    public const string MethodologyDisclosureKey = "theoretical_cpm_lower_bound_without_resource_leveling";

    public sealed record TaskDependencyGraphNodeDto(
        Guid WorkItemId,
        string Key,
        string Title,
        string Type,
        string Status,
        string Priority,
        Guid? AssigneeUserId,
        string? AssigneeDisplayName,
        Guid? MilestoneId,
        string? MilestoneTitle,
        DateOnly? StartDate,
        DateOnly? DueDate,
        decimal? DurationDays,
        string DurationSource,
        bool HasDuration,
        bool IsBlocked,
        decimal? EarliestStartDay,
        decimal? EarliestFinishDay,
        decimal? LatestStartDay,
        decimal? LatestFinishDay,
        decimal? TotalFloatDays,
        decimal? FreeFloatDays,
        bool IsCritical,
        DateOnly? ProjectedStartDate,
        DateOnly? ProjectedFinishDate,
        int UpstreamBlockerCount,
        int DownstreamDependentCount,
        IReadOnlyList<Guid> AffectedMilestoneIds);

    public sealed record TaskDependencyGraphEdgeDto(
        Guid DependencyId,
        Guid SourceWorkItemId,
        string SourceKey,
        Guid TargetWorkItemId,
        string TargetKey,
        string RelationType,
        bool IsBlocking,
        bool IsCriticalEdge);

    public sealed record MilestoneScheduleSummaryDto(
        Guid MilestoneId,
        string Title,
        DateOnly? TargetDate,
        DateOnly? ProjectedFinishDate,
        decimal? ProjectedFinishDay,
        int? SlipDays,
        bool IsAtRisk,
        IReadOnlyList<string> CriticalWorkItemKeys);

    public sealed record TaskDependencyGraphDto(
        string CpmStatus,
        bool IsCpmReliable,
        string MethodologyDisclosure,
        DateOnly ScheduleAnchorDate,
        decimal? ProjectMinimumDurationDays,
        DateOnly? ProjectedProjectFinishDate,
        int TotalActiveNodes,
        int NodesWithDuration,
        int NodesMissingDuration,
        int DeduplicatedParentCount,
        int ExcludedCancelledCount,
        bool HasCycle,
        IReadOnlyList<string> CycleWorkItemKeys,
        IReadOnlyList<IReadOnlyList<string>> CriticalPaths,
        IReadOnlyList<TaskDependencyGraphNodeDto> Nodes,
        IReadOnlyList<TaskDependencyGraphEdgeDto> Edges,
        IReadOnlyList<MilestoneScheduleSummaryDto> MilestoneSchedules);

    public sealed record ScheduleImpactMilestoneDeltaDto(
        Guid MilestoneId,
        string Title,
        DateOnly? TargetDate,
        DateOnly? BaselineProjectedFinishDate,
        DateOnly? SimulatedProjectedFinishDate,
        int? SlipDeltaDays,
        bool BreachesTargetDate);

    public sealed record ScheduleImpactPreviewDto(
        string WorkItemKey,
        decimal BaselineDurationDays,
        decimal SimulatedDurationDays,
        decimal DelayDays,
        bool WasCritical,
        bool BecomesCritical,
        decimal? BaselineProjectDurationDays,
        decimal? SimulatedProjectDurationDays,
        decimal ProjectDurationDeltaDays,
        DateOnly? BaselineProjectFinishDate,
        DateOnly? SimulatedProjectFinishDate,
        IReadOnlyList<string> AffectedDownstreamKeys,
        IReadOnlyList<ScheduleImpactMilestoneDeltaDto> ImpactedMilestones,
        string MethodologyDisclosure);

    public static (decimal? DurationDays, string Source) ResolveDurationDays(WorkItem item)
    {
        if (item.EstimatedDurationDays.HasValue && item.EstimatedDurationDays.Value >= 0m)
            return (Math.Round(item.EstimatedDurationDays.Value, 2), "explicit_duration_days");

        if (item.StartDate.HasValue && item.DueDate.HasValue && item.DueDate.Value >= item.StartDate.Value)
        {
            var spanDays = (item.DueDate.Value.DayNumber - item.StartDate.Value.DayNumber) + 1;
            return (spanDays, "date_span");
        }

        if (item.EstimatedEffort is > 0m)
        {
            if (string.Equals(item.EstimationUnit, "days", StringComparison.OrdinalIgnoreCase))
                return (Math.Round(item.EstimatedEffort.Value, 2), "effort_days");
            if (string.Equals(item.EstimationUnit, "hours", StringComparison.OrdinalIgnoreCase))
                return (Math.Round(item.EstimatedEffort.Value / 8m, 2), "effort_hours_8h_day");
        }

        // Story points ("points") and "count" are NEVER treated as calendar duration days.
        return (null, "missing");
    }

    public static TaskDependencyGraphDto Compute(
        IReadOnlyList<WorkItem> allWorkItems,
        IReadOnlyList<WorkItemDependency> allDependencies,
        IReadOnlyList<Milestone> milestones,
        DateOnly scheduleAnchorDate,
        IReadOnlyDictionary<Guid, string>? userDisplayNames = null,
        IReadOnlyDictionary<Guid, decimal>? durationOverrides = null)
    {
        userDisplayNames ??= new Dictionary<Guid, string>();
        var milestoneById = milestones.ToDictionary(m => m.Id);

        var excludedCancelled = allWorkItems.Count(w => w.Status == WorkItemStatus.Cancelled);
        var activeItems = allWorkItems.Where(w => w.Status != WorkItemStatus.Cancelled).ToList();

        // Deduplicate parent aggregate items that have active children to avoid double counting.
        var parentIdsWithChildren = activeItems
            .Where(w => w.ParentWorkItemId.HasValue)
            .Select(w => w.ParentWorkItemId!.Value)
            .ToHashSet();

        var leafItems = new List<WorkItem>(activeItems.Count);
        var deduplicatedParents = 0;
        foreach (var item in activeItems.OrderBy(w => w.SequenceNumber))
        {
            if (parentIdsWithChildren.Contains(item.Id))
            {
                deduplicatedParents++;
                continue;
            }
            leafItems.Add(item);
        }

        var itemById = leafItems.ToDictionary(w => w.Id);
        var allItemById = activeItems.ToDictionary(w => w.Id);

        // Separate blocking dependencies (used in CPM) from non-blocking relations (visualized only).
        var blockingEdges = new List<WorkItemDependency>();
        var visibleEdges = new List<WorkItemDependency>();
        var outgoing = leafItems.ToDictionary(w => w.Id, _ => new List<Guid>());
        var incoming = leafItems.ToDictionary(w => w.Id, _ => new List<Guid>());

        foreach (var dep in allDependencies)
        {
            if (!itemById.ContainsKey(dep.SourceWorkItemId) || !itemById.ContainsKey(dep.TargetWorkItemId))
                continue;

            visibleEdges.Add(dep);
            if (dep.RelationType == WorkItemDependencyType.Blocks)
            {
                // Semantics: SourceWorkItemId BLOCKS TargetWorkItemId (Source -> Target).
                blockingEdges.Add(dep);
                outgoing[dep.SourceWorkItemId].Add(dep.TargetWorkItemId);
                incoming[dep.TargetWorkItemId].Add(dep.SourceWorkItemId);
            }
        }

        // Resolve honest durations per active leaf node.
        var durations = new Dictionary<Guid, (decimal? Days, string Source)>(leafItems.Count);
        foreach (var item in leafItems)
        {
            if (durationOverrides is not null && durationOverrides.TryGetValue(item.Id, out var overrideDays))
                durations[item.Id] = (Math.Max(0m, Math.Round(overrideDays, 2)), "simulated_override");
            else
                durations[item.Id] = ResolveDurationDays(item);
        }

        var nodesWithDuration = durations.Values.Count(d => d.Days.HasValue);
        var nodesMissingDuration = leafItems.Count - nodesWithDuration;

        // O(V + E) Kahn's Topological Sort on blocking DAG.
        var inDegree = leafItems.ToDictionary(w => w.Id, w => incoming[w.Id].Count);
        var queue = new PriorityQueue<Guid, int>();
        foreach (var item in leafItems)
        {
            if (inDegree[item.Id] == 0)
                queue.Enqueue(item.Id, item.SequenceNumber);
        }

        var topoOrder = new List<Guid>(leafItems.Count);
        while (queue.Count > 0)
        {
            var u = queue.Dequeue();
            topoOrder.Add(u);
            foreach (var v in outgoing[u])
            {
                inDegree[v]--;
                if (inDegree[v] == 0)
                    queue.Enqueue(v, itemById[v].SequenceNumber);
            }
        }

        var hasCycle = topoOrder.Count < leafItems.Count;
        if (hasCycle)
        {
            var cycleKeys = leafItems
                .Where(w => inDegree[w.Id] > 0)
                .OrderBy(w => w.SequenceNumber)
                .Select(w => w.Key)
                .ToList();

            return BuildNonCpmResult(
                cpmStatus: "cycle_detected",
                hasCycle: true,
                cycleKeys: cycleKeys,
                leafItems: leafItems,
                visibleEdges: visibleEdges,
                durations: durations,
                outgoing: outgoing,
                incoming: incoming,
                milestoneById: milestoneById,
                userDisplayNames: userDisplayNames,
                scheduleAnchorDate: scheduleAnchorDate,
                nodesWithDuration: nodesWithDuration,
                nodesMissingDuration: nodesMissingDuration,
                deduplicatedParents: deduplicatedParents,
                excludedCancelled: excludedCancelled);
        }

        if (leafItems.Count == 0 || nodesWithDuration == 0)
        {
            return BuildNonCpmResult(
                cpmStatus: leafItems.Count == 0 ? "empty" : "insufficient_duration_data",
                hasCycle: false,
                cycleKeys: [],
                leafItems: leafItems,
                visibleEdges: visibleEdges,
                durations: durations,
                outgoing: outgoing,
                incoming: incoming,
                milestoneById: milestoneById,
                userDisplayNames: userDisplayNames,
                scheduleAnchorDate: scheduleAnchorDate,
                nodesWithDuration: nodesWithDuration,
                nodesMissingDuration: nodesMissingDuration,
                deduplicatedParents: deduplicatedParents,
                excludedCancelled: excludedCancelled);
        }

        // Compute CPM over duration-bearing nodes; if any node lacks duration, do NOT fabricate
        // duration for it (exclude it from numeric CPM or mark partial_duration_data cleanly).
        var isFullDuration = nodesMissingDuration == 0;
        var es = new Dictionary<Guid, decimal>(leafItems.Count);
        var ef = new Dictionary<Guid, decimal>(leafItems.Count);
        var ls = new Dictionary<Guid, decimal>(leafItems.Count);
        var lf = new Dictionary<Guid, decimal>(leafItems.Count);
        var totalFloat = new Dictionary<Guid, decimal>(leafItems.Count);
        var freeFloat = new Dictionary<Guid, decimal>(leafItems.Count);
        var isCritical = new Dictionary<Guid, bool>(leafItems.Count);

        // Forward pass O(V + E)
        decimal projectMinDuration = 0m;
        foreach (var u in topoOrder)
        {
            if (!durations[u].Days.HasValue) continue;
            decimal earliestStart = 0m;
            foreach (var p in incoming[u])
            {
                if (ef.TryGetValue(p, out var pEf) && pEf > earliestStart)
                    earliestStart = pEf;
            }
            var dur = durations[u].Days!.Value;
            es[u] = earliestStart;
            ef[u] = earliestStart + dur;
            if (ef[u] > projectMinDuration)
                projectMinDuration = ef[u];
        }

        // Backward pass O(V + E)
        for (var i = topoOrder.Count - 1; i >= 0; i--)
        {
            var u = topoOrder[i];
            if (!durations[u].Days.HasValue) continue;

            var dur = durations[u].Days!.Value;
            decimal latestFinish = projectMinDuration;
            var hasTimedSuccessor = false;
            foreach (var s in outgoing[u])
            {
                if (ls.TryGetValue(s, out var sLs))
                {
                    if (!hasTimedSuccessor || sLs < latestFinish)
                    {
                        latestFinish = sLs;
                        hasTimedSuccessor = true;
                    }
                }
            }

            lf[u] = latestFinish;
            ls[u] = latestFinish - dur;
            totalFloat[u] = Math.Round(ls[u] - es[u], 2);

            decimal earliestSuccEs = projectMinDuration;
            var hasEsSucc = false;
            foreach (var s in outgoing[u])
            {
                if (es.TryGetValue(s, out var sEs))
                {
                    if (!hasEsSucc || sEs < earliestSuccEs)
                    {
                        earliestSuccEs = sEs;
                        hasEsSucc = true;
                    }
                }
            }
            freeFloat[u] = Math.Round(earliestSuccEs - ef[u], 2);
            isCritical[u] = totalFloat[u] == 0m;
        }

        // Compute affected downstream milestones for each node (reverse topological propagation O(V + E)).
        var affectedMilestones = ComputeAffectedMilestones(topoOrder, outgoing, itemById);

        // Extract up to 10 distinct critical paths (handles multiple simultaneous critical paths cleanly).
        var criticalPaths = ExtractCriticalPaths(topoOrder, incoming, outgoing, es, ef, isCritical, itemById, projectMinDuration);

        var nodes = new List<TaskDependencyGraphNodeDto>(leafItems.Count);
        foreach (var item in leafItems)
        {
            var (dur, source) = durations[item.Id];
            var hasDur = dur.HasValue && es.ContainsKey(item.Id);
            DateOnly? projStart = hasDur ? scheduleAnchorDate.AddDays((int)Math.Floor(es[item.Id])) : null;
            DateOnly? projFinish = hasDur ? scheduleAnchorDate.AddDays((int)Math.Ceiling(ef[item.Id])) : null;
            var msTitle = item.MilestoneId.HasValue && milestoneById.TryGetValue(item.MilestoneId.Value, out var ms) ? ms.Title : null;
            var assigneeName = item.PrimaryAssigneeUserId.HasValue && userDisplayNames.TryGetValue(item.PrimaryAssigneeUserId.Value, out var dn) ? dn : null;

            nodes.Add(new TaskDependencyGraphNodeDto(
                WorkItemId: item.Id,
                Key: item.Key,
                Title: item.Title,
                Type: WorkItem.ToApiType(item.Type),
                Status: WorkItem.ToApiStatus(item.Status),
                Priority: item.Priority,
                AssigneeUserId: item.PrimaryAssigneeUserId,
                AssigneeDisplayName: assigneeName,
                MilestoneId: item.MilestoneId,
                MilestoneTitle: msTitle,
                StartDate: item.StartDate,
                DueDate: item.DueDate,
                DurationDays: dur,
                DurationSource: source,
                HasDuration: hasDur,
                IsBlocked: item.IsBlocked,
                EarliestStartDay: hasDur ? es[item.Id] : null,
                EarliestFinishDay: hasDur ? ef[item.Id] : null,
                LatestStartDay: hasDur ? ls[item.Id] : null,
                LatestFinishDay: hasDur ? lf[item.Id] : null,
                TotalFloatDays: hasDur ? totalFloat[item.Id] : null,
                FreeFloatDays: hasDur ? freeFloat[item.Id] : null,
                IsCritical: hasDur && isCritical[item.Id],
                ProjectedStartDate: projStart,
                ProjectedFinishDate: projFinish,
                UpstreamBlockerCount: incoming[item.Id].Count,
                DownstreamDependentCount: outgoing[item.Id].Count,
                AffectedMilestoneIds: affectedMilestones[item.Id]));
        }

        var edges = visibleEdges.Select(dep =>
        {
            var isBlocking = dep.RelationType == WorkItemDependencyType.Blocks;
            var isCritEdge = isBlocking
                && isCritical.GetValueOrDefault(dep.SourceWorkItemId)
                && isCritical.GetValueOrDefault(dep.TargetWorkItemId)
                && ef.TryGetValue(dep.SourceWorkItemId, out var sEf)
                && es.TryGetValue(dep.TargetWorkItemId, out var tEs)
                && sEf == tEs;

            return new TaskDependencyGraphEdgeDto(
                dep.Id,
                dep.SourceWorkItemId,
                itemById[dep.SourceWorkItemId].Key,
                dep.TargetWorkItemId,
                itemById[dep.TargetWorkItemId].Key,
                dep.RelationType.ToString().ToLowerInvariant(),
                isBlocking,
                isCritEdge);
        }).ToList();

        // Milestone schedule summaries.
        var milestoneSummaries = new List<MilestoneScheduleSummaryDto>(milestones.Count);
        foreach (var ms in milestones.Where(m => m.Status != MilestoneStatus.Cancelled).OrderBy(m => m.SortOrder).ThenBy(m => m.TargetDate))
        {
            var msTimedNodes = nodes.Where(n => n.MilestoneId == ms.Id && n.HasDuration && n.EarliestFinishDay.HasValue).ToList();
            if (msTimedNodes.Count == 0)
            {
                milestoneSummaries.Add(new MilestoneScheduleSummaryDto(
                    ms.Id, ms.Title, ms.TargetDate, null, null, null, false, []));
                continue;
            }

            var maxEf = msTimedNodes.Max(n => n.EarliestFinishDay!.Value);
            var projFinish = scheduleAnchorDate.AddDays((int)Math.Ceiling(maxEf));
            int? slipDays = ms.TargetDate.HasValue ? projFinish.DayNumber - ms.TargetDate.Value.DayNumber : null;
            var atRisk = ms.Status != MilestoneStatus.Accepted && slipDays is > 0;
            var critKeys = msTimedNodes.Where(n => n.IsCritical).Select(n => n.Key).ToList();

            milestoneSummaries.Add(new MilestoneScheduleSummaryDto(
                ms.Id, ms.Title, ms.TargetDate, projFinish, maxEf, slipDays, atRisk, critKeys));
        }

        var projectedProjectFinish = scheduleAnchorDate.AddDays((int)Math.Ceiling(projectMinDuration));

        return new TaskDependencyGraphDto(
            CpmStatus: isFullDuration ? "computed" : "partial_duration_data",
            IsCpmReliable: isFullDuration,
            MethodologyDisclosure: MethodologyDisclosureKey,
            ScheduleAnchorDate: scheduleAnchorDate,
            ProjectMinimumDurationDays: projectMinDuration,
            ProjectedProjectFinishDate: projectedProjectFinish,
            TotalActiveNodes: leafItems.Count,
            NodesWithDuration: nodesWithDuration,
            NodesMissingDuration: nodesMissingDuration,
            DeduplicatedParentCount: deduplicatedParents,
            ExcludedCancelledCount: excludedCancelled,
            HasCycle: false,
            CycleWorkItemKeys: [],
            CriticalPaths: criticalPaths,
            Nodes: nodes,
            Edges: edges,
            MilestoneSchedules: milestoneSummaries);
    }

    public static ScheduleImpactPreviewDto SimulateDelay(
        IReadOnlyList<WorkItem> allWorkItems,
        IReadOnlyList<WorkItemDependency> allDependencies,
        IReadOnlyList<Milestone> milestones,
        Guid targetWorkItemId,
        decimal? delayDays,
        decimal? simulatedDurationDays,
        DateOnly scheduleAnchorDate)
    {
        var baseline = Compute(allWorkItems, allDependencies, milestones, scheduleAnchorDate);
        var baselineNode = baseline.Nodes.FirstOrDefault(n => n.WorkItemId == targetWorkItemId)
            ?? throw new ArgumentException("Work item not found in active dependency graph.", nameof(targetWorkItemId));

        var baseDur = baselineNode.DurationDays ?? 0m;
        var simDur = simulatedDurationDays.HasValue
            ? Math.Max(0m, Math.Round(simulatedDurationDays.Value, 2))
            : Math.Max(0m, Math.Round(baseDur + (delayDays ?? 0m), 2));
        var effectiveDelay = Math.Round(simDur - baseDur, 2);

        var overrides = new Dictionary<Guid, decimal> { [targetWorkItemId] = simDur };
        var simulated = Compute(allWorkItems, allDependencies, milestones, scheduleAnchorDate, durationOverrides: overrides);

        var simNode = simulated.Nodes.First(n => n.WorkItemId == targetWorkItemId);
        var baselineById = baseline.Nodes.ToDictionary(n => n.WorkItemId);
        var affectedKeys = simulated.Nodes
            .Where(n => n.WorkItemId != targetWorkItemId
                && baselineById.TryGetValue(n.WorkItemId, out var b)
                && b.EarliestFinishDay.HasValue
                && n.EarliestFinishDay.HasValue
                && n.EarliestFinishDay.Value > b.EarliestFinishDay.Value)
            .Select(n => n.Key)
            .ToList();

        var baseMsById = baseline.MilestoneSchedules.ToDictionary(m => m.MilestoneId);
        var impactedMilestones = new List<ScheduleImpactMilestoneDeltaDto>();
        foreach (var simMs in simulated.MilestoneSchedules)
        {
            baseMsById.TryGetValue(simMs.MilestoneId, out var baseMs);
            var delta = simMs.ProjectedFinishDate.HasValue && baseMs?.ProjectedFinishDate is { } bf
                ? simMs.ProjectedFinishDate.Value.DayNumber - bf.DayNumber
                : (int?)null;
            if (delta is > 0 || simMs.IsAtRisk)
            {
                impactedMilestones.Add(new ScheduleImpactMilestoneDeltaDto(
                    simMs.MilestoneId,
                    simMs.Title,
                    simMs.TargetDate,
                    baseMs?.ProjectedFinishDate,
                    simMs.ProjectedFinishDate,
                    delta,
                    simMs.IsAtRisk));
            }
        }

        var deltaDuration = (simulated.ProjectMinimumDurationDays ?? 0m) - (baseline.ProjectMinimumDurationDays ?? 0m);

        return new ScheduleImpactPreviewDto(
            WorkItemKey: baselineNode.Key,
            BaselineDurationDays: baseDur,
            SimulatedDurationDays: simDur,
            DelayDays: effectiveDelay,
            WasCritical: baselineNode.IsCritical,
            BecomesCritical: simNode.IsCritical,
            BaselineProjectDurationDays: baseline.ProjectMinimumDurationDays,
            SimulatedProjectDurationDays: simulated.ProjectMinimumDurationDays,
            ProjectDurationDeltaDays: Math.Round(deltaDuration, 2),
            BaselineProjectFinishDate: baseline.ProjectedProjectFinishDate,
            SimulatedProjectFinishDate: simulated.ProjectedProjectFinishDate,
            AffectedDownstreamKeys: affectedKeys,
            ImpactedMilestones: impactedMilestones,
            MethodologyDisclosure: MethodologyDisclosureKey);
    }

    private static Dictionary<Guid, IReadOnlyList<Guid>> ComputeAffectedMilestones(
        List<Guid> topoOrder,
        Dictionary<Guid, List<Guid>> outgoing,
        Dictionary<Guid, WorkItem> itemById)
    {
        var sets = new Dictionary<Guid, HashSet<Guid>>(topoOrder.Count);
        for (var i = topoOrder.Count - 1; i >= 0; i--)
        {
            var u = topoOrder[i];
            var set = new HashSet<Guid>();
            if (itemById[u].MilestoneId is { } msId)
                set.Add(msId);
            foreach (var v in outgoing[u])
            {
                if (sets.TryGetValue(v, out var childSet))
                    set.UnionWith(childSet);
            }
            sets[u] = set;
        }
        return sets.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<Guid>)kv.Value.ToList());
    }

    private static IReadOnlyList<IReadOnlyList<string>> ExtractCriticalPaths(
        List<Guid> topoOrder,
        Dictionary<Guid, List<Guid>> incoming,
        Dictionary<Guid, List<Guid>> outgoing,
        Dictionary<Guid, decimal> es,
        Dictionary<Guid, decimal> ef,
        Dictionary<Guid, bool> isCritical,
        Dictionary<Guid, WorkItem> itemById,
        decimal projectMinDuration)
    {
        const int maxPaths = 10;
        var results = new List<IReadOnlyList<string>>();

        var startNodes = topoOrder
            .Where(u => isCritical.GetValueOrDefault(u) && es.TryGetValue(u, out var s) && s == 0m)
            .Where(u => !incoming[u].Any(p => isCritical.GetValueOrDefault(p) && ef.TryGetValue(p, out var pEf) && pEf == 0m))
            .ToList();

        void Dfs(Guid current, List<string> path)
        {
            if (results.Count >= maxPaths) return;
            path.Add(itemById[current].Key);

            var critNext = outgoing[current]
                .Where(v => isCritical.GetValueOrDefault(v)
                    && ef.TryGetValue(current, out var cEf)
                    && es.TryGetValue(v, out var vEs)
                    && cEf == vEs)
                .ToList();

            if (critNext.Count == 0)
            {
                if (ef.TryGetValue(current, out var endEf) && endEf == projectMinDuration)
                    results.Add(path.ToList());
            }
            else
            {
                foreach (var next in critNext)
                {
                    if (results.Count >= maxPaths) break;
                    Dfs(next, path);
                }
            }

            path.RemoveAt(path.Count - 1);
        }

        foreach (var start in startNodes)
        {
            if (results.Count >= maxPaths) break;
            Dfs(start, []);
        }

        return results;
    }

    private static TaskDependencyGraphDto BuildNonCpmResult(
        string cpmStatus,
        bool hasCycle,
        IReadOnlyList<string> cycleKeys,
        List<WorkItem> leafItems,
        List<WorkItemDependency> visibleEdges,
        Dictionary<Guid, (decimal? Days, string Source)> durations,
        Dictionary<Guid, List<Guid>> outgoing,
        Dictionary<Guid, List<Guid>> incoming,
        Dictionary<Guid, Milestone> milestoneById,
        IReadOnlyDictionary<Guid, string> userDisplayNames,
        DateOnly scheduleAnchorDate,
        int nodesWithDuration,
        int nodesMissingDuration,
        int deduplicatedParents,
        int excludedCancelled)
    {
        var itemById = leafItems.ToDictionary(w => w.Id);
        var nodes = leafItems.Select(item =>
        {
            var (dur, source) = durations[item.Id];
            var msTitle = item.MilestoneId.HasValue && milestoneById.TryGetValue(item.MilestoneId.Value, out var ms) ? ms.Title : null;
            var assigneeName = item.PrimaryAssigneeUserId.HasValue && userDisplayNames.TryGetValue(item.PrimaryAssigneeUserId.Value, out var dn) ? dn : null;
            return new TaskDependencyGraphNodeDto(
                item.Id, item.Key, item.Title, WorkItem.ToApiType(item.Type), WorkItem.ToApiStatus(item.Status),
                item.Priority, item.PrimaryAssigneeUserId, assigneeName, item.MilestoneId, msTitle,
                item.StartDate, item.DueDate, dur, source, dur.HasValue, item.IsBlocked,
                null, null, null, null, null, null, false, null, null,
                incoming[item.Id].Count, outgoing[item.Id].Count,
                item.MilestoneId.HasValue ? [item.MilestoneId.Value] : []);
        }).ToList();

        var edges = visibleEdges.Select(dep => new TaskDependencyGraphEdgeDto(
            dep.Id, dep.SourceWorkItemId, itemById[dep.SourceWorkItemId].Key,
            dep.TargetWorkItemId, itemById[dep.TargetWorkItemId].Key,
            dep.RelationType.ToString().ToLowerInvariant(),
            dep.RelationType == WorkItemDependencyType.Blocks,
            false)).ToList();

        var msSummaries = milestoneById.Values
            .Where(m => m.Status != MilestoneStatus.Cancelled)
            .OrderBy(m => m.SortOrder)
            .Select(m => new MilestoneScheduleSummaryDto(m.Id, m.Title, m.TargetDate, null, null, null, false, []))
            .ToList();

        return new TaskDependencyGraphDto(
            CpmStatus: cpmStatus,
            IsCpmReliable: false,
            MethodologyDisclosure: MethodologyDisclosureKey,
            ScheduleAnchorDate: scheduleAnchorDate,
            ProjectMinimumDurationDays: null,
            ProjectedProjectFinishDate: null,
            TotalActiveNodes: leafItems.Count,
            NodesWithDuration: nodesWithDuration,
            NodesMissingDuration: nodesMissingDuration,
            DeduplicatedParentCount: deduplicatedParents,
            ExcludedCancelledCount: excludedCancelled,
            HasCycle: hasCycle,
            CycleWorkItemKeys: cycleKeys,
            CriticalPaths: [],
            Nodes: nodes,
            Edges: edges,
            MilestoneSchedules: msSummaries);
    }
}
