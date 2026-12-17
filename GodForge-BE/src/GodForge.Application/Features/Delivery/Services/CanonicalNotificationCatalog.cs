using System.Text.Json;
using System.Text.Json.Serialization;

namespace GodForge.Application.Features.Delivery.Services;

/// <summary>
/// Canonical catalog of GodForge notification events, categories, severities,
/// structured localization payload keys, and allowlisted deep-link targets.
/// </summary>
public static class CanonicalNotificationCatalog
{
    public sealed record EventDefinition(
        string EventType,
        string Category,
        string DefaultSeverity,
        string TitleKey,
        string MessageKey,
        bool DefaultInApp = true,
        bool DefaultEmail = false);

    public sealed record NotificationTargetDto(
        string TargetType,
        Guid? OrganizationId = null,
        Guid? ProjectId = null,
        string? ResourceId = null,
        string? ResourceKey = null,
        string? BranchName = null,
        string? CommitSha = null,
        string? FilePath = null,
        int? StartLine = null,
        int? EndLine = null,
        Guid? ThreadId = null,
        string? Tab = null);

    public sealed record NotificationPayloadDto(
        string TitleKey,
        string MessageKey,
        IReadOnlyDictionary<string, string> Params,
        NotificationTargetDto? Target = null,
        string? ActionType = null);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static readonly IReadOnlyList<EventDefinition> AllEvents =
    [
        new("work_item_assigned", "work_item", "info", "notifications.events.work_item_assigned.title", "notifications.events.work_item_assigned.message"),
        new("work_item_unassigned", "work_item", "info", "notifications.events.work_item_unassigned.title", "notifications.events.work_item_unassigned.message"),
        new("work_item_reassigned", "work_item", "info", "notifications.events.work_item_reassigned.title", "notifications.events.work_item_reassigned.message"),
        new("work_item_status_changed", "work_item", "info", "notifications.events.work_item_status_changed.title", "notifications.events.work_item_status_changed.message"),
        new("work_item_blocked", "work_item", "warning", "notifications.events.work_item_blocked.title", "notifications.events.work_item_blocked.message"),
        new("work_item_unblocked", "work_item", "success", "notifications.events.work_item_unblocked.title", "notifications.events.work_item_unblocked.message"),
        new("work_item_due_soon", "work_item", "warning", "notifications.events.work_item_due_soon.title", "notifications.events.work_item_due_soon.message"),
        new("work_item_due_today", "work_item", "warning", "notifications.events.work_item_due_today.title", "notifications.events.work_item_due_today.message"),
        new("work_item_overdue", "work_item", "critical", "notifications.events.work_item_overdue.title", "notifications.events.work_item_overdue.message"),
        new("work_item_changes_requested", "work_item", "warning", "notifications.events.work_item_changes_requested.title", "notifications.events.work_item_changes_requested.message"),
        new("work_item_awaiting_acceptance", "work_item", "warning", "notifications.events.work_item_awaiting_acceptance.title", "notifications.events.work_item_awaiting_acceptance.message"),
        new("work_item_accepted", "work_item", "success", "notifications.events.work_item_accepted.title", "notifications.events.work_item_accepted.message"),
        new("work_item_rejected", "work_item", "warning", "notifications.events.work_item_rejected.title", "notifications.events.work_item_rejected.message"),
        new("work_item_reopened", "work_item", "warning", "notifications.events.work_item_reopened.title", "notifications.events.work_item_reopened.message"),
        new("dependency_resolved", "work_item", "success", "notifications.events.dependency_resolved.title", "notifications.events.dependency_resolved.message"),
        new("milestone_at_risk", "milestone", "critical", "notifications.events.milestone_at_risk.title", "notifications.events.milestone_at_risk.message"),
        new("milestone_accepted", "milestone", "success", "notifications.events.milestone_accepted.title", "notifications.events.milestone_accepted.message"),
        new("pr_review_requested", "pull_request", "warning", "notifications.events.pr_review_requested.title", "notifications.events.pr_review_requested.message"),
        new("pr_review_submitted", "pull_request", "info", "notifications.events.pr_review_submitted.title", "notifications.events.pr_review_submitted.message"),
        new("pr_changes_requested", "pull_request", "warning", "notifications.events.pr_changes_requested.title", "notifications.events.pr_changes_requested.message"),
        new("pr_approved", "pull_request", "success", "notifications.events.pr_approved.title", "notifications.events.pr_approved.message"),
        new("pr_approval_invalidated", "pull_request", "warning", "notifications.events.pr_approval_invalidated.title", "notifications.events.pr_approval_invalidated.message"),
        new("pr_merged", "pull_request", "success", "notifications.events.pr_merged.title", "notifications.events.pr_merged.message"),
        new("discussion_mentioned", "mention", "info", "notifications.events.discussion_mentioned.title", "notifications.events.discussion_mentioned.message"),
        new("discussion_replied", "discussion", "info", "notifications.events.discussion_replied.title", "notifications.events.discussion_replied.message"),
        new("analysis_completed", "analysis", "success", "notifications.events.analysis_completed.title", "notifications.events.analysis_completed.message"),
        new("analysis_failed", "analysis", "critical", "notifications.events.analysis_failed.title", "notifications.events.analysis_failed.message"),
        new("critical_finding_detected", "analysis", "critical", "notifications.events.critical_finding_detected.title", "notifications.events.critical_finding_detected.message"),
        new("member_access_revoked", "system", "warning", "notifications.events.member_access_revoked.title", "notifications.events.member_access_revoked.message"),
        new("finding_assigned", "analysis", "info", "notifications.events.finding_assigned.title", "notifications.events.finding_assigned.message"),
        new("finding_commented", "discussion", "info", "notifications.events.finding_commented.title", "notifications.events.finding_commented.message")
    ];

    private static readonly Dictionary<string, EventDefinition> ByType = AllEvents.ToDictionary(e => e.EventType, StringComparer.OrdinalIgnoreCase);

    public static EventDefinition Resolve(string eventType)
    {
        if (!string.IsNullOrWhiteSpace(eventType) && ByType.TryGetValue(eventType.Trim(), out var def))
            return def;
        return new EventDefinition(
            eventType?.Trim() ?? "system",
            "system",
            "info",
            "notifications.events.generic.title",
            "notifications.events.generic.message");
    }

    public static string SerializePayload(
        string eventType,
        IReadOnlyDictionary<string, string>? @params = null,
        NotificationTargetDto? target = null,
        string? actionType = null,
        string? titleKeyOverride = null,
        string? messageKeyOverride = null)
    {
        var def = Resolve(eventType);
        var payload = new NotificationPayloadDto(
            TitleKey: string.IsNullOrWhiteSpace(titleKeyOverride) ? def.TitleKey : titleKeyOverride,
            MessageKey: string.IsNullOrWhiteSpace(messageKeyOverride) ? def.MessageKey : messageKeyOverride,
            Params: @params ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Target: target,
            ActionType: actionType);
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    /// <summary>
    /// Builds a canonical organization-aware deep link matching GodForge Vue Router routes.
    /// Frontend deep-link resolver still prefers structured target from payloadJson and validates
    /// against an explicit allowlist.
    /// </summary>
    public static string? BuildCanonicalLink(NotificationTargetDto? target)
    {
        if (target?.ProjectId is null)
            return null;

        var prefix = target.OrganizationId.HasValue
            ? $"/organizations/{target.OrganizationId.Value}/projects/{target.ProjectId.Value}"
            : $"/projects/{target.ProjectId.Value}";

        var query = new List<string>();
        static string Enc(string value) => Uri.EscapeDataString(value);

        return target.TargetType switch
        {
            "work_item" => Build($"{prefix}/work", ("item", target.ResourceKey ?? target.ResourceId), ("tab", target.Tab), ("thread", target.ThreadId?.ToString())),
            "pull_request" => Build($"{prefix}/pull-requests", ("pr", target.ResourceId), ("thread", target.ThreadId?.ToString()), ("file", target.FilePath), ("line", target.StartLine?.ToString())),
            "milestone" => Build($"{prefix}/planning", ("milestone", target.ResourceId), ("tab", target.Tab ?? "milestones")),
            "sprint" => Build($"{prefix}/planning", ("sprint", target.ResourceId), ("tab", target.Tab ?? "sprints")),
            "finding" => Build($"{prefix}/findings", ("finding", target.ResourceKey ?? target.ResourceId), ("branch", target.BranchName), ("thread", target.ThreadId?.ToString())),
            "branch" => Build($"{prefix}/repository", ("branch", target.BranchName ?? target.ResourceKey), ("thread", target.ThreadId?.ToString())),
            "commit" => Build($"{prefix}/repository", ("commit", target.CommitSha ?? target.ResourceId), ("branch", target.BranchName), ("thread", target.ThreadId?.ToString())),
            "file" or "source_range" => Build($"{prefix}/repository",
                ("commit", target.CommitSha),
                ("branch", target.BranchName),
                ("path", target.FilePath ?? target.ResourceId),
                ("line", target.StartLine?.ToString()),
                ("endLine", target.EndLine?.ToString()),
                ("thread", target.ThreadId?.ToString())),
            "job" or "analysis_run" => Build($"{prefix}/jobs", ("job", target.ResourceId)),
            "discussion" => Build($"{prefix}/repository", ("branch", target.BranchName), ("commit", target.CommitSha), ("path", target.FilePath), ("thread", target.ThreadId?.ToString() ?? target.ResourceId)),
            _ => prefix
        };

        string Build(string path, params (string Key, string? Value)[] pairs)
        {
            query.Clear();
            foreach (var (k, v) in pairs)
            {
                if (!string.IsNullOrWhiteSpace(v))
                    query.Add($"{k}={Enc(v)}");
            }
            return query.Count == 0 ? path : $"{path}?{string.Join("&", query)}";
        }
    }
}
