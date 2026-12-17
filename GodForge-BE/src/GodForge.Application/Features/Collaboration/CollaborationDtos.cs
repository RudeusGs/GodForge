using GodForge.Application.Common.Models;
using GodForge.Application.Features.Delivery;
using GodForge.Application.Features.Intelligence.DTOs;
using GodForge.Application.Features.Jobs.DTOs;
using GodForge.Domain.Entities.Collab;
using GodForge.Domain.Entities.Storage;

namespace GodForge.Application.Features.Collaboration;

public sealed record FindingCommentDto(
    Guid Id,
    Guid AuthorId,
    string AuthorDisplayName,
    string Content,
    DateTimeOffset CreatedAt);

public sealed record FindingStatusHistoryDto(
    Guid Id,
    string FromStatus,
    string ToStatus,
    Guid ChangedBy,
    string? Reason,
    string? CommitSha,
    DateTimeOffset CreatedAt);

public sealed record FindingWorkflowDto(
    Guid Id,
    string StableFindingKey,
    string RuleCode,
    string Severity,
    string Category,
    string? FilePath,
    string? NodePath,
    string Message,
    string? Recommendation,
    string Status,
    string Priority,
    Guid? AssigneeUserId,
    string? AssigneeDisplayName,
    DateTimeOffset? DueDate,
    string? ResolutionCommitSha,
    string? ResolutionReason,
    string? FirstSeenCommitSha,
    string? LastSeenCommitSha,
    int Version,
    int CommentCount,
    DateTimeOffset UpdatedAt);

public sealed record FindingDetailDto(
    FindingWorkflowDto Finding,
    IReadOnlyList<FindingCommentDto> Comments,
    IReadOnlyList<FindingStatusHistoryDto> History);

public sealed record NotificationItemDto(
    Guid Id,
    Guid? ProjectId,
    string Type,
    string Title,
    string Message,
    string? Link,
    bool IsRead,
    DateTimeOffset CreatedAt,
    string Category = "system",
    string Severity = "info",
    string PayloadJson = "{}",
    Guid? ActorUserId = null,
    string? ActorDisplayName = null,
    bool IsArchived = false,
    DateTimeOffset? ReadAt = null,
    Guid? OrganizationId = null,
    string? ProjectName = null);

public sealed record ActionRequiredItemDto(
    string Id,
    string ActionType,
    string Severity,
    Guid OrganizationId,
    Guid ProjectId,
    string ProjectName,
    string TitleKey,
    string ReasonKey,
    IReadOnlyDictionary<string, string> Params,
    DateTimeOffset? DueOrUpdatedAt,
    GodForge.Application.Features.Delivery.Services.CanonicalNotificationCatalog.NotificationTargetDto Target);

public sealed record ActionRequiredSummaryDto(
    int TotalCount,
    int PendingReviewCount,
    int AwaitingAcceptanceCount,
    int ChangesRequestedCount,
    int OverdueOrDueTodayCount,
    int BlockedWorkCount,
    IReadOnlyList<ActionRequiredItemDto> Items);

public sealed record HealthTrendPointDto(
    string CommitSha,
    string ShortSha,
    int Score,
    int CriticalCount,
    int WarningCount,
    int InfoCount,
    DateTimeOffset AnalyzedAt);

public sealed record ProjectDashboardDto(
    Guid ProjectId,
    string ProjectName,
    string ProjectSlug,
    string? GodotVersion,
    string? RepositoryMode,
    string? RepositoryStatus,
    string? DefaultBranch,
    string? LatestCommitSha,
    DateTimeOffset? LastSyncedAt,
    int? LatestHealthScore,
    int StructureScore,
    int DependencyScore,
    int AssetScore,
    int SecurityScore,
    int MaintainabilityScore,
    int CriticalFindings,
    int WarningFindings,
    int InfoFindings,
    int OpenFindings,
    int ResolvedFindings,
    int SceneCount,
    int ScriptCount,
    int AssetCount,
    int DependencyCount,
    int CycleCount,
    int VaultAssetCount,
    IReadOnlyList<HealthTrendPointDto> HealthTrend,
    IReadOnlyList<JobDto> RecentJobs,
    IReadOnlyList<DashboardActivityItemDto> RecentActivities,
    DateTimeOffset GeneratedAt,
    OwnerDeliveryDashboardSummaryDto? DeliverySummary = null);

public sealed record DashboardActivityItemDto(
    Guid Id,
    string Action,
    string? TargetType,
    string? TargetId,
    string Status,
    DateTimeOffset CreatedAt);

public sealed record ReportExportDto(
    Guid Id,
    Guid ProjectId,
    string Type,
    string Format,
    string Status,
    string? BaseCommitSha,
    string? HeadCommitSha,
    string? ProvenanceJson,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt,
    Guid? JobId = null,
    string? Sha256Checksum = null,
    string? OutputLocale = null,
    bool IncludeAiAdvisory = true);

public interface ICollaborationStore
{
    Task<PagedResult<FindingWorkflowDto>> GetProjectFindingsAsync(Guid projectId, string? status, string? severity, Guid? assigneeId, string? search, int page, int pageSize, CancellationToken ct = default);
    Task<FindingDetailDto?> GetFindingDetailAsync(Guid projectId, string findingKey, CancellationToken ct = default);
    Task<FindingState?> GetFindingStateAsync(Guid projectId, string findingKey, CancellationToken ct = default);
    Task AddFindingStatusHistoryAsync(FindingStatusHistory history, CancellationToken ct = default);
    Task AddCommentAsync(Comment comment, CancellationToken ct = default);
    Task<PagedResult<NotificationItemDto>> GetUserNotificationsAsync(
        Guid userId,
        bool unreadOnly,
        int page,
        int pageSize,
        CancellationToken ct = default,
        string? category = null,
        Guid? projectId = null,
        bool includeArchived = false);
    Task<int> GetUnreadNotificationCountAsync(Guid userId, CancellationToken ct = default);
    Task<bool> MarkNotificationReadAsync(Guid userId, Guid notificationId, CancellationToken ct = default);
    Task<bool> MarkNotificationUnreadAsync(Guid userId, Guid notificationId, CancellationToken ct = default);
    Task<bool> ArchiveNotificationAsync(Guid userId, Guid notificationId, CancellationToken ct = default);
    Task MarkAllNotificationsReadAsync(Guid userId, CancellationToken ct = default);
    Task<ActionRequiredSummaryDto> GetActionRequiredAsync(Guid userId, Guid? projectId = null, int limit = 50, CancellationToken ct = default);
    Task AddNotificationAsync(Notification notification, CancellationToken ct = default);
    Task<ProjectDashboardDto?> GetProjectDashboardAsync(Guid projectId, DateTimeOffset now, CancellationToken ct = default);
    Task<PagedResult<ReportExportDto>> GetReportExportsAsync(Guid projectId, int page, int pageSize, CancellationToken ct = default);
    Task<PagedResult<ReportExport>> GetReportExportsByTypeAsync(Guid projectId, string type, int page, int pageSize, CancellationToken ct = default);
    Task<ReportExport?> GetReportExportByIdAsync(Guid projectId, Guid reportId, CancellationToken ct = default);
    Task<ReportExport?> GetReportExportByJobIdAsync(Guid jobId, CancellationToken ct = default);
    Task AddPendingReportExportAsync(ReportExport export, CancellationToken ct = default);
    Task AddArtifactAsync(Artifact artifact, CancellationToken ct = default);
    Task AddReportExportAsync(ReportExport export, Artifact artifact, CancellationToken ct = default);
    Task AddArtifactAccessLogAsync(ArtifactAccessLog log, CancellationToken ct = default);
    Task<Artifact?> GetArtifactByIdAsync(Guid artifactId, CancellationToken ct = default);
}

public interface IReportDocumentBuilder
{
    (byte[] Bytes, string ContentType, string Extension, string ProvenanceJson) BuildReport(
        string format,
        string organizationName,
        string projectName,
        string? repositoryCloneUrl,
        RevisionHealthDto? health,
        RevisionComparisonDto? comparison,
        DateTimeOffset generatedAt,
        GodForge.Application.Features.Analysis.DTOs.AiAdvisoryResponseDto? aiAdvisory = null,
        string outputLocale = GodForge.Domain.Common.OutputLocales.Default,
        bool aiAdvisoryMissingForLocale = false);
}
