using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.Profiles;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
public sealed class ProfilesController(IMediator mediator, ICurrentUser currentUser, IProfileService profileService) : BaseApiController
{
    public sealed record UpdateUsernameRequest(string Username);

    public sealed record UpdateReadmeRequest(string? MarkdownContent, long? ExpectedVersion = null);

    public sealed record UpdatePinsRequest(
        IReadOnlyList<Guid>? ProjectIds = null,
        IReadOnlyList<ProfilePinInputDto>? Items = null);

    private void ApplyViewerSafeCacheHeaders()
    {
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.Vary = "Authorization";
    }

    [HttpGet("/api/v1/profiles/me")]
    [ProducesResponseType(typeof(ApiResponse<UserProfileDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyProfile(CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new GetMyProfileQuery(RequireActorId(currentUser)), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("/api/v1/profiles/usernames/check")]
    [ProducesResponseType(typeof(ApiResponse<UsernameAvailabilityDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> CheckUsername([FromQuery] string username, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new CheckUsernameAvailabilityQuery(username, currentUser.Id), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("/api/v1/profiles/{username}")]
    [ProducesResponseType(typeof(ApiResponse<UserProfileDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByUsername(string username, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new GetProfileByUsernameQuery(username, currentUser.Id), cancellationToken));
    }

    [HttpGet("/api/v1/profiles/me/contributions")]
    [ProducesResponseType(typeof(ApiResponse<ContributionCalendarDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyContributions(
        [FromQuery] string? range,
        [FromQuery] int? year,
        [FromQuery] string? timezone,
        CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        var query = new ContributionQueryParams(
            RangeMode: string.IsNullOrWhiteSpace(range) ? (year.HasValue ? "year" : "last_12_months") : range,
            Year: year,
            Timezone: timezone);
        return HandleResult(await mediator.Send(new GetProfileContributionsQuery(RequireActorId(currentUser), null, RequireActorId(currentUser), query), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("/api/v1/profiles/{username}/contributions")]
    [ProducesResponseType(typeof(ApiResponse<ContributionCalendarDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetContributionsByUsername(
        string username,
        [FromQuery] string? range,
        [FromQuery] int? year,
        [FromQuery] string? timezone,
        CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        var query = new ContributionQueryParams(
            RangeMode: string.IsNullOrWhiteSpace(range) ? (year.HasValue ? "year" : "last_12_months") : range,
            Year: year,
            Timezone: timezone);
        return HandleResult(await mediator.Send(new GetProfileContributionsQuery(null, username, currentUser.Id, query), cancellationToken));
    }

    [HttpGet("/api/v1/profiles/me/timeline")]
    [ProducesResponseType(typeof(ApiResponse<ContributionTimelinePageDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyTimeline(
        [FromQuery] string? range,
        [FromQuery] int? year,
        [FromQuery] string? date,
        [FromQuery] string? timezone,
        [FromQuery] string? category,
        [FromQuery] string? cursor,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        var actorId = RequireActorId(currentUser);
        var query = new ContributionTimelineQueryParams(
            string.IsNullOrWhiteSpace(range) ? (year.HasValue ? "year" : "last_12_months") : range,
            year, date, timezone, category ?? "all", cursor, pageSize);
        return HandleResult(await mediator.Send(new GetProfileTimelineQuery(actorId, null, actorId, query), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("/api/v1/profiles/{username}/timeline")]
    [ProducesResponseType(typeof(ApiResponse<ContributionTimelinePageDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTimelineByUsername(
        string username,
        [FromQuery] string? range,
        [FromQuery] int? year,
        [FromQuery] string? date,
        [FromQuery] string? timezone,
        [FromQuery] string? category,
        [FromQuery] string? cursor,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        var query = new ContributionTimelineQueryParams(
            string.IsNullOrWhiteSpace(range) ? (year.HasValue ? "year" : "last_12_months") : range,
            year, date, timezone, category ?? "all", cursor, pageSize);
        return HandleResult(await mediator.Send(new GetProfileTimelineQuery(null, username, currentUser.Id, query), cancellationToken));
    }

    [HttpGet("/api/v1/profiles/me/projects")]
    [ProducesResponseType(typeof(ApiResponse<ProfilePagedResultDto<ProfileProjectCardDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyProjects(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 12,
        [FromQuery] string? q = null,
        [FromQuery] string? sort = "updated",
        [FromQuery] string? ownership = "all",
        [FromQuery] string? status = "all",
        CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        var actorId = RequireActorId(currentUser);
        return HandleResult(await mediator.Send(new GetProfileProjectsQuery(actorId, null, actorId, new(page, pageSize, q, sort, ownership, status)), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("/api/v1/profiles/{username}/projects")]
    [ProducesResponseType(typeof(ApiResponse<ProfilePagedResultDto<ProfileProjectCardDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetProjectsByUsername(
        string username,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 12,
        [FromQuery] string? q = null,
        [FromQuery] string? sort = "updated",
        [FromQuery] string? ownership = "all",
        [FromQuery] string? status = "all",
        CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new GetProfileProjectsQuery(null, username, currentUser.Id, new(page, pageSize, q, sort, ownership, status)), cancellationToken));
    }

    [HttpGet("/api/v1/profiles/me/repositories")]
    [ProducesResponseType(typeof(ApiResponse<ProfilePagedResultDto<ProfileRepositoryCardDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyRepositories(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 12,
        [FromQuery] string? q = null,
        [FromQuery] string? sort = "updated",
        CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        var actorId = RequireActorId(currentUser);
        return HandleResult(await mediator.Send(new GetProfileRepositoriesQuery(actorId, null, actorId, new(page, pageSize, q, sort)), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("/api/v1/profiles/{username}/repositories")]
    [ProducesResponseType(typeof(ApiResponse<ProfilePagedResultDto<ProfileRepositoryCardDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRepositoriesByUsername(
        string username,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 12,
        [FromQuery] string? q = null,
        [FromQuery] string? sort = "updated",
        CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new GetProfileRepositoriesQuery(null, username, currentUser.Id, new(page, pageSize, q, sort)), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("/api/v1/profiles/{username}/pins")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ProfilePinItemDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPinsByUsername(string username, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new GetProfilePinsQuery(null, username, currentUser.Id), cancellationToken));
    }

    [HttpGet("/api/v1/profiles/me/followers")]
    [ProducesResponseType(typeof(ApiResponse<ProfilePagedResultDto<ProfileUserSummaryDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyFollowers([FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? q = null, CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        var actorId = RequireActorId(currentUser);
        return HandleResult(await mediator.Send(new GetProfileFollowersQuery(actorId, null, actorId, page, pageSize, q), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("/api/v1/profiles/{username}/followers")]
    [ProducesResponseType(typeof(ApiResponse<ProfilePagedResultDto<ProfileUserSummaryDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFollowersByUsername(string username, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? q = null, CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new GetProfileFollowersQuery(null, username, currentUser.Id, page, pageSize, q), cancellationToken));
    }

    [HttpGet("/api/v1/profiles/me/following")]
    [ProducesResponseType(typeof(ApiResponse<ProfilePagedResultDto<ProfileUserSummaryDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyFollowing([FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? q = null, CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        var actorId = RequireActorId(currentUser);
        return HandleResult(await mediator.Send(new GetProfileFollowingQuery(actorId, null, actorId, page, pageSize, q), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("/api/v1/profiles/{username}/following")]
    [ProducesResponseType(typeof(ApiResponse<ProfilePagedResultDto<ProfileUserSummaryDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFollowingByUsername(string username, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? q = null, CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new GetProfileFollowingQuery(null, username, currentUser.Id, page, pageSize, q), cancellationToken));
    }

    [HttpGet("/api/v1/profiles/me/stars")]
    [ProducesResponseType(typeof(ApiResponse<ProfilePagedResultDto<ProfileStarItemDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyStars([FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? q = null, CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        var actorId = RequireActorId(currentUser);
        return HandleResult(await mediator.Send(new GetProfileStarsQuery(actorId, null, actorId, page, pageSize, q), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("/api/v1/profiles/{username}/stars")]
    [ProducesResponseType(typeof(ApiResponse<ProfilePagedResultDto<ProfileStarItemDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStarsByUsername(string username, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? q = null, CancellationToken cancellationToken = default)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new GetProfileStarsQuery(null, username, currentUser.Id, page, pageSize, q), cancellationToken));
    }

    [HttpPost("/api/v1/profiles/me/username")]
    [HttpPut("/api/v1/profiles/me/username")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateUsername([FromBody] UpdateUsernameRequest request, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        var result = await mediator.Send(new UpdateProfileUsernameCommand(RequireActorId(currentUser), request.Username), cancellationToken);
        return result.IsSuccess
            ? Ok(new ApiResponse<object> { Data = new { username = result.Value }, Meta = new ApiMeta { CorrelationId = CorrelationId } })
            : HandleResult(result);
    }

    /// <summary>
    /// Updates profile fields using explicit JSON property presence so omitted fields (like timezone or locale) are preserved.
    /// </summary>
    [HttpPut("/api/v1/profiles/me")]
    [HttpPatch("/api/v1/profiles/me")]
    [ProducesResponseType(typeof(ApiResponse<UserProfileDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateProfile([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        if (body.ValueKind != JsonValueKind.Object)
            return HandleResult(Result<UserProfileDto>.Failure(ApplicationError.Validation("VALIDATION_ERROR", "Profile update payload must be a JSON object.")));

        static bool TryProp(JsonElement obj, string name, out JsonElement val)
        {
            foreach (var p in obj.EnumerateObject())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    val = p.Value;
                    return true;
                }
            }
            val = default;
            return false;
        }

        static string? AsString(JsonElement el) => el.ValueKind == JsonValueKind.String ? el.GetString() : null;

        var hasDisplayName = TryProp(body, "displayName", out var dnEl);
        var hasBio = TryProp(body, "bio", out var bioEl);
        var hasCompany = TryProp(body, "companyName", out var compEl);
        var hasLocation = TryProp(body, "location", out var locEl);
        var hasWebsite = TryProp(body, "websiteUrl", out var webEl);
        var hasSocial = TryProp(body, "socialLinks", out var socEl);
        var hasEmoji = TryProp(body, "statusEmoji", out var emojiEl);
        var hasStatus = TryProp(body, "statusMessage", out var statusEl);
        var hasTimezone = TryProp(body, "timezone", out var tzEl);
        var hasLocale = TryProp(body, "locale", out var loclEl);
        var hasVisibility = TryProp(body, "profileVisibility", out var visEl);
        var hasShowPrivate = TryProp(body, "showPrivateContributions", out var privEl);

        IReadOnlyList<ProfileSocialLinkDto>? socialLinks = null;
        if (hasSocial && socEl.ValueKind == JsonValueKind.Array)
        {
            socialLinks = JsonSerializer.Deserialize<ProfileSocialLinkDto[]>(socEl.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        bool? showPrivate = null;
        if (hasShowPrivate && privEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            showPrivate = privEl.GetBoolean();

        var cmd = new UpdateMyProfileCommand(
            ActorId: RequireActorId(currentUser),
            DisplayName: hasDisplayName ? AsString(dnEl) : null,
            Bio: hasBio ? AsString(bioEl) : null,
            CompanyName: hasCompany ? AsString(compEl) : null,
            Location: hasLocation ? AsString(locEl) : null,
            WebsiteUrl: hasWebsite ? AsString(webEl) : null,
            SocialLinks: socialLinks,
            StatusEmoji: hasEmoji ? AsString(emojiEl) : null,
            StatusMessage: hasStatus ? AsString(statusEl) : null,
            Timezone: hasTimezone ? AsString(tzEl) : null,
            Locale: hasLocale ? AsString(loclEl) : null,
            ProfileVisibility: hasVisibility ? AsString(visEl) : null,
            ShowPrivateContributions: showPrivate,
            HasDisplayName: hasDisplayName,
            HasBio: hasBio,
            HasCompanyName: hasCompany,
            HasLocation: hasLocation,
            HasWebsiteUrl: hasWebsite,
            HasSocialLinks: hasSocial,
            HasStatusEmoji: hasEmoji,
            HasStatusMessage: hasStatus,
            HasTimezone: hasTimezone,
            HasLocale: hasLocale,
            HasProfileVisibility: hasVisibility,
            HasShowPrivateContributions: hasShowPrivate);

        return HandleResult(await mediator.Send(cmd, cancellationToken));
    }

    [HttpPut("/api/v1/profiles/me/readme")]
    [RequestSizeLimit(131072)]
    [ProducesResponseType(typeof(ApiResponse<UserProfileDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateReadme([FromBody] UpdateReadmeRequest request, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new UpdateMyProfileReadmeCommand(RequireActorId(currentUser), request.MarkdownContent, request.ExpectedVersion), cancellationToken));
    }

    [HttpDelete("/api/v1/profiles/me/readme")]
    [ProducesResponseType(typeof(ApiResponse<UserProfileDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteReadme([FromQuery] long? expectedVersion, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new DeleteMyProfileReadmeCommand(RequireActorId(currentUser), expectedVersion), cancellationToken));
    }

    [HttpPut("/api/v1/profiles/me/pins")]
    [ProducesResponseType(typeof(ApiResponse<UserProfileDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdatePins([FromBody] UpdatePinsRequest request, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        var items = request.Items is not null
            ? request.Items
            : (request.ProjectIds ?? []).Select(id => new ProfilePinInputDto("project", id)).ToList();
        return HandleResult(await mediator.Send(new UpdateMyProfilePinsCommand(RequireActorId(currentUser), items), cancellationToken));
    }

    [HttpPost("/api/v1/profiles/me/avatar")]
    [RequestSizeLimit(2_621_440)]
    [ProducesResponseType(typeof(ApiResponse<UserProfileDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UploadAvatar(IFormFile? file, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        if (file is null || file.Length == 0)
            return HandleResult(Result<UserProfileDto>.Failure(ApplicationError.Validation("PROFILE_AVATAR_INVALID", "Please select a valid image file.")));

        await using var stream = file.OpenReadStream();
        return HandleResult(await mediator.Send(new UploadMyAvatarCommand(RequireActorId(currentUser), stream, file.ContentType ?? "", file.Length), cancellationToken));
    }

    [HttpDelete("/api/v1/profiles/me/avatar")]
    [ProducesResponseType(typeof(ApiResponse<UserProfileDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> RemoveAvatar(CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new RemoveMyAvatarCommand(RequireActorId(currentUser)), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("/api/v1/profiles/{userId:guid}/avatar")]
    public async Task<IActionResult> GetAvatar(Guid userId, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        var avatar = await profileService.GetAvatarAsync(userId, currentUser.Id, cancellationToken);
        if (avatar is null)
            return NotFound();
        return File(avatar.Bytes, avatar.ContentType);
    }

    [HttpPut("/api/v1/profiles/{username}/follow")]
    [ProducesResponseType(typeof(ApiResponse<FollowStateDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Follow(string username, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new SetFollowUserCommand(RequireActorId(currentUser), username, true), cancellationToken));
    }

    [HttpDelete("/api/v1/profiles/{username}/follow")]
    [ProducesResponseType(typeof(ApiResponse<FollowStateDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Unfollow(string username, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new SetFollowUserCommand(RequireActorId(currentUser), username, false), cancellationToken));
    }

    [HttpPut("/api/v1/projects/{projectId:guid}/star")]
    [ProducesResponseType(typeof(ApiResponse<StarStateDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> StarProject(Guid projectId, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new SetProjectStarCommand(RequireActorId(currentUser), projectId, true), cancellationToken));
    }

    [HttpDelete("/api/v1/projects/{projectId:guid}/star")]
    [ProducesResponseType(typeof(ApiResponse<StarStateDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UnstarProject(Guid projectId, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new SetProjectStarCommand(RequireActorId(currentUser), projectId, false), cancellationToken));
    }

    [HttpPut("/api/v1/repositories/{repositoryId:guid}/star")]
    [ProducesResponseType(typeof(ApiResponse<StarStateDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> StarRepository(Guid repositoryId, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new SetRepositoryStarCommand(RequireActorId(currentUser), repositoryId, true), cancellationToken));
    }

    [HttpDelete("/api/v1/repositories/{repositoryId:guid}/star")]
    [ProducesResponseType(typeof(ApiResponse<StarStateDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UnstarRepository(Guid repositoryId, CancellationToken cancellationToken)
    {
        ApplyViewerSafeCacheHeaders();
        return HandleResult(await mediator.Send(new SetRepositoryStarCommand(RequireActorId(currentUser), repositoryId, false), cancellationToken));
    }
}
