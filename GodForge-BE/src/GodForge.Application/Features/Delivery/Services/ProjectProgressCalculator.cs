using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Enums;

namespace GodForge.Application.Features.Delivery.Services;

/// <summary>
/// Pure, deterministic, explainable project &amp; milestone progress calculator (Parts 18 &amp; 19).
/// Never fabricates progress when planned scope is absent, never double-counts parent+child effort,
/// and strictly separates delivery progress from technical health scores or commit counts.
/// </summary>
public static class ProjectProgressCalculator
{
    public sealed record MilestoneProgressDto(
        Guid MilestoneId,
        string Title,
        string Status,
        DateOnly? StartDate,
        DateOnly? TargetDate,
        decimal PlannedEffort,
        decimal AcceptedEffort,
        decimal InProgressEffort,
        decimal BlockedEffort,
        int TotalItems,
        int AcceptedItems,
        int BlockedItems,
        int OverdueItems,
        decimal? OfficialProgressPercent,
        string ProgressState);

    public sealed record ExecutionProgressBreakdownDto(
        decimal BacklogEffort,
        decimal ReadyEffort,
        decimal InProgressEffort,
        decimal PendingReviewEffort,
        decimal ChangesRequestedEffort,
        decimal PendingAcceptanceEffort,
        decimal AcceptedEffort,
        int BacklogCount,
        int ReadyCount,
        int InProgressCount,
        int PendingReviewCount,
        int ChangesRequestedCount,
        int PendingAcceptanceCount,
        int AcceptedCount,
        decimal? ExecutionActivityPercent);

    public sealed record ProjectProgressDto(
        string ProgressState,
        string EstimationMethod,
        string EstimationDisclosure,
        string ProjectTimezone,
        DateOnly AsOfDate,
        decimal TotalCurrentPlannedEffort,
        decimal AcceptedPlannedEffort,
        decimal InProgressEffort,
        decimal ReviewPendingEffort,
        decimal AwaitingAcceptanceEffort,
        decimal BlockedEffort,
        decimal OverdueEffort,
        decimal RemainingEffort,
        decimal ReopenedEffort,
        decimal BaselinePlannedEffort,
        decimal AddedScopeEffort,
        decimal RemovedScopeEffort,
        decimal? OfficialProgressPercent,
        decimal? BaselineProgressPercent,
        decimal? PlannedProgressPercent,
        decimal? ScheduleVariancePercent,
        int EligibleItemCount,
        int UnestimatedItemCount,
        int ExcludedItemCount,
        int CancelledItemCount,
        int DeduplicatedParentCount,
        int OverdueItemCount,
        int BlockedItemCount,
        IReadOnlyList<MilestoneProgressDto> Milestones,
        int UnapprovedBacklogCount = 0,
        ExecutionProgressBreakdownDto? ExecutionBreakdown = null);

    public static DateOnly ResolveProjectDate(DateTimeOffset utcNow, string? timezoneId)
        => CanonicalDeadlinePolicy.ResolveProjectDate(utcNow, timezoneId);

    public static ProjectProgressDto Calculate(
        IReadOnlyList<WorkItem> allWorkItems,
        IReadOnlyList<Milestone> milestones,
        ProjectPlan? plan,
        ProjectPlanVersion? approvedBaseline,
        string configuredEstimationUnit,
        string projectTimezone,
        DateTimeOffset utcNow)
    {
        var today = ResolveProjectDate(utcNow, projectTimezone);
        var cancelledItems = allWorkItems.Where(w => w.Status == WorkItemStatus.Cancelled).ToList();
        var excludedItems = allWorkItems.Where(w => w.Status != WorkItemStatus.Cancelled && w.ExcludeFromProgress).ToList();
        var unapprovedBacklogItems = allWorkItems.Where(w => w.Status != WorkItemStatus.Cancelled && !w.ExcludeFromProgress && !w.IsInApprovedPlan).ToList();
        var activeScopeItems = allWorkItems.Where(w => w.Status != WorkItemStatus.Cancelled && !w.ExcludeFromProgress && w.IsInApprovedPlan).ToList();

        // Prevent parent+child double counting: if a parent item has any active child items,
        // the children represent the granular planned scope and the parent weight is excluded.
        var parentIdsWithActiveChildren = activeScopeItems
            .Where(w => w.ParentWorkItemId.HasValue)
            .Select(w => w.ParentWorkItemId!.Value)
            .ToHashSet();

        var deduplicatedParentCount = 0;
        var leafItems = new List<WorkItem>(activeScopeItems.Count);
        foreach (var item in activeScopeItems)
        {
            if (parentIdsWithActiveChildren.Contains(item.Id))
            {
                deduplicatedParentCount++;
                continue;
            }
            leafItems.Add(item);
        }

        if (leafItems.Count == 0)
        {
            return BuildNotPlanned(
                configuredEstimationUnit,
                projectTimezone,
                today,
                approvedBaseline?.TotalPlannedEffort ?? 0m,
                excludedItems.Count,
                cancelledItems.Count,
                deduplicatedParentCount,
                milestones,
                "No eligible approved planned work items exist for this project.") with
            {
                UnapprovedBacklogCount = unapprovedBacklogItems.Count
            };
        }

        // Determine estimation method without mixing units silently.
        var normalizedUnit = ProjectDeliveryPolicy.NormalizeEstimationUnit(configuredEstimationUnit);
        var matchingEstimated = leafItems.Where(w =>
            w.EstimatedEffort is > 0 &&
            (normalizedUnit == "count" || string.Equals(w.EstimationUnit, normalizedUnit, StringComparison.OrdinalIgnoreCase))).ToList();
        var unestimatedCount = leafItems.Count - matchingEstimated.Count;

        bool useTaskCountFallback;
        string estimationMethod;
        string disclosure;

        if (normalizedUnit == "count")
        {
            useTaskCountFallback = true;
            estimationMethod = "task_count";
            disclosure = "Configured task-count method (each eligible leaf work item has weight 1).";
            unestimatedCount = 0;
        }
        else if (matchingEstimated.Count > 0)
        {
            useTaskCountFallback = false;
            estimationMethod = normalizedUnit;
            disclosure = unestimatedCount > 0
                ? $"Owner-approved '{normalizedUnit}' weights; {unestimatedCount} unestimated leaf work item(s) carry 0 weight until estimated. {deduplicatedParentCount} parent container(s) deduplicated."
                : $"Owner-approved '{normalizedUnit}' weights across all {leafItems.Count} eligible leaf work item(s). {deduplicatedParentCount} parent container(s) deduplicated.";
        }
        else
        {
            // Documented task-count fallback when items exist but none carry estimates yet.
            useTaskCountFallback = true;
            estimationMethod = "task_count_fallback";
            disclosure = $"No leaf work items have '{normalizedUnit}' estimates yet; using documented equal-weight task-count fallback (1 per eligible leaf item).";
        }

        decimal WeightOf(WorkItem w)
        {
            if (useTaskCountFallback) return 1m;
            if (w.EstimatedEffort is > 0 && string.Equals(w.EstimationUnit, normalizedUnit, StringComparison.OrdinalIgnoreCase))
                return w.EstimatedEffort.Value;
            return 0m;
        }

        decimal totalPlanned = 0m;
        decimal accepted = 0m;
        decimal inProgress = 0m;
        decimal reviewPending = 0m;
        decimal awaitingAcceptance = 0m;
        decimal backlogEffort = 0m;
        decimal readyEffort = 0m;
        decimal pureInProgressEffort = 0m;
        decimal changesRequestedEffort = 0m;
        int backlogCount = 0;
        int readyCount = 0;
        int pureInProgressCount = 0;
        int reviewPendingCount = 0;
        int changesRequestedCount = 0;
        int awaitingAcceptanceCount = 0;
        int acceptedCount = 0;
        decimal blocked = 0m;
        decimal overdue = 0m;
        decimal reopened = 0m;
        int overdueItemCount = 0;
        int blockedItemCount = 0;

        foreach (var item in leafItems)
        {
            var weight = WeightOf(item);
            totalPlanned += weight;

            switch (item.Status)
            {
                case WorkItemStatus.Backlog:
                    backlogEffort += weight;
                    backlogCount++;
                    break;
                case WorkItemStatus.Ready:
                    readyEffort += weight;
                    readyCount++;
                    break;
                case WorkItemStatus.Done:
                    accepted += weight;
                    acceptedCount++;
                    break;
                case WorkItemStatus.InProgress:
                    inProgress += weight;
                    pureInProgressEffort += weight;
                    pureInProgressCount++;
                    break;
                case WorkItemStatus.ChangesRequested:
                    inProgress += weight;
                    changesRequestedEffort += weight;
                    changesRequestedCount++;
                    break;
                case WorkItemStatus.InReview:
                    reviewPending += weight;
                    reviewPendingCount++;
                    break;
                case WorkItemStatus.AwaitingAcceptance:
                    awaitingAcceptance += weight;
                    awaitingAcceptanceCount++;
                    break;
            }

            if (item.IsBlocked && item.Status != WorkItemStatus.Done)
            {
                blocked += weight;
                blockedItemCount++;
            }

            if (item.DueDate.HasValue && item.DueDate.Value < today && item.Status != WorkItemStatus.Done)
            {
                overdue += weight;
                overdueItemCount++;
            }

            if (item.WasReopened && item.Status != WorkItemStatus.Done)
            {
                reopened += weight;
            }
        }

        if (totalPlanned <= 0m)
        {
            return BuildNotPlanned(
                estimationMethod,
                projectTimezone,
                today,
                approvedBaseline?.TotalPlannedEffort ?? 0m,
                excludedItems.Count,
                cancelledItems.Count,
                deduplicatedParentCount,
                milestones,
                "Total measurable planned effort is 0.",
                unapprovedBacklogItems.Count);
        }

        var executionStartedEffort = accepted + awaitingAcceptance + reviewPending + inProgress;
        var executionActivityPct = Math.Clamp(Math.Round((executionStartedEffort / totalPlanned) * 100m, 2, MidpointRounding.AwayFromZero), 0m, 100m);
        var executionBreakdown = new ExecutionProgressBreakdownDto(
            backlogEffort,
            readyEffort,
            pureInProgressEffort,
            reviewPending,
            changesRequestedEffort,
            awaitingAcceptance,
            accepted,
            backlogCount,
            readyCount,
            pureInProgressCount,
            reviewPendingCount,
            changesRequestedCount,
            awaitingAcceptanceCount,
            acceptedCount,
            executionActivityPct);

        var officialPct = Math.Clamp(Math.Round((accepted / totalPlanned) * 100m, 2, MidpointRounding.AwayFromZero), 0m, 100m);
        var baselineEffort = approvedBaseline?.TotalPlannedEffort ?? totalPlanned;
        decimal? baselineProgressPct = baselineEffort > 0m
            ? Math.Clamp(Math.Round((accepted / baselineEffort) * 100m, 2, MidpointRounding.AwayFromZero), 0m, 100m)
            : null;
        var addedScope = Math.Max(0m, totalPlanned - baselineEffort);
        var removedScope = Math.Max(0m, baselineEffort - totalPlanned);

        // Compute schedule-based Planned Progress from item/milestone dates or plan dates.
        var plannedProgressPct = ComputePlannedProgressPercent(leafItems, milestones, plan, WeightOf, totalPlanned, today);
        decimal? scheduleVariancePct = plannedProgressPct.HasValue
            ? Math.Round(officialPct - plannedProgressPct.Value, 2, MidpointRounding.AwayFromZero)
            : null;

        // Per-milestone progress.
        var milestoneDtos = new List<MilestoneProgressDto>(milestones.Count);
        foreach (var ms in milestones.OrderBy(m => m.SortOrder).ThenBy(m => m.TargetDate))
        {
            var msItems = leafItems.Where(w => w.MilestoneId == ms.Id).ToList();
            var msPlanned = msItems.Sum(WeightOf);
            var msAccepted = msItems.Where(w => w.Status == WorkItemStatus.Done).Sum(WeightOf);
            var msInProgress = msItems.Where(w => w.Status is WorkItemStatus.InProgress or WorkItemStatus.InReview or WorkItemStatus.ChangesRequested or WorkItemStatus.AwaitingAcceptance).Sum(WeightOf);
            var msBlockedEffort = msItems.Where(w => w.IsBlocked && w.Status != WorkItemStatus.Done).Sum(WeightOf);
            var msAcceptedItems = msItems.Count(w => w.Status == WorkItemStatus.Done);
            var msBlockedItems = msItems.Count(w => w.IsBlocked && w.Status != WorkItemStatus.Done);
            var msOverdueItems = msItems.Count(w => w.DueDate.HasValue && w.DueDate.Value < today && w.Status != WorkItemStatus.Done);
            decimal? msPct = msPlanned > 0m ? Math.Clamp(Math.Round((msAccepted / msPlanned) * 100m, 2, MidpointRounding.AwayFromZero), 0m, 100m) : null;
            var msState = ms.Status == MilestoneStatus.Cancelled ? "cancelled" : msPlanned <= 0m ? "not_planned" : "tracked";

            milestoneDtos.Add(new MilestoneProgressDto(
                ms.Id,
                ms.Title,
                ms.Status.ToString().ToLowerInvariant(),
                ms.StartDate,
                ms.TargetDate,
                msPlanned,
                msAccepted,
                msInProgress,
                msBlockedEffort,
                msItems.Count,
                msAcceptedItems,
                msBlockedItems,
                msOverdueItems,
                msPct,
                msState));
        }

        return new ProjectProgressDto(
            ProgressState: "tracked",
            EstimationMethod: estimationMethod,
            EstimationDisclosure: disclosure,
            ProjectTimezone: projectTimezone,
            AsOfDate: today,
            TotalCurrentPlannedEffort: totalPlanned,
            AcceptedPlannedEffort: accepted,
            InProgressEffort: inProgress,
            ReviewPendingEffort: reviewPending,
            AwaitingAcceptanceEffort: awaitingAcceptance,
            BlockedEffort: blocked,
            OverdueEffort: overdue,
            RemainingEffort: Math.Max(0m, totalPlanned - accepted),
            ReopenedEffort: reopened,
            BaselinePlannedEffort: baselineEffort,
            AddedScopeEffort: addedScope,
            RemovedScopeEffort: removedScope,
            OfficialProgressPercent: officialPct,
            BaselineProgressPercent: baselineProgressPct,
            PlannedProgressPercent: plannedProgressPct,
            ScheduleVariancePercent: scheduleVariancePct,
            EligibleItemCount: leafItems.Count,
            UnestimatedItemCount: unestimatedCount,
            ExcludedItemCount: excludedItems.Count,
            CancelledItemCount: cancelledItems.Count,
            DeduplicatedParentCount: deduplicatedParentCount,
            OverdueItemCount: overdueItemCount,
            BlockedItemCount: blockedItemCount,
            Milestones: milestoneDtos,
            UnapprovedBacklogCount: unapprovedBacklogItems.Count,
            ExecutionBreakdown: executionBreakdown);
    }

    private static decimal? ComputePlannedProgressPercent(
        IReadOnlyList<WorkItem> leafItems,
        IReadOnlyList<Milestone> milestones,
        ProjectPlan? plan,
        Func<WorkItem, decimal> weightOf,
        decimal totalPlanned,
        DateOnly today)
    {
        if (totalPlanned <= 0m) return null;

        var msById = milestones.ToDictionary(m => m.Id);
        decimal expectedEffortByToday = 0m;
        bool hasAnySchedule = false;

        foreach (var item in leafItems)
        {
            var weight = weightOf(item);
            if (weight <= 0m) continue;

            DateOnly? start = item.StartDate;
            DateOnly? end = item.DueDate;
            if ((!start.HasValue || !end.HasValue) && item.MilestoneId.HasValue && msById.TryGetValue(item.MilestoneId.Value, out var ms))
            {
                start ??= ms.StartDate;
                end ??= ms.TargetDate;
            }
            start ??= plan?.PlannedStartDate;
            end ??= plan?.PlannedEndDate;

            if (!end.HasValue) continue;
            hasAnySchedule = true;

            if (today >= end.Value)
            {
                expectedEffortByToday += weight;
            }
            else if (start.HasValue && today > start.Value && end.Value > start.Value)
            {
                var totalDays = end.Value.DayNumber - start.Value.DayNumber;
                var elapsedDays = today.DayNumber - start.Value.DayNumber;
                expectedEffortByToday += weight * ((decimal)elapsedDays / totalDays);
            }
        }

        if (!hasAnySchedule)
        {
            // Fall back to plan-level window only if both dates exist.
            if (plan?.PlannedStartDate is { } ps && plan.PlannedEndDate is { } pe && pe > ps)
            {
                if (today <= ps) return 0m;
                if (today >= pe) return 100m;
                return Math.Round(((decimal)(today.DayNumber - ps.DayNumber) / (pe.DayNumber - ps.DayNumber)) * 100m, 2, MidpointRounding.AwayFromZero);
            }
            return null;
        }

        return Math.Round(Math.Clamp((expectedEffortByToday / totalPlanned) * 100m, 0m, 100m), 2, MidpointRounding.AwayFromZero);
    }

    private static ProjectProgressDto BuildNotPlanned(
        string estimationMethod,
        string timezone,
        DateOnly today,
        decimal baselineEffort,
        int excludedCount,
        int cancelledCount,
        int deduplicatedParents,
        IReadOnlyList<Milestone> milestones,
        string disclosure,
        int unapprovedBacklogCount = 0)
        => new(
            ProgressState: "not_planned",
            EstimationMethod: estimationMethod,
            EstimationDisclosure: disclosure,
            ProjectTimezone: timezone,
            AsOfDate: today,
            TotalCurrentPlannedEffort: 0m,
            AcceptedPlannedEffort: 0m,
            InProgressEffort: 0m,
            ReviewPendingEffort: 0m,
            AwaitingAcceptanceEffort: 0m,
            BlockedEffort: 0m,
            OverdueEffort: 0m,
            RemainingEffort: 0m,
            ReopenedEffort: 0m,
            BaselinePlannedEffort: baselineEffort,
            AddedScopeEffort: 0m,
            RemovedScopeEffort: baselineEffort,
            OfficialProgressPercent: null,
            BaselineProgressPercent: null,
            PlannedProgressPercent: null,
            ScheduleVariancePercent: null,
            EligibleItemCount: 0,
            UnestimatedItemCount: 0,
            ExcludedItemCount: excludedCount,
            CancelledItemCount: cancelledCount,
            DeduplicatedParentCount: deduplicatedParents,
            OverdueItemCount: 0,
            BlockedItemCount: 0,
            Milestones: milestones.Select(m => new MilestoneProgressDto(
                m.Id, m.Title, m.Status.ToString().ToLowerInvariant(), m.StartDate, m.TargetDate,
                0m, 0m, 0m, 0m, 0, 0, 0, 0, null,
                m.Status == MilestoneStatus.Cancelled ? "cancelled" : "not_planned")).ToList(),
            UnapprovedBacklogCount: unapprovedBacklogCount,
            ExecutionBreakdown: new ExecutionProgressBreakdownDto(0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0, 0, 0, 0, 0, 0, null));
}
