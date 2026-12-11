using System.Text.Json;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Delivery;
using GodForge.Application.Features.Jobs.DTOs;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories;

public sealed class CollaborationStore(GodForgeDbContext context, IDeliveryPlatformService? delivery = null) : ICollaborationStore
{
    private sealed record IssueMetadata(string Key, string Severity, string Category, string Message, string? Recommendation);

    public Task<PagedResult<FindingWorkflowDto>> GetProjectFindingsAsync(
        Guid projectId, string? status, string? severity, Guid? assigneeId, string? search, int page, int pageSize, CancellationToken ct = default)
        => QueryFindingsAsync(projectId, null, status, severity, assigneeId, search, page, pageSize, ct);

    private async Task<PagedResult<FindingWorkflowDto>> QueryFindingsAsync(
        Guid projectId, string? key, string? status, string? severity, Guid? assigneeId, string? search, int page, int pageSize, CancellationToken ct)
    {
        var states = context.FindingStates.AsNoTracking().Where(f => f.ProjectId == projectId);
        if (key is not null)
            states = states.Where(f => f.StableFindingKey == key);
        if (!string.IsNullOrWhiteSpace(status))
        {
            FindingWorkflowStatus parsed;
            try { parsed = FindingState.ParseStatus(status); }
            catch (ArgumentException) { return new([], page, pageSize, 0); }
            states = states.Where(f => f.Status == parsed);
        }
        if (assigneeId.HasValue)
            states = states.Where(f => f.AssigneeUserId == assigneeId);

        // Older reports lack the persisted key. Match their original SHA-256 prefix in PostgreSQL.
        var metadata = context.Database.SqlQuery<IssueMetadata>($"""
            SELECT DISTINCT ON (key)
                COALESCE(details->>'stableFindingKey', left(encode(sha256(convert_to(
                    concat(issue_type, '|', file_path, '|', node_path, '|', message), 'UTF8')), 'hex'), 16)) AS key,
                severity AS severity, COALESCE(details->>'category', 'maintainability') AS category,
                message AS message, details->>'recommendation' AS recommendation
            FROM analysis.health_issues
            WHERE report_id = (SELECT id FROM analysis.health_reports WHERE project_id = {projectId}
                               ORDER BY created_at DESC, id DESC LIMIT 1)
            ORDER BY key, id
            """);
        var rows = from state in states
                   join issue in metadata on state.StableFindingKey equals issue.Key into matches
                   from issue in matches.DefaultIfEmpty()
                   select new
                   {
                       State = state,
                       Severity = issue.Severity ?? (state.Priority == "critical" ? "critical" : state.Priority == "high" ? "warning" : "info"),
                       Category = issue.Category ?? "maintainability",
                       Message = issue.Message ?? (state.RuleCode + " in " + (state.FilePath ?? "project")),
                       issue.Recommendation
                   };
        if (!string.IsNullOrWhiteSpace(severity))
        {
            var normalized = severity.Trim().ToLowerInvariant();
            rows = rows.Where(row => row.Severity.ToLower() == normalized);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            rows = rows.Where(row => row.Message.ToLower().Contains(term) || row.State.RuleCode.ToLower().Contains(term)
                || (row.State.FilePath != null && row.State.FilePath.ToLower().Contains(term)));
        }

        var total = await rows.CountAsync(ct);
        var items = await rows.OrderByDescending(row => row.State.UpdatedAt).ThenBy(row => row.State.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(row => new FindingWorkflowDto(
                row.State.Id, row.State.StableFindingKey, row.State.RuleCode, row.Severity, row.Category,
                row.State.FilePath, row.State.NodePath, row.Message, row.Recommendation, FindingState.ToApiString(row.State.Status),
                row.State.Priority, row.State.AssigneeUserId, context.Users.Where(u => u.Id == row.State.AssigneeUserId)
                    .Select(u => u.DisplayName).FirstOrDefault(), row.State.DueDate, row.State.ResolutionCommitSha,
                row.State.ResolutionReason, row.State.FirstSeenCommitSha, row.State.LastSeenCommitSha, row.State.Version,
                context.Comments.Count(c => c.ProjectId == projectId && c.TargetType == "finding" &&
                    c.TargetId == row.State.StableFindingKey && c.DeletedAt == null), row.State.UpdatedAt)).ToListAsync(ct);
        return new(items, page, pageSize, total);
    }

    public async Task<FindingDetailDto?> GetFindingDetailAsync(Guid projectId, string findingKey, CancellationToken ct = default)
    {
        var result = await QueryFindingsAsync(projectId, findingKey.ToLowerInvariant(), null, null, null, null, 1, 1, ct);
        var finding = result.Items.SingleOrDefault();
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
            .Select(n => new NotificationItemDto(n.Id, n.ProjectId, n.Type, n.Type == "finding_assigned" ? "Finding assigned" : n.Type == "finding_commented" ? "New finding comment" : n.Title,
                n.Type == "finding_assigned" || n.Type == "finding_commented" ? "Open the project to see details." : n.Message, n.Link, n.IsRead, n.CreatedAt))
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

        // Prefer default-branch health reports so feature-branch analyses never silently replace default-branch project quality (Section 5).
        List<Domain.Entities.Analysis.HealthReport> recentReports = [];
        if (repo is not null && !string.IsNullOrWhiteSpace(repo.DefaultBranch))
        {
            recentReports = await (
                from r in context.HealthReports.AsNoTracking()
                join s in context.RepositorySnapshots.AsNoTracking() on r.SnapshotId equals s.Id
                where r.ProjectId == projectId && (s.BranchName == repo.DefaultBranch || s.BranchName == null)
                orderby r.CreatedAt descending
                select r
            ).Take(15).ToListAsync(ct);
        }
        if (recentReports.Count == 0)
        {
            recentReports = await context.HealthReports.AsNoTracking()
                .Where(r => r.ProjectId == projectId)
                .OrderByDescending(r => r.CreatedAt)
                .Take(15)
                .ToListAsync(ct);
        }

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

        var deliverySummary = delivery is not null
            ? await delivery.BuildOwnerDeliveryDashboardSummaryAsync(projectId, ct)
            : null;

        return new ProjectDashboardDto(
            project.Id, project.Name, project.Slug, project.GodotVersion,
            repo?.Mode.ToString(), repo?.GitRepositoryStatus.ToString(), repo?.DefaultBranch, repo?.CurrentCommitHash, repo?.LastSyncedAt,
            latestReport?.Score ?? project.HealthScore, structS, depS, assetS, secS, maintS,
            latestReport?.CriticalCount ?? 0, latestReport?.WarningCount ?? 0, latestReport?.InfoCount ?? 0,
            findingStates.Count(s => s is FindingWorkflowStatus.Open or FindingWorkflowStatus.InProgress or FindingWorkflowStatus.Reopened),
            findingStates.Count(s => s == FindingWorkflowStatus.Resolved),
            latestMeta?.SceneCount ?? 0, latestMeta?.ScriptCount ?? 0, latestMeta?.AssetCount ?? 0,
            latestMeta?.DependencyCount ?? latestGraph?.EdgeCount ?? 0, latestGraph?.CycleCount ?? 0,
            vaultCount, trend, recentJobs, recentActs, now, deliverySummary);
    }

    public async Task<PagedResult<ReportExportDto>> GetReportExportsAsync(Guid projectId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = context.ReportExports.AsNoTracking()
            .Where(r => r.ProjectId == projectId && r.Type != "ai_context_export");
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(r => r.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new ReportExportDto(r.Id, r.ProjectId, r.Type, r.Format, r.Status.ToString(), r.BaseCommitSha, r.HeadCommitSha, r.ProvenanceJson, r.ExpiresAt, r.CreatedAt, r.JobId, null, r.OutputLocale, r.IncludeAiAdvisory))
            .ToListAsync(ct);
        return new PagedResult<ReportExportDto>(items, page, pageSize, total);
    }

    public async Task<PagedResult<ReportExport>> GetReportExportsByTypeAsync(Guid projectId, string type, int page, int pageSize, CancellationToken ct = default)
    {
        var query = context.ReportExports.AsNoTracking()
            .Where(r => r.ProjectId == projectId && r.Type == type);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(r => r.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return new PagedResult<ReportExport>(items, page, pageSize, total);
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
