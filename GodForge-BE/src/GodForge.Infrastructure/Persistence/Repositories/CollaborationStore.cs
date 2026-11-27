using System.Text.Json;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Jobs.DTOs;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Analysis;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories;

public sealed class CollaborationStore(GodForgeDbContext context) : ICollaborationStore
{
    public async Task<PagedResult<FindingWorkflowDto>> GetProjectFindingsAsync(
        Guid projectId, string? status, string? severity, Guid? assigneeId, string? search, int page, int pageSize, CancellationToken ct = default)
    {
        var states = await context.FindingStates.AsNoTracking()
            .Where(f => f.ProjectId == projectId)
            .OrderByDescending(f => f.UpdatedAt)
            .ToListAsync(ct);

        var latestReport = await context.HealthReports.AsNoTracking()
            .Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(ct);

        var latestIssuesByKey = new Dictionary<string, (string Severity, string Category, string Message, string? Recommendation)>(StringComparer.Ordinal);
        if (latestReport is not null)
        {
            var issues = await context.HealthIssues.AsNoTracking().Where(i => i.ReportId == latestReport.Id).ToListAsync(ct);
            foreach (var i in issues)
            {
                var key = DeterministicHealthEngine.ComputeStableKey(i.IssueType, i.FilePath, i.NodePath, i.Message);
                string category = "maintainability";
                string? recommendation = null;
                if (!string.IsNullOrWhiteSpace(i.DetailsJson))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(i.DetailsJson);
                        if (doc.RootElement.TryGetProperty("stableFindingKey", out var k) && k.ValueKind == JsonValueKind.String) key = k.GetString()!;
                        if (doc.RootElement.TryGetProperty("category", out var c) && c.ValueKind == JsonValueKind.String) category = c.GetString()!;
                        if (doc.RootElement.TryGetProperty("recommendation", out var rec) && rec.ValueKind == JsonValueKind.String) recommendation = rec.GetString();
                    }
                    catch (JsonException) { }
                }
                latestIssuesByKey[key] = (i.Severity, category, i.Message, recommendation);
            }
        }

        var commentCounts = await context.Comments.AsNoTracking()
            .Where(c => c.ProjectId == projectId && c.TargetType == "finding" && c.DeletedAt == null)
            .GroupBy(c => c.TargetId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, StringComparer.Ordinal, ct);

        var assigneeIds = states.Where(s => s.AssigneeUserId.HasValue).Select(s => s.AssigneeUserId!.Value).Distinct().ToList();
        var userNames = assigneeIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await context.Users.AsNoTracking().Where(u => assigneeIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);

        var items = states.Select(s =>
        {
            var hasMeta = latestIssuesByKey.TryGetValue(s.StableFindingKey, out var meta);
            var sev = hasMeta ? meta.Severity : (s.Priority == "critical" ? "critical" : s.Priority == "high" ? "warning" : "info");
            return new FindingWorkflowDto(
                s.Id, s.StableFindingKey, s.RuleCode, sev, hasMeta ? meta.Category : "maintainability",
                s.FilePath, s.NodePath, hasMeta ? meta.Message : $"{s.RuleCode} in {s.FilePath ?? "project"}",
                hasMeta ? meta.Recommendation : null, FindingState.ToApiString(s.Status), s.Priority,
                s.AssigneeUserId, s.AssigneeUserId.HasValue ? userNames.GetValueOrDefault(s.AssigneeUserId.Value) : null,
                s.DueDate, s.ResolutionCommitSha, s.ResolutionReason, s.FirstSeenCommitSha, s.LastSeenCommitSha,
                s.Version, commentCounts.GetValueOrDefault(s.StableFindingKey), s.UpdatedAt);
        }).AsEnumerable();

        if (!string.IsNullOrWhiteSpace(status))
        {
            var stNorm = status.Trim().ToLowerInvariant().Replace("-", "_");
            items = items.Where(f => f.Status == stNorm);
        }
        if (!string.IsNullOrWhiteSpace(severity))
            items = items.Where(f => f.Severity.Equals(severity.Trim(), StringComparison.OrdinalIgnoreCase));
        if (assigneeId.HasValue)
            items = items.Where(f => f.AssigneeUserId == assigneeId.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            items = items.Where(f =>
                f.RuleCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                f.Message.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (f.FilePath is not null && f.FilePath.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        var list = items.ToList();
        return new PagedResult<FindingWorkflowDto>(list.Skip((page - 1) * pageSize).Take(pageSize).ToList(), page, pageSize, list.Count);
    }

    public async Task<FindingDetailDto?> GetFindingDetailAsync(Guid projectId, string findingKey, CancellationToken ct = default)
    {
        var all = await GetProjectFindingsAsync(projectId, null, null, null, null, 1, 1000, ct);
        var finding = all.Items.FirstOrDefault(f => f.StableFindingKey.Equals(findingKey, StringComparison.OrdinalIgnoreCase));
        if (finding is null) return null;

        var comments = await context.Comments.AsNoTracking()
            .Where(c => c.ProjectId == projectId && c.TargetType == "finding" && c.TargetId == finding.StableFindingKey && c.DeletedAt == null)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);

        var authorIds = comments.Select(c => c.AuthorId).Distinct().ToList();
        var authors = authorIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await context.Users.AsNoTracking().Where(u => authorIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);

        var commentDtos = comments.Select(c => new FindingCommentDto(c.Id, c.AuthorId, authors.GetValueOrDefault(c.AuthorId, "Member"), c.Content, c.CreatedAt)).ToList();

        var history = await context.FindingStatusHistories.AsNoTracking()
            .Where(h => h.FindingStateId == finding.Id)
            .OrderByDescending(h => h.CreatedAt)
            .Select(h => new FindingStatusHistoryDto(h.Id, h.FromStatus, h.ToStatus, h.ChangedBy, h.Reason, h.CommitSha, h.CreatedAt))
            .ToListAsync(ct);

        return new FindingDetailDto(finding, commentDtos, history);
    }

    public Task<FindingState?> GetFindingStateAsync(Guid projectId, string findingKey, CancellationToken ct = default)
        => context.FindingStates.FirstOrDefaultAsync(f => f.ProjectId == projectId && f.StableFindingKey == findingKey, ct);

    public async Task AddFindingStatusHistoryAsync(FindingStatusHistory history, CancellationToken ct = default)
        => await context.FindingStatusHistories.AddAsync(history, ct);

    public async Task AddCommentAsync(Comment comment, CancellationToken ct = default)
        => await context.Comments.AddAsync(comment, ct);

    public async Task<PagedResult<NotificationItemDto>> GetUserNotificationsAsync(Guid userId, bool unreadOnly, int page, int pageSize, CancellationToken ct = default)
    {
        var query = context.Notifications.AsNoTracking().Where(n => n.UserId == userId);
        if (unreadOnly) query = query.Where(n => !n.IsRead);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(n => n.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(n => new NotificationItemDto(n.Id, n.ProjectId, n.Type, n.Title, n.Message, n.Link, n.IsRead, n.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<NotificationItemDto>(items, page, pageSize, total);
    }

    public Task<int> GetUnreadNotificationCountAsync(Guid userId, CancellationToken ct = default)
        => context.Notifications.AsNoTracking().CountAsync(n => n.UserId == userId && !n.IsRead, ct);

    public async Task<bool> MarkNotificationReadAsync(Guid userId, Guid notificationId, CancellationToken ct = default)
    {
        var n = await context.Notifications.FirstOrDefaultAsync(x => x.Id == notificationId && x.UserId == userId, ct);
        if (n is null) return false;
        n.MarkAsRead();
        return true;
    }

    public async Task MarkAllNotificationsReadAsync(Guid userId, CancellationToken ct = default)
    {
        var unread = await context.Notifications.Where(n => n.UserId == userId && !n.IsRead).ToListAsync(ct);
        foreach (var n in unread) n.MarkAsRead();
    }

    public async Task AddNotificationAsync(Notification notification, CancellationToken ct = default)
        => await context.Notifications.AddAsync(notification, ct);

    public async Task<ProjectDashboardDto?> GetProjectDashboardAsync(Guid projectId, DateTimeOffset now, CancellationToken ct = default)
    {
        var project = await context.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId && p.DeletedAt == null, ct);
        if (project is null) return null;

        var repo = await context.GitRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.ProjectId == projectId && r.DeletedAt == null, ct);
        var recentReports = await context.HealthReports.AsNoTracking()
            .Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedAt)
            .Take(15)
            .ToListAsync(ct);

        var latestReport = recentReports.FirstOrDefault();
        int structS = latestReport?.Score ?? 0, depS = latestReport?.Score ?? 0, assetS = latestReport?.Score ?? 0, secS = latestReport?.Score ?? 0, maintS = latestReport?.Score ?? 0;
        if (latestReport?.SummaryJson is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(latestReport.SummaryJson);
                if (doc.RootElement.TryGetProperty("categories", out var cat))
                {
                    if (cat.TryGetProperty("structure", out var s)) structS = s.GetInt32();
                    if (cat.TryGetProperty("dependency", out var d)) depS = d.GetInt32();
                    if (cat.TryGetProperty("asset", out var a)) assetS = a.GetInt32();
                    if (cat.TryGetProperty("security", out var sec)) secS = sec.GetInt32();
                    if (cat.TryGetProperty("maintainability", out var m)) maintS = m.GetInt32();
                }
            }
            catch (JsonException) { }
        }

        var snapIds = recentReports.Select(r => r.SnapshotId).Distinct().ToList();
        var snapMap = snapIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await context.RepositorySnapshots.AsNoTracking().Where(s => snapIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.CommitHash, ct);

        var trend = recentReports.AsEnumerable().Reverse().Select(r =>
        {
            var sha = snapMap.GetValueOrDefault(r.SnapshotId, "unknown");
            return new HealthTrendPointDto(sha, sha.Length >= 8 ? sha[..8] : sha, r.Score, r.CriticalCount, r.WarningCount, r.InfoCount, r.CreatedAt);
        }).ToList();

        var latestMeta = await context.MetadataRuns.AsNoTracking().Where(m => m.ProjectId == projectId).OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(ct);
        var latestGraph = await context.DependencyGraphSnapshots.AsNoTracking().Where(g => g.ProjectId == projectId).OrderByDescending(g => g.CreatedAt).FirstOrDefaultAsync(ct);
        var findingStates = await context.FindingStates.AsNoTracking().Where(f => f.ProjectId == projectId).Select(f => f.Status).ToListAsync(ct);
        var vaultCount = await context.VaultAssets.AsNoTracking().CountAsync(v => v.ProjectId == projectId && v.DeletedAt == null, ct);

        var recentJobs = (await context.Jobs.AsNoTracking().Where(j => j.ProjectId == projectId).OrderByDescending(j => j.CreatedAt).Take(8).ToListAsync(ct))
            .Select(JobDto.From).ToList();
        var recentActs = await context.Activities.AsNoTracking().Where(a => a.ProjectId == projectId).OrderByDescending(a => a.CreatedAt).Take(10)
            .Select(a => new DashboardActivityItemDto(a.Id, a.Action, a.TargetType, a.TargetId, a.Status.ToString(), a.CreatedAt))
            .ToListAsync(ct);

        return new ProjectDashboardDto(
            project.Id, project.Name, project.Slug, project.GodotVersion,
            repo?.Mode.ToString(), repo?.GitRepositoryStatus.ToString(), repo?.DefaultBranch, repo?.CurrentCommitHash, repo?.LastSyncedAt,
            latestReport?.Score ?? project.HealthScore, structS, depS, assetS, secS, maintS,
            latestReport?.CriticalCount ?? 0, latestReport?.WarningCount ?? 0, latestReport?.InfoCount ?? 0,
            findingStates.Count(s => s is FindingWorkflowStatus.Open or FindingWorkflowStatus.InProgress or FindingWorkflowStatus.Reopened),
            findingStates.Count(s => s == FindingWorkflowStatus.Resolved),
            latestMeta?.SceneCount ?? 0, latestMeta?.ScriptCount ?? 0, latestMeta?.AssetCount ?? 0,
            latestMeta?.DependencyCount ?? latestGraph?.EdgeCount ?? 0, latestGraph?.CycleCount ?? 0,
            vaultCount, trend, recentJobs, recentActs, now);
    }

    public async Task<PagedResult<ReportExportDto>> GetReportExportsAsync(Guid projectId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = context.ReportExports.AsNoTracking().Where(r => r.ProjectId == projectId);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(r => r.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new ReportExportDto(r.Id, r.ProjectId, r.Type, r.Format, r.Status.ToString(), r.BaseCommitSha, r.HeadCommitSha, r.ProvenanceJson, r.ExpiresAt, r.CreatedAt, r.JobId, null, r.OutputLocale, r.IncludeAiAdvisory))
            .ToListAsync(ct);
        return new PagedResult<ReportExportDto>(items, page, pageSize, total);
    }

    public Task<ReportExport?> GetReportExportByIdAsync(Guid projectId, Guid reportId, CancellationToken ct = default)
        => context.ReportExports.FirstOrDefaultAsync(r => r.ProjectId == projectId && r.Id == reportId, ct);

    public Task<ReportExport?> GetReportExportByJobIdAsync(Guid jobId, CancellationToken ct = default)
        => context.ReportExports.FirstOrDefaultAsync(r => r.JobId == jobId, ct);

    public async Task AddPendingReportExportAsync(ReportExport export, CancellationToken ct = default)
        => await context.ReportExports.AddAsync(export, ct);

    public async Task AddArtifactAsync(Artifact artifact, CancellationToken ct = default)
        => await context.Artifacts.AddAsync(artifact, ct);

    public async Task AddReportExportAsync(ReportExport export, Artifact artifact, CancellationToken ct = default)
    {
        await context.Artifacts.AddAsync(artifact, ct);
        await context.ReportExports.AddAsync(export, ct);
    }

    public async Task AddArtifactAccessLogAsync(ArtifactAccessLog log, CancellationToken ct = default)
        => await context.ArtifactAccessLogs.AddAsync(log, ct);

    public Task<Artifact?> GetArtifactByIdAsync(Guid artifactId, CancellationToken ct = default)
        => context.Artifacts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == artifactId, ct);
}
