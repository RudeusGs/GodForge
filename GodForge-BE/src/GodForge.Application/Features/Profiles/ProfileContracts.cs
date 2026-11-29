using GodForge.Application.Common.Models;

namespace GodForge.Application.Features.Profiles;

public sealed record ProfileSocialLinkDto(string Label, string Url);

public sealed record ProfileOrganizationSummaryDto(Guid Id, string Name, string Slug);

public sealed record ProfileProjectCardDto(
    Guid Id,
    Guid OrganizationId,
    string OrganizationName,
    string Name,
    string Slug,
    string? Description,
    string GodotVersion,
    string Visibility,
    string Status,
    int StarsCount,
    bool IsStarredByViewer,
    DateTimeOffset UpdatedAt,
    string? MemberRole = null,
    bool HasContributed = false);

public sealed record ProfileRepositoryCardDto(
    Guid Id,
    Guid ProjectId,
    Guid OrganizationId,
    string OrganizationName,
    string ProjectName,
    string Name,
    string Mode,
    string Provider,
    string DefaultBranch,
    string Status,
    string HistoryBackfillStatus,
    bool HistoryIsComplete,
    int CommitCount,
    int UserCommitCount,
    int StarsCount,
    bool IsStarredByViewer,
    DateTimeOffset? LastSyncedAt,
    DateTimeOffset UpdatedAt);

public sealed record ProfilePinItemDto(
    string Kind, // "project" | "repository"
    int Order,
    ProfileProjectCardDto? Project,
    ProfileRepositoryCardDto? Repository);

public sealed record ProfilePinInputDto(
    string Kind, // "project" | "repository"
    Guid ResourceId);

public sealed record ProfileUserSummaryDto(
    Guid UserId,
    string? Username,
    string DisplayName,
    string? AvatarUrl,
    string? Bio,
    string? CompanyName,
    string? Location,
    bool IsFollowedByViewer,
    DateTimeOffset FollowedAt);

public sealed record ProfileStarItemDto(
    string Kind, // "project" | "repository"
    DateTimeOffset StarredAt,
    ProfileProjectCardDto? Project,
    ProfileRepositoryCardDto? Repository);

public sealed record ProfilePagedResultDto<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalCount,
    bool HasMore);

public sealed record UserProfileDto(
    Guid UserId,
    string? Username,
    string DisplayName,
    string? Email,
    string? AvatarUrl,
    string? Bio,
    string? CompanyName,
    string? Location,
    string? WebsiteUrl,
    IReadOnlyList<ProfileSocialLinkDto> SocialLinks,
    string? StatusEmoji,
    string? StatusMessage,
    string? Timezone,
    string? Locale,
    string ProfileVisibility,
    bool ShowPrivateContributions,
    DateTimeOffset CreatedAt,
    int FollowersCount,
    int FollowingCount,
    int StarredProjectsCount,
    int ProjectsCount,
    int RepositoriesCount,
    bool IsFollowedByViewer,
    bool IsOwner,
    string? ReadmeMarkdown,
    long ReadmeVersion,
    IReadOnlyList<ProfilePinItemDto> PinnedItems,
    IReadOnlyList<ProfileProjectCardDto> PinnedProjects,
    IReadOnlyList<ProfileProjectCardDto> Projects,
    IReadOnlyList<ProfileOrganizationSummaryDto> Organizations,
    string? RedirectedFromUsername = null);

public sealed record ResolvedProfileTargetDto(
    Guid UserId,
    string? CanonicalUsername,
    string? RedirectedFromUsername);

public sealed record UsernameAvailabilityDto(
    string Username,
    bool Available,
    string? ReasonCode);

public sealed record ContributionDayDto(string Date, int Count, int Level);

public sealed record ContributionTimelineItemDto(
    string Date,
    string Month,
    string Category,
    string ContributionType,
    int Count,
    Guid? ProjectId,
    Guid? OrganizationId,
    Guid? RepositoryId,
    string? ProjectName,
    string? RepositoryName,
    bool IsPrivateAnonymous);

public sealed record ContributionMonthGroupDto(
    string Month,
    int TotalCount,
    IReadOnlyList<ContributionTimelineItemDto> Items);

public sealed record ContributionTimelinePageDto(
    IReadOnlyList<ContributionMonthGroupDto> Groups,
    int TotalItems,
    string? NextCursor,
    bool HasMore);

public sealed record ContributedRepositorySummaryDto(
    Guid RepositoryId,
    Guid ProjectId,
    Guid OrganizationId,
    string OrganizationName,
    string ProjectName,
    string RepositoryName,
    int CommitCount);

public sealed record RadarAxisDto(
    string Key,
    bool Supported,
    int? Count,
    double? Percentage);

public sealed record ContributionActivityOverviewDto(
    IReadOnlyList<ContributedRepositorySummaryDto> Repositories,
    int TotalAuthorizedRepositories,
    int PrivateContributionsCount,
    IReadOnlyList<RadarAxisDto> RadarAxes);

public sealed record ContributionMonthTotalDto(string Month, int Count);

public sealed record ContributionWeekdayTotalDto(int DayOfWeek, int Count);

public sealed record ContributionStatisticsDto(
    int ActiveDays,
    int CurrentStreak,
    int LongestStreak,
    IReadOnlyList<ContributionMonthTotalDto> MonthlyContributions,
    IReadOnlyList<ContributionWeekdayTotalDto> WeekdayDistribution,
    string? MostActiveMonth,
    int ContributedRepositoriesCount,
    int ContributedProjectsCount);

public sealed record DeveloperInsightsDto(
    int TotalUserInitiatedActions,
    int AnalysesTriggered,
    int FindingsResolved,
    int ReviewCommentsCreated,
    int ReportsExported,
    int AssetsUploaded,
    int ProjectsCreated);

public sealed record HistorySyncSummaryDto(
    int TotalRepositories,
    int CompletedRepositories,
    int PartialRepositories,
    int PendingRepositories);

public sealed record ContributionCalendarDto(
    string RangeMode, // "last_12_months" | "year"
    int? Year,
    string StartDate,
    string EndDate,
    string Timezone,
    IReadOnlyList<int> AvailableYears,
    int TotalContributions,
    int CurrentStreak,
    int LongestStreak,
    IReadOnlyList<ContributionDayDto> Days,
    ContributionStatisticsDto Statistics,
    ContributionActivityOverviewDto ActivityOverview,
    DeveloperInsightsDto DeveloperInsights,
    HistorySyncSummaryDto HistorySync,
    IReadOnlyList<ContributionTimelineItemDto> RecentActivity);

public sealed record FollowStateDto(bool Following, int FollowersCount);

public sealed record StarStateDto(bool Starred, int StarsCount);

public sealed record AvatarContentDto(byte[] Bytes, string ContentType);

public sealed record ProfileProjectsQueryParams(
    int Page = 1,
    int PageSize = 12,
    string? Search = null,
    string? Sort = "updated",
    string? Ownership = "all", // all | owned | contributed
    string? Status = "all"); // all | active | archived

public sealed record ProfileRepositoriesQueryParams(
    int Page = 1,
    int PageSize = 12,
    string? Search = null,
    string? Sort = "updated");

public sealed record ContributionQueryParams(
    string RangeMode = "last_12_months",
    int? Year = null,
    string? Timezone = null,
    string Category = "git");

public sealed record ContributionTimelineQueryParams(
    string RangeMode = "last_12_months",
    int? Year = null,
    string? Date = null,
    string? Timezone = null,
    string Category = "all",
    string? Cursor = null,
    int PageSize = 20);

public sealed record UpdateProfilePatch(
    string? DisplayName,
    bool HasDisplayName,
    string? Bio,
    bool HasBio,
    string? CompanyName,
    bool HasCompanyName,
    string? Location,
    bool HasLocation,
    string? WebsiteUrl,
    bool HasWebsiteUrl,
    IReadOnlyList<ProfileSocialLinkDto>? SocialLinks,
    bool HasSocialLinks,
    string? StatusEmoji,
    bool HasStatusEmoji,
    string? StatusMessage,
    bool HasStatusMessage,
    string? Timezone,
    bool HasTimezone,
    string? Locale,
    bool HasLocale,
    string? ProfileVisibility,
    bool HasProfileVisibility,
    bool? ShowPrivateContributions,
    bool HasShowPrivateContributions);

public interface IProfileUsernameLookup
{
    Task<IReadOnlyDictionary<Guid, string>> GetUsernamesByUserIdsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RepositoryCommitDto>> EnrichCommitAuthorUsernamesAsync(IReadOnlyList<RepositoryCommitDto> commits, CancellationToken cancellationToken = default);
}

public interface IProfileService
{
    Task<ResolvedProfileTargetDto?> ResolveUsernameAsync(string username, CancellationToken cancellationToken = default);
    Task<UsernameAvailabilityDto> CheckUsernameAvailabilityAsync(string username, Guid? currentUserId, CancellationToken cancellationToken = default);
    Task<string> EnsureUserHasUsernameAsync(Guid userId, string displayName, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<int> BackfillMissingUsernamesAsync(CancellationToken cancellationToken = default);
    Task<UserProfileDto?> GetProfileAsync(Guid targetUserId, Guid? viewerId, string? redirectedFromUsername = null, CancellationToken cancellationToken = default);
    Task<Result<string>> UpdateUsernameAsync(Guid userId, string username, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<Result<UserProfileDto>> UpdateProfileAsync(Guid userId, UpdateProfilePatch patch, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<Result<UserProfileDto>> UploadAvatarAsync(Guid userId, Stream content, string contentType, long length, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<Result<UserProfileDto>> RemoveAvatarAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<AvatarContentDto?> GetAvatarAsync(Guid targetUserId, Guid? viewerId, CancellationToken cancellationToken = default);
}

public interface IProfileReadmeService
{
    Task<Result<UserProfileDto>> UpdateReadmeAsync(Guid userId, string? markdownContent, long? expectedVersion, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<Result<UserProfileDto>> DeleteReadmeAsync(Guid userId, long? expectedVersion, DateTimeOffset now, CancellationToken cancellationToken = default);
}

public interface IProfileResourceService
{
    Task<ProfilePagedResultDto<ProfileProjectCardDto>?> GetProjectsAsync(Guid targetUserId, Guid? viewerId, ProfileProjectsQueryParams query, CancellationToken cancellationToken = default);
    Task<ProfilePagedResultDto<ProfileRepositoryCardDto>?> GetRepositoriesAsync(Guid targetUserId, Guid? viewerId, ProfileRepositoriesQueryParams query, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProfilePinItemDto>?> GetPinsAsync(Guid targetUserId, Guid? viewerId, CancellationToken cancellationToken = default);
    Task<Result<UserProfileDto>> UpdatePinsAsync(Guid userId, IReadOnlyList<ProfilePinInputDto> pins, DateTimeOffset now, CancellationToken cancellationToken = default);
}

public interface IContributionQueryService
{
    Task<ContributionCalendarDto?> GetContributionCalendarAsync(Guid targetUserId, Guid? viewerId, ContributionQueryParams query, CancellationToken cancellationToken = default);
    Task<ContributionTimelinePageDto?> GetContributionTimelineAsync(Guid targetUserId, Guid? viewerId, ContributionTimelineQueryParams query, CancellationToken cancellationToken = default);
}

public interface IProfileSocialService
{
    Task<Result<FollowStateDto>> SetFollowAsync(Guid followerId, Guid targetUserId, bool follow, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<Result<StarStateDto>> SetProjectStarAsync(Guid userId, Guid projectId, bool star, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<Result<StarStateDto>> SetRepositoryStarAsync(Guid userId, Guid repositoryId, bool star, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ProfilePagedResultDto<ProfileUserSummaryDto>?> GetFollowersAsync(Guid targetUserId, Guid? viewerId, int page, int pageSize, string? search, CancellationToken cancellationToken = default);
    Task<ProfilePagedResultDto<ProfileUserSummaryDto>?> GetFollowingAsync(Guid targetUserId, Guid? viewerId, int page, int pageSize, string? search, CancellationToken cancellationToken = default);
    Task<ProfilePagedResultDto<ProfileStarItemDto>?> GetStarsAsync(Guid targetUserId, Guid? viewerId, int page, int pageSize, string? search, CancellationToken cancellationToken = default);
}
