namespace GodForge.Application.Features.Delivery.Services;

/// <summary>
/// Deterministic prioritized Project Risk Analyzer for the Project Command Center.
/// Produces strictly ordered, actionable risks explaining What, Why, Impact, Owner, Action,
/// and exact allowlisted deep-link target. Never fabricates risks or mixes Health Score with Progress.
/// </summary>
public static class ProjectRiskAnalyzer
{
    public sealed record ProjectRiskItemDto(
        string RiskId,
        string Category,
        int PriorityRank,
        string Severity,
        string WhatKey,
        string WhyKey,
        string ImpactKey,
        string ActionKey,
        IReadOnlyDictionary<string, string> Params,
        Guid? OwnerUserId,
        string? OwnerDisplayName,
        CanonicalNotificationCatalog.NotificationTargetDto Target);

    public sealed record RiskInput(
        Guid OrganizationId,
        Guid ProjectId,
        DateOnly ProjectToday,
        DateTimeOffset UtcNow,
        IReadOnlyList<CriticalFindingRiskInput> CriticalFindings,
        IReadOnlyList<BlockedWorkRiskInput> BlockedWorkItems,
        IReadOnlyList<OverdueMilestoneRiskInput> OverdueMilestones,
        IReadOnlyList<UnassignedWorkRiskInput> UnassignedWorkItems,
        IReadOnlyList<OverallocatedMemberRiskInput> OverallocatedMembers,
        IReadOnlyList<PullRequestRiskInput> PullRequests,
        IReadOnlyList<MissingEvidenceRiskInput> MissingEvidenceWorkItems);

    public sealed record CriticalFindingRiskInput(string StableFindingKey, string RuleCode, string? FilePath, string BranchName, Guid? AssigneeUserId, string? AssigneeName, string? CommitSha = null);
    public sealed record BlockedWorkRiskInput(Guid WorkItemId, string Key, string Title, string? BlockedReason, bool IsCriticalPath, string? MilestoneTitle, Guid? AssigneeUserId, string? AssigneeName);
    public sealed record OverdueMilestoneRiskInput(Guid MilestoneId, string Title, DateOnly? TargetDate, int OverdueDays, bool IsProjectedSlip, Guid? OwnerUserId, string? OwnerName);
    public sealed record UnassignedWorkRiskInput(Guid WorkItemId, string Key, string Title, bool NeedsReassignment, string? MilestoneTitle, DateOnly? DueDate);
    public sealed record OverallocatedMemberRiskInput(Guid UserId, string DisplayName, decimal ActiveEffort, decimal EffectiveCapacity, string Unit);
    public sealed record PullRequestRiskInput(Guid PullRequestId, long Number, string Title, DateTimeOffset UpdatedAt, bool IsStaleReview, bool MissingAnalysis, bool MissingApproval, Guid? AuthorUserId, string? AuthorName);
    public sealed record MissingEvidenceRiskInput(Guid WorkItemId, string Key, string Title, string FailingGateSummary, Guid? AssigneeUserId, string? AssigneeName);

    public static IReadOnlyList<ProjectRiskItemDto> Analyze(RiskInput input, int maxItems = 25)
    {
        var risks = new List<ProjectRiskItemDto>();

        // 1. Critical technical findings
        foreach (var f in input.CriticalFindings.Take(5))
        {
            risks.Add(new ProjectRiskItemDto(
                RiskId: $"finding:{f.StableFindingKey}",
                Category: "critical_technical_finding",
                PriorityRank: 1,
                Severity: "critical",
                WhatKey: "delivery.risks.criticalFinding.what",
                WhyKey: "delivery.risks.criticalFinding.why",
                ImpactKey: "delivery.risks.criticalFinding.impact",
                ActionKey: "delivery.risks.criticalFinding.action",
                Params: new Dictionary<string, string>
                {
                    ["rule"] = f.RuleCode,
                    ["file"] = f.FilePath ?? f.StableFindingKey,
                    ["branch"] = f.BranchName
                },
                OwnerUserId: f.AssigneeUserId,
                OwnerDisplayName: f.AssigneeName,
                Target: new("finding", input.OrganizationId, input.ProjectId, f.StableFindingKey, f.StableFindingKey, BranchName: f.BranchName, CommitSha: f.CommitSha)));
        }

        // 2. Blocked critical-path work
        foreach (var b in input.BlockedWorkItems.OrderByDescending(x => x.IsCriticalPath).Take(5))
        {
            risks.Add(new ProjectRiskItemDto(
                RiskId: $"blocked:{b.WorkItemId:N}",
                Category: "blocked_critical_path_work",
                PriorityRank: 2,
                Severity: b.IsCriticalPath ? "critical" : "warning",
                WhatKey: b.IsCriticalPath ? "delivery.risks.blockedCritical.what" : "delivery.risks.blockedWork.what",
                WhyKey: "delivery.risks.blockedWork.why",
                ImpactKey: "delivery.risks.blockedWork.impact",
                ActionKey: "delivery.risks.blockedWork.action",
                Params: new Dictionary<string, string>
                {
                    ["key"] = b.Key,
                    ["title"] = b.Title,
                    ["reason"] = b.BlockedReason ?? "dependency",
                    ["milestone"] = b.MilestoneTitle ?? "-"
                },
                OwnerUserId: b.AssigneeUserId,
                OwnerDisplayName: b.AssigneeName,
                Target: new("work_item", input.OrganizationId, input.ProjectId, b.WorkItemId.ToString(), b.Key, Tab: "dependencies")));
        }

        // 3. Overdue / slipping milestones
        foreach (var ms in input.OverdueMilestones.OrderByDescending(m => m.OverdueDays).Take(5))
        {
            risks.Add(new ProjectRiskItemDto(
                RiskId: $"milestone:{ms.MilestoneId:N}",
                Category: "overdue_milestone",
                PriorityRank: 3,
                Severity: "critical",
                WhatKey: ms.IsProjectedSlip ? "delivery.risks.milestoneSlip.what" : "delivery.risks.overdueMilestone.what",
                WhyKey: "delivery.risks.overdueMilestone.why",
                ImpactKey: "delivery.risks.overdueMilestone.impact",
                ActionKey: "delivery.risks.overdueMilestone.action",
                Params: new Dictionary<string, string>
                {
                    ["milestone"] = ms.Title,
                    ["days"] = Math.Max(1, ms.OverdueDays).ToString(),
                    ["targetDate"] = ms.TargetDate?.ToString("yyyy-MM-dd") ?? "-"
                },
                OwnerUserId: ms.OwnerUserId,
                OwnerDisplayName: ms.OwnerName,
                Target: new("milestone", input.OrganizationId, input.ProjectId, ms.MilestoneId.ToString(), Tab: "milestones")));
        }

        // 4. Unassigned or needs-reassignment work items
        foreach (var u in input.UnassignedWorkItems.Take(5))
        {
            risks.Add(new ProjectRiskItemDto(
                RiskId: $"unassigned:{u.WorkItemId:N}",
                Category: "unassigned_work_item",
                PriorityRank: 4,
                Severity: u.NeedsReassignment ? "warning" : "info",
                WhatKey: u.NeedsReassignment ? "delivery.risks.needsReassignment.what" : "delivery.risks.unassignedWork.what",
                WhyKey: "delivery.risks.unassignedWork.why",
                ImpactKey: "delivery.risks.unassignedWork.impact",
                ActionKey: "delivery.risks.unassignedWork.action",
                Params: new Dictionary<string, string>
                {
                    ["key"] = u.Key,
                    ["title"] = u.Title,
                    ["milestone"] = u.MilestoneTitle ?? "-"
                },
                OwnerUserId: null,
                OwnerDisplayName: null,
                Target: new("work_item", input.OrganizationId, input.ProjectId, u.WorkItemId.ToString(), u.Key, Tab: "overview")));
        }

        // 5. Overallocated members
        foreach (var m in input.OverallocatedMembers.Take(5))
        {
            risks.Add(new ProjectRiskItemDto(
                RiskId: $"overload:{m.UserId:N}",
                Category: "overallocated_member",
                PriorityRank: 5,
                Severity: "warning",
                WhatKey: "delivery.risks.overallocatedMember.what",
                WhyKey: "delivery.risks.overallocatedMember.why",
                ImpactKey: "delivery.risks.overallocatedMember.impact",
                ActionKey: "delivery.risks.overallocatedMember.action",
                Params: new Dictionary<string, string>
                {
                    ["member"] = m.DisplayName,
                    ["active"] = m.ActiveEffort.ToString("0.##"),
                    ["capacity"] = m.EffectiveCapacity.ToString("0.##"),
                    ["unit"] = m.Unit
                },
                OwnerUserId: m.UserId,
                OwnerDisplayName: m.DisplayName,
                Target: new("project", input.OrganizationId, input.ProjectId, Tab: "workload")));
        }

        // 6. Stale pull requests awaiting review
        foreach (var pr in input.PullRequests.Where(p => p.IsStaleReview).Take(5))
        {
            var waitHours = Math.Max(1, (int)Math.Round((input.UtcNow - pr.UpdatedAt).TotalHours));
            risks.Add(new ProjectRiskItemDto(
                RiskId: $"stale-pr:{pr.PullRequestId:N}",
                Category: "stale_pull_request_review",
                PriorityRank: 6,
                Severity: "warning",
                WhatKey: "delivery.risks.stalePr.what",
                WhyKey: "delivery.risks.stalePr.why",
                ImpactKey: "delivery.risks.stalePr.impact",
                ActionKey: "delivery.risks.stalePr.action",
                Params: new Dictionary<string, string>
                {
                    ["number"] = pr.Number.ToString(),
                    ["title"] = pr.Title,
                    ["hours"] = waitHours.ToString()
                },
                OwnerUserId: pr.AuthorUserId,
                OwnerDisplayName: pr.AuthorName,
                Target: new("pull_request", input.OrganizationId, input.ProjectId, pr.PullRequestId.ToString(), $"#{pr.Number}")));
        }

        // 7. PRs missing analysis or valid approval
        foreach (var pr in input.PullRequests.Where(p => p.MissingAnalysis || p.MissingApproval).Take(5))
        {
            risks.Add(new ProjectRiskItemDto(
                RiskId: $"pr-gate:{pr.PullRequestId:N}",
                Category: "pr_missing_analysis_or_approval",
                PriorityRank: 7,
                Severity: "warning",
                WhatKey: pr.MissingAnalysis ? "delivery.risks.prMissingAnalysis.what" : "delivery.risks.prMissingApproval.what",
                WhyKey: "delivery.risks.prGate.why",
                ImpactKey: "delivery.risks.prGate.impact",
                ActionKey: "delivery.risks.prGate.action",
                Params: new Dictionary<string, string>
                {
                    ["number"] = pr.Number.ToString(),
                    ["title"] = pr.Title
                },
                OwnerUserId: pr.AuthorUserId,
                OwnerDisplayName: pr.AuthorName,
                Target: new("pull_request", input.OrganizationId, input.ProjectId, pr.PullRequestId.ToString(), $"#{pr.Number}")));
        }

        // 8. Work items missing acceptance evidence
        foreach (var e in input.MissingEvidenceWorkItems.Take(5))
        {
            risks.Add(new ProjectRiskItemDto(
                RiskId: $"evidence:{e.WorkItemId:N}",
                Category: "missing_acceptance_evidence",
                PriorityRank: 8,
                Severity: "warning",
                WhatKey: "delivery.risks.missingEvidence.what",
                WhyKey: "delivery.risks.missingEvidence.why",
                ImpactKey: "delivery.risks.missingEvidence.impact",
                ActionKey: "delivery.risks.missingEvidence.action",
                Params: new Dictionary<string, string>
                {
                    ["key"] = e.Key,
                    ["title"] = e.Title,
                    ["gate"] = e.FailingGateSummary
                },
                OwnerUserId: e.AssigneeUserId,
                OwnerDisplayName: e.AssigneeName,
                Target: new("work_item", input.OrganizationId, input.ProjectId, e.WorkItemId.ToString(), e.Key, Tab: "acceptance")));
        }

        return risks
            .OrderBy(r => r.PriorityRank)
            .ThenBy(r => r.Severity == "critical" ? 0 : r.Severity == "warning" ? 1 : 2)
            .Take(Math.Clamp(maxItems, 1, 100))
            .ToList();
    }
}
