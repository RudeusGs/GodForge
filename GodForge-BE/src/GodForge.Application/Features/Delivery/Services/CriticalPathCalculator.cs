using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Enums;

namespace GodForge.Application.Features.Delivery.Services;

/// <summary>
/// Deterministic Critical Path Method (CPM) engine operating strictly on
/// work-item blocking dependencies (WorkItemDependencyType.Blocks).
///
/// Complexity breakdown (V = active leaf nodes, E = direct + projected blocking edges,
/// M = active milestones, P = enumerated critical paths capped at MaxEnumeratedCriticalPaths):
/// - Forward / Backward CPM passes: O(V + E)
/// - Deterministic priority-queue topological sort: O((V + E) log V)
/// - Iterative Tarjan SCC cycle-member identification (only when cyclic): O(V + E)
/// - Milestone impact set propagation: O((V + E) * M) worst case
/// - Iterative bounded critical-path enumeration: O(P * V) worst case (P &lt;= 10)
///
/// Semantics &amp; disclosures:
/// - Computes a THEORETICAL LOWER-BOUND PLAN SCHEDULE without resource leveling or holiday calendars.
/// - Never converts story points ("points") or item counts into calendar days.
/// - Preserves blocking dependencies on parent containers (parent-&gt;leaf, leaf-&gt;parent, parent-&gt;parent,
///   and nested hierarchies) by projecting them onto active leaf descendants without double-counting parent effort.
/// - When any predecessor lacks a valid duration, downstream numeric ES/EF/LS/LF/Float are suppressed
///   and IsCpmReliable is set to false so incomplete data never emits false critical-path warnings.
/// </summary>
public static class CriticalPathCalculator
{
    public const string MethodologyDisclosureKey = "theoretical_cpm_lower_bound_without_resource_leveling";
    public const decimal MaxSupportedDurationDays = 36_500m; // ~100 years upper bound preventing DateOnly overflow
    public const int DefaultMaxCriticalPaths = 10;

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
        IReadOnlyList<Guid> AffectedMilestoneIds,
        bool IsMissingPredecessorDuration = false);

    public sealed record TaskDependencyGraphEdgeDto(
        Guid DependencyId,
        Guid SourceWorkItemId,
        string SourceKey,
        Guid TargetWorkItemId,
        string TargetKey,
        string RelationType,
        bool IsBlocking,
        bool IsCriticalEdge,
        bool IsProjectedFromParent = false);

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
        IReadOnlyList<MilestoneScheduleSummaryDto> MilestoneSchedules,
        bool HasMoreCriticalPaths = false,
        IReadOnlyList<string>? CycleImpactedDownstreamKeys = null,
        int ProjectedParentDependencyCount = 0,
        int CompletedNodeCount = 0,
        int UnapprovedBacklogCount = 0,
        int ExcludedFromProgressCount = 0,
        string ScheduleMode = "theoretical_plan_lower_bound",
        decimal? RemainingWorkMinimumDurationDays = null);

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
            return (ClampDuration(item.EstimatedDurationDays.Value), "explicit_duration_days");

        if (item.StartDate.HasValue && item.DueDate.HasValue && item.DueDate.Value >= item.StartDate.Value)
        {
            var spanDays = (item.DueDate.Value.DayNumber - item.StartDate.Value.DayNumber) + 1;
            return (ClampDuration(spanDays), "date_span");
        }

        if (item.EstimatedEffort is > 0m)
        {
            if (string.Equals(item.EstimationUnit, "days", StringComparison.OrdinalIgnoreCase))
                return (ClampDuration(item.EstimatedEffort.Value), "effort_days");
            if (string.Equals(item.EstimationUnit, "hours", StringComparison.OrdinalIgnoreCase))
                return (ClampDuration(item.EstimatedEffort.Value / 8m), "effort_hours_8h_day");
        }

        // Story points ("points") and "count" are NEVER treated as calendar duration days.
        return (null, "missing");
    }

    private static decimal ClampDuration(decimal raw)
        => Math.Clamp(Math.Round(raw, 2), 0m, MaxSupportedDurationDays);

    private static DateOnly SafeAddDays(DateOnly anchor, decimal days)
    {
        var wholeDays = (long)Math.Ceiling(days);
        var targetDayNumber = anchor.DayNumber + wholeDays;
        if (targetDayNumber >= DateOnly.MaxValue.DayNumber) return DateOnly.MaxValue;
        if (targetDayNumber <= DateOnly.MinValue.DayNumber) return DateOnly.MinValue;
        return DateOnly.FromDayNumber((int)targetDayNumber);
    }

    private static DateOnly SafeAddFloorDays(DateOnly anchor, decimal days)
    {
        var wholeDays = (long)Math.Floor(days);
        var targetDayNumber = anchor.DayNumber + wholeDays;
        if (targetDayNumber >= DateOnly.MaxValue.DayNumber) return DateOnly.MaxValue;
        if (targetDayNumber <= DateOnly.MinValue.DayNumber) return DateOnly.MinValue;
        return DateOnly.FromDayNumber((int)targetDayNumber);
    }

    public static TaskDependencyGraphDto Compute(
        IReadOnlyList<WorkItem> allWorkItems,
        IReadOnlyList<WorkItemDependency> allDependencies,
        IReadOnlyList<Milestone> milestones,
        DateOnly scheduleAnchorDate,
        IReadOnlyDictionary<Guid, string>? userDisplayNames = null,
        IReadOnlyDictionary<Guid, decimal>? durationOverrides = null,
        int maxCriticalPaths = DefaultMaxCriticalPaths,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        userDisplayNames ??= new Dictionary<Guid, string>();
        maxCriticalPaths = Math.Clamp(maxCriticalPaths, 1, 100);
        var milestoneById = milestones.ToDictionary(m => m.Id);

        var excludedCancelled = allWorkItems.Count(w => w.Status == WorkItemStatus.Cancelled);
        var activeItems = allWorkItems.Where(w => w.Status != WorkItemStatus.Cancelled).ToList();
        var activeById = activeItems.ToDictionary(w => w.Id);

        // Build active parent -> active children map for hierarchy resolution (cycle-safe).
        var childrenByParent = new Dictionary<Guid, List<Guid>>();
        foreach (var item in activeItems)
        {
            if (item.ParentWorkItemId is { } pid && activeById.ContainsKey(pid) && pid != item.Id)
            {
                if (!childrenByParent.TryGetValue(pid, out var list))
                {
                    list = [];
                    childrenByParent[pid] = list;
                }
                list.Add(item.Id);
            }
        }

        // Deduplicate parent aggregate containers (items that have >= 1 active child) to avoid double-counting.
        var leafItems = new List<WorkItem>(activeItems.Count);
        var deduplicatedParents = 0;
        foreach (var item in activeItems.OrderBy(w => w.SequenceNumber))
        {
            if (childrenByParent.ContainsKey(item.Id))
            {
                deduplicatedParents++;
                continue;
            }
            leafItems.Add(item);
        }

        var completedNodeCount = leafItems.Count(w => w.Status == WorkItemStatus.Done);
        var unapprovedBacklogCount = leafItems.Count(w => !w.IsInApprovedPlan);
        var excludedFromProgressCount = leafItems.Count(w => w.ExcludeFromProgress);

        var itemById = leafItems.ToDictionary(w => w.Id);

        // Iteratively compute active leaf descendants for every active work item (supports arbitrary nesting).
        var leafDescendantsCache = new Dictionary<Guid, List<Guid>>(activeItems.Count);
        List<Guid> GetLeafDescendants(Guid id)
        {
            if (leafDescendantsCache.TryGetValue(id, out var cached))
                return cached;

            var leaves = new List<Guid>();
            var visited = new HashSet<Guid> { id };
            var stack = new Stack<Guid>();
            stack.Push(id);
            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var cur = stack.Pop();
                if (!childrenByParent.TryGetValue(cur, out var kids) || kids.Count == 0)
                {
                    if (itemById.ContainsKey(cur))
                        leaves.Add(cur);
                }
                else
                {
                    foreach (var kid in kids)
                    {
                        if (visited.Add(kid))
                            stack.Push(kid);
                    }
                }
            }
            leaves.Sort((a, b) => itemById[a].SequenceNumber.CompareTo(itemById[b].SequenceNumber));
            leafDescendantsCache[id] = leaves;
            return leaves;
        }

        bool IsAncestorOf(Guid possibleAncestor, Guid node)
        {
            var cur = node;
            var seen = new HashSet<Guid> { cur };
            while (activeById.TryGetValue(cur, out var wi) && wi.ParentWorkItemId is { } parentId && seen.Add(parentId))
            {
                if (parentId == possibleAncestor) return true;
                cur = parentId;
            }
            return false;
        }

        // Separate blocking dependencies (including projected parent-child dependencies) from non-blocking relations.
        var outgoing = leafItems.ToDictionary(w => w.Id, _ => new List<Guid>());
        var incoming = leafItems.ToDictionary(w => w.Id, _ => new List<Guid>());
        var blockingPairSet = new HashSet<(Guid Source, Guid Target)>();
        var visibleEdges = new List<(Guid DependencyId, Guid SourceId, Guid TargetId, WorkItemDependencyType RelationType, bool IsProjected)>();
        var projectedParentDependencyCount = 0;

        foreach (var dep in allDependencies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!activeById.ContainsKey(dep.SourceWorkItemId) || !activeById.ContainsKey(dep.TargetWorkItemId))
                continue;

            var directLeaves = itemById.ContainsKey(dep.SourceWorkItemId) && itemById.ContainsKey(dep.TargetWorkItemId);
            if (dep.RelationType != WorkItemDependencyType.Blocks)
            {
                if (directLeaves)
                    visibleEdges.Add((dep.Id, dep.SourceWorkItemId, dep.TargetWorkItemId, dep.RelationType, false));
                continue;
            }

            // Never project ancestor <-> descendant blocking links (would fabricate self-loops/spurious cycles).
            if (dep.SourceWorkItemId == dep.TargetWorkItemId ||
                IsAncestorOf(dep.SourceWorkItemId, dep.TargetWorkItemId) ||
                IsAncestorOf(dep.TargetWorkItemId, dep.SourceWorkItemId))
                continue;

            var srcLeaves = GetLeafDescendants(dep.SourceWorkItemId);
            var tgtLeaves = GetLeafDescendants(dep.TargetWorkItemId);
            var isProjected = !directLeaves;

            foreach (var u in srcLeaves)
            {
                foreach (var v in tgtLeaves)
                {
                    if (u == v) continue;
                    if (blockingPairSet.Add((u, v)))
                    {
                        outgoing[u].Add(v);
                        incoming[v].Add(u);
                        visibleEdges.Add((dep.Id, u, v, WorkItemDependencyType.Blocks, isProjected));
                        if (isProjected)
                            projectedParentDependencyCount++;
                    }
                }
            }
        }

        // Resolve honest durations per active leaf node.
        var durations = new Dictionary<Guid, (decimal? Days, string Source)>(leafItems.Count);
        foreach (var item in leafItems)
        {
            if (durationOverrides is not null && durationOverrides.TryGetValue(item.Id, out var overrideDays))
                durations[item.Id] = (ClampDuration(overrideDays), "simulated_override");
            else
                durations[item.Id] = ResolveDurationDays(item);
        }

        var nodesWithDuration = durations.Values.Count(d => d.Days.HasValue);
        var nodesMissingDuration = leafItems.Count - nodesWithDuration;

        // Deterministic priority-queue Kahn's Topological Sort: O((V + E) log V).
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
            cancellationToken.ThrowIfCancellationRequested();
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
            var remainingIds = leafItems.Where(w => inDegree[w.Id] > 0).Select(w => w.Id).ToHashSet();
            var (cycleMemberIds, downstreamBlockedIds) = PartitionCycleMembersAndDownstream(remainingIds, outgoing, cancellationToken);

            var cycleKeys = cycleMemberIds
                .OrderBy(id => itemById[id].SequenceNumber)
                .Select(id => itemById[id].Key)
                .ToList();
            var downstreamKeys = downstreamBlockedIds
                .OrderBy(id => itemById[id].SequenceNumber)
                .Select(id => itemById[id].Key)
                .ToList();

            return BuildNonCpmResult(
                cpmStatus: "cycle_detected",
                hasCycle: true,
                cycleKeys: cycleKeys,
                cycleDownstreamKeys: downstreamKeys,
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
                excludedCancelled: excludedCancelled,
                projectedParentDependencyCount: projectedParentDependencyCount,
                completedNodeCount: completedNodeCount,
                unapprovedBacklogCount: unapprovedBacklogCount,
                excludedFromProgressCount: excludedFromProgressCount);
        }

        if (leafItems.Count == 0 || nodesWithDuration == 0)
        {
            return BuildNonCpmResult(
                cpmStatus: leafItems.Count == 0 ? "empty" : "insufficient_duration_data",
                hasCycle: false,
                cycleKeys: [],
                cycleDownstreamKeys: [],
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
                excludedCancelled: excludedCancelled,
                projectedParentDependencyCount: projectedParentDependencyCount,
                completedNodeCount: completedNodeCount,
                unapprovedBacklogCount: unapprovedBacklogCount,
                excludedFromProgressCount: excludedFromProgressCount);
        }

        // Propagate missing-duration uncertainty forward so downstream nodes NEVER receive bogus ES/EF
        // pretending an unestimated predecessor has 0 duration.
        var missingPredDuration = new Dictionary<Guid, bool>(leafItems.Count);
        foreach (var u in topoOrder)
        {
            var predMissing = false;
            foreach (var p in incoming[u])
            {
                if (!durations[p].Days.HasValue || missingPredDuration.GetValueOrDefault(p))
                {
                    predMissing = true;
                    break;
                }
            }
            missingPredDuration[u] = predMissing;
        }

        var isFullDuration = nodesMissingDuration == 0;
        var es = new Dictionary<Guid, decimal>(leafItems.Count);
        var ef = new Dictionary<Guid, decimal>(leafItems.Count);
        var ls = new Dictionary<Guid, decimal>(leafItems.Count);
        var lf = new Dictionary<Guid, decimal>(leafItems.Count);
        var totalFloat = new Dictionary<Guid, decimal>(leafItems.Count);
        var freeFloat = new Dictionary<Guid, decimal>(leafItems.Count);
        var isCritical = new Dictionary<Guid, bool>(leafItems.Count);

        // Forward pass O(V + E): computes earliest start/finish for nodes with complete upstream durations,
        // honoring explicit StartDate constraints relative to scheduleAnchorDate.
        decimal projectMinDuration = 0m;
        foreach (var u in topoOrder)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!durations[u].Days.HasValue || missingPredDuration[u])
                continue;

            decimal earliestStart = 0m;
            var item = itemById[u];
            if (item.StartDate.HasValue && item.StartDate.Value > scheduleAnchorDate)
            {
                var startFloor = Math.Min(MaxSupportedDurationDays, item.StartDate.Value.DayNumber - scheduleAnchorDate.DayNumber);
                if (startFloor > earliestStart)
                    earliestStart = startFloor;
            }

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

        // Separate remaining-work lower bound (Done items contribute 0 remaining work; active items keep duration).
        decimal? remainingMinDuration = null;
        if (isFullDuration)
        {
            var remEf = new Dictionary<Guid, decimal>(leafItems.Count);
            decimal maxRem = 0m;
            foreach (var u in topoOrder)
            {
                decimal remEs = 0m;
                foreach (var p in incoming[u])
                {
                    if (remEf.TryGetValue(p, out var pRem) && pRem > remEs)
                        remEs = pRem;
                }
                var remDur = itemById[u].Status == WorkItemStatus.Done ? 0m : durations[u].Days!.Value;
                var finish = remEs + remDur;
                remEf[u] = finish;
                if (finish > maxRem) maxRem = finish;
            }
            remainingMinDuration = Math.Round(maxRem, 2);
        }

        // Backward pass O(V + E) — ONLY mark nodes critical when full DAG duration is reliable!
        for (var i = topoOrder.Count - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var u = topoOrder[i];
            if (!es.ContainsKey(u)) continue;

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
            isCritical[u] = isFullDuration && totalFloat[u] == 0m;
        }

        // Compute affected downstream milestones for each node.
        var affectedMilestones = ComputeAffectedMilestones(topoOrder, outgoing, itemById, cancellationToken);

        // Iterative bounded critical-path enumeration (only when CPM is reliable!).
        IReadOnlyList<IReadOnlyList<string>> criticalPaths = [];
        var hasMoreCriticalPaths = false;
        if (isFullDuration)
        {
            (criticalPaths, hasMoreCriticalPaths) = ExtractCriticalPathsIterative(
                topoOrder, incoming, outgoing, es, ef, isCritical, itemById, projectMinDuration, maxCriticalPaths, cancellationToken);
        }

        var nodes = new List<TaskDependencyGraphNodeDto>(leafItems.Count);
        foreach (var item in leafItems)
        {
            var (dur, source) = durations[item.Id];
            var hasComputedSchedule = dur.HasValue && es.ContainsKey(item.Id) && !missingPredDuration[item.Id];
            DateOnly? projStart = hasComputedSchedule ? SafeAddFloorDays(scheduleAnchorDate, es[item.Id]) : null;
            DateOnly? projFinish = hasComputedSchedule ? SafeAddDays(scheduleAnchorDate, ef[item.Id]) : null;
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
                HasDuration: hasComputedSchedule,
                IsBlocked: item.IsBlocked,
                EarliestStartDay: hasComputedSchedule ? es[item.Id] : null,
                EarliestFinishDay: hasComputedSchedule ? ef[item.Id] : null,
                LatestStartDay: hasComputedSchedule && isFullDuration ? ls[item.Id] : null,
                LatestFinishDay: hasComputedSchedule && isFullDuration ? lf[item.Id] : null,
                TotalFloatDays: hasComputedSchedule && isFullDuration ? totalFloat[item.Id] : null,
                FreeFloatDays: hasComputedSchedule && isFullDuration ? freeFloat[item.Id] : null,
                IsCritical: hasComputedSchedule && isCritical.GetValueOrDefault(item.Id),
                ProjectedStartDate: projStart,
                ProjectedFinishDate: projFinish,
                UpstreamBlockerCount: incoming[item.Id].Count,
                DownstreamDependentCount: outgoing[item.Id].Count,
                AffectedMilestoneIds: affectedMilestones[item.Id],
                IsMissingPredecessorDuration: missingPredDuration[item.Id]));
        }

        var edges = visibleEdges.Select(dep =>
        {
            var isBlocking = dep.RelationType == WorkItemDependencyType.Blocks;
            var isCritEdge = isFullDuration
                && isBlocking
                && isCritical.GetValueOrDefault(dep.SourceId)
                && isCritical.GetValueOrDefault(dep.TargetId)
                && ef.TryGetValue(dep.SourceId, out var sEf)
                && es.TryGetValue(dep.TargetId, out var tEs)
                && sEf == tEs;

            return new TaskDependencyGraphEdgeDto(
                dep.DependencyId,
                dep.SourceId,
                itemById[dep.SourceId].Key,
                dep.TargetId,
                itemById[dep.TargetId].Key,
                dep.RelationType.ToString().ToLowerInvariant(),
                isBlocking,
                isCritEdge,
                dep.IsProjected);
        }).ToList();

        // Milestone schedule summaries: ONLY flag IsAtRisk when all items feeding that milestone have valid schedules!
        var milestoneSummaries = new List<MilestoneScheduleSummaryDto>(milestones.Count);
        foreach (var ms in milestones.Where(m => m.Status != MilestoneStatus.Cancelled).OrderBy(m => m.SortOrder).ThenBy(m => m.TargetDate))
        {
            var msAllNodes = nodes.Where(n => n.MilestoneId == ms.Id).ToList();
            var msTimedNodes = msAllNodes.Where(n => n.HasDuration && n.EarliestFinishDay.HasValue).ToList();
            var msComplete = msAllNodes.Count > 0 && msTimedNodes.Count == msAllNodes.Count;
            if (!msComplete)
            {
                milestoneSummaries.Add(new MilestoneScheduleSummaryDto(
                    ms.Id, ms.Title, ms.TargetDate, null, null, null, false, []));
                continue;
            }

            var maxEf = msTimedNodes.Max(n => n.EarliestFinishDay!.Value);
            var projFinish = SafeAddDays(scheduleAnchorDate, maxEf);
            int? slipDays = ms.TargetDate.HasValue ? projFinish.DayNumber - ms.TargetDate.Value.DayNumber : null;
            var atRisk = isFullDuration && ms.Status != MilestoneStatus.Accepted && slipDays is > 0;
            var critKeys = msTimedNodes.Where(n => n.IsCritical).Select(n => n.Key).ToList();

            milestoneSummaries.Add(new MilestoneScheduleSummaryDto(
                ms.Id, ms.Title, ms.TargetDate, projFinish, maxEf, slipDays, atRisk, critKeys));
        }

        DateOnly? projectedProjectFinish = isFullDuration ? SafeAddDays(scheduleAnchorDate, projectMinDuration) : null;

        return new TaskDependencyGraphDto(
            CpmStatus: isFullDuration ? "computed" : "partial_duration_data",
            IsCpmReliable: isFullDuration,
            MethodologyDisclosure: MethodologyDisclosureKey,
            ScheduleAnchorDate: scheduleAnchorDate,
            ProjectMinimumDurationDays: isFullDuration ? projectMinDuration : null,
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
            MilestoneSchedules: milestoneSummaries,
            HasMoreCriticalPaths: hasMoreCriticalPaths,
            CycleImpactedDownstreamKeys: [],
            ProjectedParentDependencyCount: projectedParentDependencyCount,
            CompletedNodeCount: completedNodeCount,
            UnapprovedBacklogCount: unapprovedBacklogCount,
            ExcludedFromProgressCount: excludedFromProgressCount,
            ScheduleMode: "theoretical_plan_lower_bound",
            RemainingWorkMinimumDurationDays: remainingMinDuration);
    }

    public static ScheduleImpactPreviewDto SimulateDelay(
        IReadOnlyList<WorkItem> allWorkItems,
        IReadOnlyList<WorkItemDependency> allDependencies,
        IReadOnlyList<Milestone> milestones,
        Guid targetWorkItemId,
        decimal? delayDays,
        decimal? simulatedDurationDays,
        DateOnly scheduleAnchorDate,
        CancellationToken cancellationToken = default)
    {
        var baseline = Compute(allWorkItems, allDependencies, milestones, scheduleAnchorDate, cancellationToken: cancellationToken);
        var baselineNode = baseline.Nodes.FirstOrDefault(n => n.WorkItemId == targetWorkItemId)
            ?? throw new ArgumentException("Work item not found in active leaf dependency graph.", nameof(targetWorkItemId));

        var baseDur = baselineNode.DurationDays ?? 0m;
        var simDur = simulatedDurationDays.HasValue
            ? ClampDuration(simulatedDurationDays.Value)
            : ClampDuration(baseDur + (delayDays ?? 0m));
        var effectiveDelay = Math.Round(simDur - baseDur, 2);

        var overrides = new Dictionary<Guid, decimal> { [targetWorkItemId] = simDur };
        var simulated = Compute(allWorkItems, allDependencies, milestones, scheduleAnchorDate, durationOverrides: overrides, cancellationToken: cancellationToken);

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

        var deltaDuration = simulated.ProjectMinimumDurationDays.HasValue && baseline.ProjectMinimumDurationDays.HasValue
            ? simulated.ProjectMinimumDurationDays.Value - baseline.ProjectMinimumDurationDays.Value
            : 0m;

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

    /// <summary>
    /// Iterative Tarjan SCC on the subgraph left unvisited by Kahn's algorithm.
    /// Separates true cycle members (SCC size &gt;= 2 or self-loop) from downstream nodes
    /// that are merely blocked by an upstream cycle.
    /// </summary>
    private static (HashSet<Guid> CycleMembers, HashSet<Guid> DownstreamBlocked) PartitionCycleMembersAndDownstream(
        HashSet<Guid> remainingIds,
        Dictionary<Guid, List<Guid>> outgoing,
        CancellationToken ct)
    {
        var index = 0;
        var indices = new Dictionary<Guid, int>(remainingIds.Count);
        var lowlink = new Dictionary<Guid, int>(remainingIds.Count);
        var onStack = new HashSet<Guid>(remainingIds.Count);
        var tarjanStack = new Stack<Guid>();
        var cycleMembers = new HashSet<Guid>();

        foreach (var root in remainingIds)
        {
            if (indices.ContainsKey(root)) continue;

            var callStack = new Stack<(Guid Node, int EdgeIdx)>();
            indices[root] = lowlink[root] = index++;
            tarjanStack.Push(root);
            onStack.Add(root);
            callStack.Push((root, 0));

            while (callStack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (u, edgeIdx) = callStack.Pop();
                var neighbors = outgoing[u];

                if (edgeIdx < neighbors.Count)
                {
                    callStack.Push((u, edgeIdx + 1));
                    var v = neighbors[edgeIdx];
                    if (!remainingIds.Contains(v)) continue;

                    if (v == u)
                        cycleMembers.Add(u);

                    if (!indices.ContainsKey(v))
                    {
                        indices[v] = lowlink[v] = index++;
                        tarjanStack.Push(v);
                        onStack.Add(v);
                        callStack.Push((v, 0));
                    }
                    else if (onStack.Contains(v))
                    {
                        lowlink[u] = Math.Min(lowlink[u], indices[v]);
                    }
                }
                else
                {
                    if (callStack.Count > 0)
                    {
                        var parent = callStack.Peek().Node;
                        lowlink[parent] = Math.Min(lowlink[parent], lowlink[u]);
                    }

                    if (lowlink[u] == indices[u])
                    {
                        var component = new List<Guid>();
                        Guid w;
                        do
                        {
                            w = tarjanStack.Pop();
                            onStack.Remove(w);
                            component.Add(w);
                        } while (w != u);

                        if (component.Count >= 2)
                        {
                            foreach (var member in component)
                                cycleMembers.Add(member);
                        }
                    }
                }
            }
        }

        var downstreamBlocked = new HashSet<Guid>(remainingIds);
        downstreamBlocked.ExceptWith(cycleMembers);
        return (cycleMembers, downstreamBlocked);
    }

    private static Dictionary<Guid, IReadOnlyList<Guid>> ComputeAffectedMilestones(
        List<Guid> topoOrder,
        Dictionary<Guid, List<Guid>> outgoing,
        Dictionary<Guid, WorkItem> itemById,
        CancellationToken ct)
    {
        var sets = new Dictionary<Guid, HashSet<Guid>>(topoOrder.Count);
        for (var i = topoOrder.Count - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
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

    /// <summary>
    /// Iterative stack-based critical path enumerator (zero recursion, safe for deep chains).
    /// Caps output at <paramref name="maxPaths"/> and sets <c>HasMore</c> truthfully if more exist.
    /// </summary>
    private static (IReadOnlyList<IReadOnlyList<string>> Paths, bool HasMore) ExtractCriticalPathsIterative(
        List<Guid> topoOrder,
        Dictionary<Guid, List<Guid>> incoming,
        Dictionary<Guid, List<Guid>> outgoing,
        Dictionary<Guid, decimal> es,
        Dictionary<Guid, decimal> ef,
        Dictionary<Guid, bool> isCritical,
        Dictionary<Guid, WorkItem> itemById,
        decimal projectMinDuration,
        int maxPaths,
        CancellationToken ct)
    {
        var results = new List<IReadOnlyList<string>>();
        var hasMore = false;

        // Precompute critical tight successors once: O(V + E).
        var critNextMap = new Dictionary<Guid, List<Guid>>();
        foreach (var u in topoOrder)
        {
            if (!isCritical.GetValueOrDefault(u)) continue;
            var uEf = ef[u];
            var nexts = new List<Guid>();
            foreach (var v in outgoing[u])
            {
                if (isCritical.GetValueOrDefault(v) && es.TryGetValue(v, out var vEs) && uEf == vEs)
                    nexts.Add(v);
            }
            critNextMap[u] = nexts;
        }

        // Start nodes: critical nodes with no critical tight predecessor.
        var startNodes = topoOrder
            .Where(u => isCritical.GetValueOrDefault(u) &&
                !incoming[u].Any(p => isCritical.GetValueOrDefault(p) && ef.TryGetValue(p, out var pEf) && es.TryGetValue(u, out var uEs) && pEf == uEs))
            .ToList();

        var pathKeys = new List<string>();
        var stack = new Stack<(Guid Node, int NextIdx)>();

        foreach (var start in startNodes)
        {
            if (hasMore) break;
            stack.Push((start, 0));
            pathKeys.Add(itemById[start].Key);

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (cur, nextIdx) = stack.Pop();
                var nexts = critNextMap.GetValueOrDefault(cur) ?? [];

                if (nexts.Count == 0)
                {
                    if (ef.TryGetValue(cur, out var endEf) && endEf == projectMinDuration)
                    {
                        if (results.Count < maxPaths)
                            results.Add(pathKeys.ToList());
                        else
                        {
                            hasMore = true;
                            stack.Clear();
                            pathKeys.Clear();
                            break;
                        }
                    }
                    pathKeys.RemoveAt(pathKeys.Count - 1);
                }
                else if (nextIdx < nexts.Count)
                {
                    stack.Push((cur, nextIdx + 1));
                    var child = nexts[nextIdx];
                    stack.Push((child, 0));
                    pathKeys.Add(itemById[child].Key);
                }
                else
                {
                    pathKeys.RemoveAt(pathKeys.Count - 1);
                }
            }
        }

        return (results, hasMore);
    }

    private static TaskDependencyGraphDto BuildNonCpmResult(
        string cpmStatus,
        bool hasCycle,
        IReadOnlyList<string> cycleKeys,
        IReadOnlyList<string> cycleDownstreamKeys,
        List<WorkItem> leafItems,
        List<(Guid DependencyId, Guid SourceId, Guid TargetId, WorkItemDependencyType RelationType, bool IsProjected)> visibleEdges,
        Dictionary<Guid, (decimal? Days, string Source)> durations,
        Dictionary<Guid, List<Guid>> outgoing,
        Dictionary<Guid, List<Guid>> incoming,
        Dictionary<Guid, Milestone> milestoneById,
        IReadOnlyDictionary<Guid, string> userDisplayNames,
        DateOnly scheduleAnchorDate,
        int nodesWithDuration,
        int nodesMissingDuration,
        int deduplicatedParents,
        int excludedCancelled,
        int projectedParentDependencyCount,
        int completedNodeCount,
        int unapprovedBacklogCount,
        int excludedFromProgressCount)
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
            dep.DependencyId, dep.SourceId, itemById[dep.SourceId].Key,
            dep.TargetId, itemById[dep.TargetId].Key,
            dep.RelationType.ToString().ToLowerInvariant(),
            dep.RelationType == WorkItemDependencyType.Blocks,
            false,
            dep.IsProjected)).ToList();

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
            MilestoneSchedules: msSummaries,
            HasMoreCriticalPaths: false,
            CycleImpactedDownstreamKeys: cycleDownstreamKeys,
            ProjectedParentDependencyCount: projectedParentDependencyCount,
            CompletedNodeCount: completedNodeCount,
            UnapprovedBacklogCount: unapprovedBacklogCount,
            ExcludedFromProgressCount: excludedFromProgressCount,
            ScheduleMode: "theoretical_plan_lower_bound",
            RemainingWorkMinimumDurationDays: null);
    }
}
