using System.Text.Json;
using System.Text.RegularExpressions;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Delivery;
using GodForge.Application.Features.Delivery.Services;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Delivery;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Delivery;

public sealed partial class DeliveryPlatformService(
    GodForgeDbContext db,
    IAuthorizationService authorization,
    IHostedGitService hostedGit,
    ILinkedRepositoryBrowser linkedBrowser,
    IAuditWriter audit,
    IActivityWriter activity,
    IClock clock,
    IWorkspaceRealtimePublisher? realtime = null) : IDeliveryPlatformService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"@([a-zA-Z0-9][a-zA-Z0-9._-]{1,38})\b", RegexOptions.Compiled)]
    private static partial Regex MentionRegex();

    private async Task<ApplicationError?> RequireProjectReadAsync(Guid actorId, Guid projectId, string notFoundCode, CancellationToken ct)
    {
        if (!await authorization.HasPermissionAsync(actorId, projectId, Permissions.ProjectsRead, ct))
            return ApplicationError.NotFound(notFoundCode, "Resource was not found.");
        return null;
    }

    private async Task<ApplicationError?> RequireActiveProjectMemberAsync(Guid actorId, Guid projectId, string notFoundCode, CancellationToken ct)
    {
        if (!await authorization.HasPermissionAsync(actorId, projectId, Permissions.ProjectsRead, ct))
            return ApplicationError.NotFound(notFoundCode, "Resource was not found.");

        var project = await db.Projects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == projectId && p.DeletedAt == null, ct);
        if (project is null)
            return ApplicationError.NotFound(notFoundCode, "Resource was not found.");
        if (project.Status != ProjectStatus.Active)
            return ApplicationError.Conflict("PROJECT_ARCHIVED", "Archived or inactive projects are read-only.");

        var orgActive = await db.Organizations.AsNoTracking()
            .AnyAsync(o => o.Id == project.OrganizationId && o.DeletedAt == null && o.Status == OrganizationStatus.Active, ct);
        if (!orgActive)
            return ApplicationError.Conflict("ORGANIZATION_NOT_ACTIVE", "Organization is not active.");

        if (!await IsActiveProjectMemberAsync(projectId, actorId, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Active project and organization membership is required.");

        return null;
    }

    private async Task<ApplicationError?> RequireDeliveryPermissionAsync(
        Guid actorId,
        Guid projectId,
        string permission,
        string notFoundCode,
        CancellationToken ct)
    {
        if (!await authorization.HasPermissionAsync(actorId, projectId, Permissions.ProjectsRead, ct))
            return ApplicationError.NotFound(notFoundCode, "Resource was not found.");

        // Block all mutations on archived, deleting, or inactive projects/organizations.
        var project = await db.Projects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == projectId && p.DeletedAt == null, ct);
        if (project is null)
            return ApplicationError.NotFound(notFoundCode, "Resource was not found.");
        if (project.Status != ProjectStatus.Active)
            return ApplicationError.Conflict("PROJECT_ARCHIVED", "Archived or inactive projects are read-only.");

        var orgActive = await db.Organizations.AsNoTracking()
            .AnyAsync(o => o.Id == project.OrganizationId && o.DeletedAt == null && o.Status == OrganizationStatus.Active, ct);
        if (!orgActive)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Organization is not active.");

        if (!await IsActiveProjectMemberAsync(projectId, actorId, ct))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Active project and organization membership is required.");

        if (await HasDeliveryPermissionAsync(actorId, projectId, permission, ct))
            return null;

        return ApplicationError.Forbidden("SECURITY_FORBIDDEN", $"You do not have permission '{permission}' for this project.");
    }

    private async Task<bool> HasDeliveryPermissionAsync(Guid actorId, Guid projectId, string permission, CancellationToken ct)
    {
        if (await authorization.HasPermissionAsync(actorId, projectId, permission, ct))
            return true;

        // Check active delegated permission only if the user is an active member of an active project & org.
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId && p.DeletedAt == null && p.Status == ProjectStatus.Active, ct);
        if (project is null) return false;

        var activeProjectMember = await db.ProjectMembers.AsNoTracking().AnyAsync(
            m => m.ProjectId == projectId && m.UserId == actorId && m.Status == MembershipStatus.Active, ct);
        if (!activeProjectMember) return false;

        var activeOrgMember = await db.OrganizationMembers.AsNoTracking().AnyAsync(
            m => m.OrganizationId == project.OrganizationId && m.UserId == actorId && m.Status == MembershipStatus.Active, ct);
        if (!activeOrgMember) return false;

        return await db.ProjectMemberDelegations.AsNoTracking().AnyAsync(
            d => d.ProjectId == projectId && d.UserId == actorId && d.PermissionKey == permission && d.RevokedAt == null, ct);
    }

    private async Task<bool> IsActiveProjectMemberAsync(Guid projectId, Guid userId, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId && p.DeletedAt == null, ct);
        if (project is null) return false;

        var hasProject = await db.ProjectMembers.AsNoTracking().AnyAsync(
            m => m.ProjectId == projectId && m.UserId == userId && m.Status == MembershipStatus.Active, ct);
        if (!hasProject) return false;

        return await db.OrganizationMembers.AsNoTracking().AnyAsync(
            m => m.OrganizationId == project.OrganizationId && m.UserId == userId && m.Status == MembershipStatus.Active, ct);
    }

    private async Task<bool> IsEligibleReviewerAsync(Guid projectId, Guid userId, CancellationToken ct)
    {
        if (!await IsActiveProjectMemberAsync(projectId, userId, ct))
            return false;
        return await HasDeliveryPermissionAsync(userId, projectId, Permissions.ReviewsCreate, ct) ||
               await HasDeliveryPermissionAsync(userId, projectId, Permissions.ReviewsApprove, ct);
    }

    private async Task<bool> IsEligibleAcceptanceOwnerAsync(Guid projectId, Guid userId, CancellationToken ct)
    {
        if (!await IsActiveProjectMemberAsync(projectId, userId, ct))
            return false;
        return await HasDeliveryPermissionAsync(userId, projectId, Permissions.WorkItemsAccept, ct);
    }

    private async Task<(bool Allowed, bool UsedSingleMemberException, string? ErrorCode, string? ErrorMessage)> CheckAcceptanceAuthorityAsync(
        Guid projectId,
        Guid actorId,
        WorkItem item,
        ProjectDeliveryPolicy policy,
        CancellationToken ct)
    {
        if (!await IsActiveProjectMemberAsync(projectId, actorId, ct))
            return (false, false, "SECURITY_FORBIDDEN", "Active project and organization membership is required to accept work.");

        var hasAcceptPerm = await HasDeliveryPermissionAsync(actorId, projectId, Permissions.WorkItemsAccept, ct);
        var isDesignatedOwner = item.AcceptanceOwnerUserId == actorId && await IsEligibleAcceptanceOwnerAsync(projectId, actorId, ct);
        if (!hasAcceptPerm && !isDesignatedOwner)
            return (false, false, "SECURITY_FORBIDDEN", "You do not have acceptance authority for this work item.");

        // Prevent unauthorized self-acceptance: the primary assignee (or reporter when unassigned) cannot accept their own work
        // unless this is a single-member project with AllowSingleMemberSelfAcceptance explicitly enabled and actor is ProjectOwner.
        var isSelfWork = item.PrimaryAssigneeUserId == actorId ||
                         (item.PrimaryAssigneeUserId is null && item.ReporterUserId == actorId);
        if (!isSelfWork)
            return (true, false, null, null);

        if (policy.AllowSingleMemberSelfAcceptance)
        {
            var activeMemberCount = await db.ProjectMembers.AsNoTracking()
                .CountAsync(m => m.ProjectId == projectId && m.Status == MembershipStatus.Active, ct);
            var isProjectOwner = await db.ProjectMembers.AsNoTracking()
                .AnyAsync(m => m.ProjectId == projectId && m.UserId == actorId && m.Role == ProjectRole.ProjectOwner && m.Status == MembershipStatus.Active, ct);
            if (activeMemberCount <= 1 && isProjectOwner)
                return (true, true, null, null);
        }

        return (false, false, "WORK_ITEM_SELF_ACCEPTANCE_FORBIDDEN",
            "Self-acceptance is prohibited. Another authorized acceptance owner must accept this work item (single-member projects require explicit policy opt-in).");
    }

    private async Task<ProjectDeliveryPolicy> GetOrCreatePolicyAsync(Guid projectId, CancellationToken ct)
    {
        var existing = await db.ProjectDeliveryPolicies.FirstOrDefaultAsync(p => p.ProjectId == projectId, ct);
        if (existing is not null) return existing;

        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, ct);
        var prefix = DerivePrefixFromSlug(project?.Slug);
        var created = ProjectDeliveryPolicy.CreateDefault(projectId, prefix, clock.UtcNow);
        db.ProjectDeliveryPolicies.Add(created);
        try
        {
            await db.SaveChangesAsync(ct);
            return created;
        }
        catch (DbUpdateException)
        {
            db.Entry(created).State = EntityState.Detached;
            return await db.ProjectDeliveryPolicies.FirstOrDefaultAsync(p => p.ProjectId == projectId, ct) ?? created;
        }
    }

    private static string DerivePrefixFromSlug(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return "GF";
        var letters = new string(slug.Where(char.IsAsciiLetter).Take(4).ToArray()).ToUpperInvariant();
        return letters.Length >= 2 ? letters : "GF";
    }

    private async Task<Dictionary<Guid, string>> LoadUserNamesAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var distinct = ids.Where(x => x.HasValue && x.Value != Guid.Empty).Select(x => x!.Value).Distinct().ToList();
        if (distinct.Count == 0) return [];
        return await db.Users.AsNoTracking()
            .Where(u => distinct.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }

    private async Task<List<Guid>> ResolveMentionedActiveMembersAsync(Guid projectId, string content, CancellationToken ct)
    {
        var handles = MentionRegex().Matches(content ?? string.Empty)
            .Select(m => m.Groups[1].Value.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();
        if (handles.Count == 0) return [];

        var activeMemberIds = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.Status == MembershipStatus.Active)
            .Select(m => m.UserId)
            .ToListAsync(ct);
        if (activeMemberIds.Count == 0) return [];

        var byUsername = await db.ProfileUsernames.AsNoTracking()
            .Where(u => activeMemberIds.Contains(u.UserId) && handles.Contains(u.UsernameNormalized))
            .Select(u => u.UserId)
            .ToListAsync(ct);

        var byEmailPrefix = await db.Users.AsNoTracking()
            .Where(u => activeMemberIds.Contains(u.Id) && u.DeletedAt == null && u.Status == UserStatus.Active)
            .Select(u => new { u.Id, u.Email, u.DisplayName })
            .ToListAsync(ct);

        var matched = new HashSet<Guid>(byUsername);
        foreach (var u in byEmailPrefix)
        {
            var local = u.Email.Split('@')[0].ToLowerInvariant();
            if (handles.Contains(local) || handles.Contains(u.DisplayName.Replace(" ", "").ToLowerInvariant()))
                matched.Add(u.Id);
        }

        return matched.ToList();
    }

    private async Task<Guid?> GetProjectOrganizationIdAsync(Guid projectId, CancellationToken ct)
        => await db.Projects.AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => (Guid?)p.OrganizationId)
            .FirstOrDefaultAsync(ct);

    private static string ResolvePreferenceLookupKey(string eventType) => eventType switch
    {
        "discussion_mention" => "discussion_mentioned",
        "discussion_reply" => "discussion_replied",
        "review_requested" => "pr_review_requested",
        "review_submitted" => "pr_review_submitted",
        "changes_requested" => "pr_changes_requested",
        "deadline_upcoming" => "work_item_due_soon",
        "acceptance_requested" => "work_item_awaiting_acceptance",
        "milestone_completed" => "milestone_accepted",
        "member_reassignment_required" => "member_access_revoked",
        _ => eventType
    };

    private Task<bool> SendAuthorizedNotificationAsync(
        Guid recipientUserId,
        Guid projectId,
        string eventType,
        string title,
        string message,
        string link,
        string? dedupeKey,
        CancellationToken ct)
        => SendAuthorizedNotificationAsync(
            recipientUserId,
            projectId,
            eventType,
            title,
            message,
            link,
            dedupeKey,
            actorUserId: null,
            payloadParams: null,
            target: null,
            actionType: null,
            severityOverride: null,
            ct: ct);

    private async Task<bool> SendAuthorizedNotificationAsync(
        Guid recipientUserId,
        Guid projectId,
        string eventType,
        string title,
        string message,
        string? link,
        string? dedupeKey,
        Guid? actorUserId,
        IReadOnlyDictionary<string, string>? payloadParams,
        CanonicalNotificationCatalog.NotificationTargetDto? target,
        string? actionType = null,
        string? severityOverride = null,
        CancellationToken ct = default)
    {
        // Never self-notify the actor who triggered the event.
        if (actorUserId.HasValue && actorUserId.Value == recipientUserId)
            return false;

        // Never send project information to a user whose membership has been revoked.
        if (!await IsActiveProjectMemberAsync(projectId, recipientUserId, ct))
            return false;

        var canonicalEventType = ResolvePreferenceLookupKey(eventType);
        var def = CanonicalNotificationCatalog.Resolve(canonicalEventType);

        // Respect account-level master in-app notification toggle first.
        var userSettings = await db.UserSettings.AsNoTracking()
            .Where(s => s.UserId == recipientUserId)
            .Select(s => new { s.NotificationInApp })
            .FirstOrDefaultAsync(ct);
        if (userSettings is not null && !userSettings.NotificationInApp)
            return false;

        // Respect per-event notification preferences (check both canonical and legacy event key).
        var pref = await db.NotificationPreferences.AsNoTracking()
            .FirstOrDefaultAsync(
                p => p.UserId == recipientUserId && (p.EventType == canonicalEventType || p.EventType == eventType),
                ct);
        if (pref is not null && !pref.InApp)
            return false;

        var normalizedDedupe = string.IsNullOrWhiteSpace(dedupeKey) ? null : dedupeKey.Trim();
        if (normalizedDedupe is not null)
        {
            // Guard against both same-transaction local duplicates and existing DB rows.
            if (db.Notifications.Local.Any(n => n.UserId == recipientUserId && string.Equals(n.DedupeKey, normalizedDedupe, StringComparison.Ordinal)))
                return false;

            var exists = await db.Notifications.AsNoTracking()
                .AnyAsync(n => n.UserId == recipientUserId && n.DedupeKey == normalizedDedupe, ct);
            if (exists) return false;
        }

        if (target is not null && !target.OrganizationId.HasValue)
        {
            var orgId = await GetProjectOrganizationIdAsync(projectId, ct);
            if (orgId.HasValue)
                target = target with { OrganizationId = orgId };
        }

        var canonicalLink = CanonicalNotificationCatalog.BuildCanonicalLink(target) ?? link;
        var payloadJson = CanonicalNotificationCatalog.SerializePayload(
            canonicalEventType,
            payloadParams,
            target,
            actionType);

        db.Notifications.Add(Notification.Create(
            recipientUserId,
            projectId,
            canonicalEventType,
            title,
            message,
            canonicalLink,
            clock.UtcNow,
            normalizedDedupe,
            def.Category,
            severityOverride ?? def.DefaultSeverity,
            payloadJson,
            actorUserId));
        return true;
    }

    private async Task SupersedeStaleDeadlineRemindersAsync(Guid projectId, Guid workItemId, CancellationToken ct)
    {
        var prefix = CanonicalDeadlinePolicy.BuildDeadlineDedupePrefix("wi", workItemId);
        var legacyPrefix1 = $"deadline_upcoming:{workItemId:N}:";
        var legacyPrefix2 = $"work_item_overdue:{workItemId:N}:";
        var now = clock.UtcNow;

        var stale = await db.Notifications
            .Where(n => n.ProjectId == projectId && n.SupersededAt == null && n.DedupeKey != null &&
                (n.DedupeKey.StartsWith(prefix) || n.DedupeKey.StartsWith(legacyPrefix1) || n.DedupeKey.StartsWith(legacyPrefix2)))
            .ToListAsync(ct);

        foreach (var n in stale)
            n.Supersede(now);
    }

    private async Task PublishRealtimeAsync(string eventType, Guid? projectId = null, Guid? userId = null, CancellationToken ct = default)
    {
        if (realtime is null) return;
        try
        {
            await realtime.PublishAsync(new WorkspaceRealtimeEvent(eventType, ProjectId: projectId, UserId: userId, Timestamp: clock.UtcNow), ct);
        }
        catch
        {
            // Realtime push is advisory; persisted state remains authoritative.
        }
    }

    private static IReadOnlyList<string> DeserializeStringList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json, JsonOpts) ?? []; }
        catch (JsonException) { return []; }
    }

    private static IReadOnlyList<Guid> DeserializeGuidList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<Guid>>(json, JsonOpts) ?? []; }
        catch (JsonException) { return []; }
    }

    private static IReadOnlyList<PlanPhaseDto> DeserializePhases(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<PlanPhaseDto>>(json, JsonOpts) ?? []; }
        catch (JsonException) { return []; }
    }

    private static string SerializeJson<T>(T value) => JsonSerializer.Serialize(value, JsonOpts);
}
