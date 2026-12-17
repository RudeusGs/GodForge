using FluentValidation;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Domain.Entities.Identity;
using MediatR;

namespace GodForge.Application.Features.Profiles;

public interface IProfileRegistrationProvisioner
{
    Task ProvisionForNewUserAsync(Guid userId, string displayName, DateTimeOffset now, CancellationToken cancellationToken = default);
}

public static class ProfileValidationRules
{
    public static readonly HashSet<string> AllowedVisibilities = new(StringComparer.Ordinal) { "public", "authenticated", "private" };
    public static readonly HashSet<string> AllowedLocales = new(StringComparer.OrdinalIgnoreCase) { "vi-VN", "en-US", "vi", "en" };

    public static bool IsSafeOptionalHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return true;
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }

    public static bool IsValidOptionalTimezone(string? timezone)
    {
        if (string.IsNullOrWhiteSpace(timezone)) return true;
        var trimmed = timezone.Trim();
        if (trimmed.Length > 80) return false;
        return TimeZoneInfo.TryFindSystemTimeZoneById(trimmed, out _);
    }

    public static bool IsValidOptionalLocale(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale)) return true;
        return AllowedLocales.Contains(locale.Trim());
    }

    public static TimeZoneInfo ResolveTimeZoneOrUtc(string? timezone, out string canonicalId)
    {
        if (!string.IsNullOrWhiteSpace(timezone))
        {
            var trimmed = timezone.Trim();
            if (TimeZoneInfo.TryFindSystemTimeZoneById(trimmed, out var tz))
            {
                canonicalId = trimmed;
                return tz;
            }
        }

        canonicalId = "UTC";
        return TimeZoneInfo.Utc;
    }
}

// --- Queries ---

public sealed record GetMyProfileQuery(Guid ActorId) : IRequest<Result<UserProfileDto>>;

public sealed class GetMyProfileQueryHandler(IProfileService service, IClock clock)
    : IRequestHandler<GetMyProfileQuery, Result<UserProfileDto>>
{
    public async Task<Result<UserProfileDto>> Handle(GetMyProfileQuery request, CancellationToken cancellationToken)
    {
        var profile = await service.GetProfileAsync(request.ActorId, request.ActorId, null, cancellationToken);
        if (profile is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        if (string.IsNullOrWhiteSpace(profile.Username))
        {
            await service.EnsureUserHasUsernameAsync(request.ActorId, profile.DisplayName, clock.UtcNow, cancellationToken);
            profile = await service.GetProfileAsync(request.ActorId, request.ActorId, null, cancellationToken);
        }

        return profile is null
            ? ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.")
            : profile;
    }
}

public sealed record GetProfileByUsernameQuery(string Username, Guid? ViewerId) : IRequest<Result<UserProfileDto>>;

public sealed class GetProfileByUsernameQueryHandler(IProfileService service)
    : IRequestHandler<GetProfileByUsernameQuery, Result<UserProfileDto>>
{
    public async Task<Result<UserProfileDto>> Handle(GetProfileByUsernameQuery request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Username))
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        var resolved = await service.ResolveUsernameAsync(request.Username, cancellationToken);
        if (resolved is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        var profile = await service.GetProfileAsync(resolved.UserId, request.ViewerId, resolved.RedirectedFromUsername, cancellationToken);
        return profile is null
            ? ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.")
            : profile;
    }
}

public sealed record CheckUsernameAvailabilityQuery(string Username, Guid? CurrentUserId) : IRequest<Result<UsernameAvailabilityDto>>;

public sealed class CheckUsernameAvailabilityQueryHandler(IProfileService service)
    : IRequestHandler<CheckUsernameAvailabilityQuery, Result<UsernameAvailabilityDto>>
{
    public async Task<Result<UsernameAvailabilityDto>> Handle(CheckUsernameAvailabilityQuery request, CancellationToken cancellationToken)
        => await service.CheckUsernameAvailabilityAsync(request.Username, request.CurrentUserId, cancellationToken);
}

public sealed record GetProfileContributionsQuery(
    Guid? TargetUserId,
    string? Username,
    Guid? ViewerId,
    ContributionQueryParams Params) : IRequest<Result<ContributionCalendarDto>>;

public sealed class GetProfileContributionsQueryHandler(IProfileService profiles, IContributionQueryService contributions)
    : IRequestHandler<GetProfileContributionsQuery, Result<ContributionCalendarDto>>
{
    public async Task<Result<ContributionCalendarDto>> Handle(GetProfileContributionsQuery request, CancellationToken cancellationToken)
    {
        var userId = request.TargetUserId;
        if (userId is null)
        {
            if (string.IsNullOrWhiteSpace(request.Username))
                return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");
            var resolved = await profiles.ResolveUsernameAsync(request.Username, cancellationToken);
            if (resolved is null)
                return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");
            userId = resolved.UserId;
        }

        if (request.Params.Year.HasValue && (request.Params.Year < 1970 || request.Params.Year > DateTimeOffset.UtcNow.Year + 1))
            return ApplicationError.Validation("PROFILE_YEAR_INVALID", "Requested year is out of valid range.");

        var result = await contributions.GetContributionCalendarAsync(userId.Value, request.ViewerId, request.Params, cancellationToken);
        return result is null
            ? ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.")
            : result;
    }
}

public sealed record GetProfileTimelineQuery(
    Guid? TargetUserId,
    string? Username,
    Guid? ViewerId,
    ContributionTimelineQueryParams Params) : IRequest<Result<ContributionTimelinePageDto>>;

public sealed class GetProfileTimelineQueryHandler(IProfileService profiles, IContributionQueryService contributions)
    : IRequestHandler<GetProfileTimelineQuery, Result<ContributionTimelinePageDto>>
{
    public async Task<Result<ContributionTimelinePageDto>> Handle(GetProfileTimelineQuery request, CancellationToken cancellationToken)
    {
        var userId = request.TargetUserId;
        if (userId is null)
        {
            if (string.IsNullOrWhiteSpace(request.Username))
                return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");
            var resolved = await profiles.ResolveUsernameAsync(request.Username, cancellationToken);
            if (resolved is null)
                return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");
            userId = resolved.UserId;
        }

        var result = await contributions.GetContributionTimelineAsync(userId.Value, request.ViewerId, request.Params, cancellationToken);
        return result is null
            ? ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.")
            : result;
    }
}

public sealed record GetProfileProjectsQuery(Guid? TargetUserId, string? Username, Guid? ViewerId, ProfileProjectsQueryParams Params)
    : IRequest<Result<ProfilePagedResultDto<ProfileProjectCardDto>>>;

public sealed class GetProfileProjectsQueryHandler(IProfileService profiles, IProfileResourceService resources)
    : IRequestHandler<GetProfileProjectsQuery, Result<ProfilePagedResultDto<ProfileProjectCardDto>>>
{
    public async Task<Result<ProfilePagedResultDto<ProfileProjectCardDto>>> Handle(GetProfileProjectsQuery request, CancellationToken cancellationToken)
    {
        var userId = request.TargetUserId ?? (string.IsNullOrWhiteSpace(request.Username) ? null : (await profiles.ResolveUsernameAsync(request.Username, cancellationToken))?.UserId);
        if (userId is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        var result = await resources.GetProjectsAsync(userId.Value, request.ViewerId, request.Params, cancellationToken);
        return result is null ? ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.") : result;
    }
}

public sealed record GetProfileRepositoriesQuery(Guid? TargetUserId, string? Username, Guid? ViewerId, ProfileRepositoriesQueryParams Params)
    : IRequest<Result<ProfilePagedResultDto<ProfileRepositoryCardDto>>>;

public sealed class GetProfileRepositoriesQueryHandler(IProfileService profiles, IProfileResourceService resources)
    : IRequestHandler<GetProfileRepositoriesQuery, Result<ProfilePagedResultDto<ProfileRepositoryCardDto>>>
{
    public async Task<Result<ProfilePagedResultDto<ProfileRepositoryCardDto>>> Handle(GetProfileRepositoriesQuery request, CancellationToken cancellationToken)
    {
        var userId = request.TargetUserId ?? (string.IsNullOrWhiteSpace(request.Username) ? null : (await profiles.ResolveUsernameAsync(request.Username, cancellationToken))?.UserId);
        if (userId is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        var result = await resources.GetRepositoriesAsync(userId.Value, request.ViewerId, request.Params, cancellationToken);
        return result is null ? ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.") : result;
    }
}

public sealed record GetProfilePinsQuery(Guid? TargetUserId, string? Username, Guid? ViewerId)
    : IRequest<Result<IReadOnlyList<ProfilePinItemDto>>>;

public sealed class GetProfilePinsQueryHandler(IProfileService profiles, IProfileResourceService resources)
    : IRequestHandler<GetProfilePinsQuery, Result<IReadOnlyList<ProfilePinItemDto>>>
{
    public async Task<Result<IReadOnlyList<ProfilePinItemDto>>> Handle(GetProfilePinsQuery request, CancellationToken cancellationToken)
    {
        var userId = request.TargetUserId ?? (string.IsNullOrWhiteSpace(request.Username) ? null : (await profiles.ResolveUsernameAsync(request.Username, cancellationToken))?.UserId);
        if (userId is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        var result = await resources.GetPinsAsync(userId.Value, request.ViewerId, cancellationToken);
        return result is null ? ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.") : Result<IReadOnlyList<ProfilePinItemDto>>.Success(result);
    }
}

public sealed record GetProfileFollowersQuery(Guid? TargetUserId, string? Username, Guid? ViewerId, int Page, int PageSize, string? Search)
    : IRequest<Result<ProfilePagedResultDto<ProfileUserSummaryDto>>>;

public sealed class GetProfileFollowersQueryHandler(IProfileService profiles, IProfileSocialService social)
    : IRequestHandler<GetProfileFollowersQuery, Result<ProfilePagedResultDto<ProfileUserSummaryDto>>>
{
    public async Task<Result<ProfilePagedResultDto<ProfileUserSummaryDto>>> Handle(GetProfileFollowersQuery request, CancellationToken cancellationToken)
    {
        var userId = request.TargetUserId ?? (string.IsNullOrWhiteSpace(request.Username) ? null : (await profiles.ResolveUsernameAsync(request.Username, cancellationToken))?.UserId);
        if (userId is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        var result = await social.GetFollowersAsync(userId.Value, request.ViewerId, request.Page, request.PageSize, request.Search, cancellationToken);
        return result is null ? ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.") : result;
    }
}

public sealed record GetProfileFollowingQuery(Guid? TargetUserId, string? Username, Guid? ViewerId, int Page, int PageSize, string? Search)
    : IRequest<Result<ProfilePagedResultDto<ProfileUserSummaryDto>>>;

public sealed class GetProfileFollowingQueryHandler(IProfileService profiles, IProfileSocialService social)
    : IRequestHandler<GetProfileFollowingQuery, Result<ProfilePagedResultDto<ProfileUserSummaryDto>>>
{
    public async Task<Result<ProfilePagedResultDto<ProfileUserSummaryDto>>> Handle(GetProfileFollowingQuery request, CancellationToken cancellationToken)
    {
        var userId = request.TargetUserId ?? (string.IsNullOrWhiteSpace(request.Username) ? null : (await profiles.ResolveUsernameAsync(request.Username, cancellationToken))?.UserId);
        if (userId is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        var result = await social.GetFollowingAsync(userId.Value, request.ViewerId, request.Page, request.PageSize, request.Search, cancellationToken);
        return result is null ? ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.") : result;
    }
}

public sealed record GetProfileStarsQuery(Guid? TargetUserId, string? Username, Guid? ViewerId, int Page, int PageSize, string? Search)
    : IRequest<Result<ProfilePagedResultDto<ProfileStarItemDto>>>;

public sealed class GetProfileStarsQueryHandler(IProfileService profiles, IProfileSocialService social)
    : IRequestHandler<GetProfileStarsQuery, Result<ProfilePagedResultDto<ProfileStarItemDto>>>
{
    public async Task<Result<ProfilePagedResultDto<ProfileStarItemDto>>> Handle(GetProfileStarsQuery request, CancellationToken cancellationToken)
    {
        var userId = request.TargetUserId ?? (string.IsNullOrWhiteSpace(request.Username) ? null : (await profiles.ResolveUsernameAsync(request.Username, cancellationToken))?.UserId);
        if (userId is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        var result = await social.GetStarsAsync(userId.Value, request.ViewerId, request.Page, request.PageSize, request.Search, cancellationToken);
        return result is null ? ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.") : result;
    }
}

// --- Commands ---

public sealed record UpdateProfileUsernameCommand(Guid ActorId, string Username) : IRequest<Result<string>>;

public sealed class UpdateProfileUsernameCommandValidator : AbstractValidator<UpdateProfileUsernameCommand>
{
    public UpdateProfileUsernameCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.Username)
            .NotEmpty()
            .MaximumLength(ProfileUsername.MaxLength)
            .Matches(@"^[a-zA-Z0-9](?:[a-zA-Z0-9-]*[a-zA-Z0-9])?$")
            .WithMessage("Username can only contain letters, numbers, and hyphens, and must start and end with a letter or number.");
    }
}

public sealed class UpdateProfileUsernameCommandHandler(IProfileService service, IClock clock)
    : IRequestHandler<UpdateProfileUsernameCommand, Result<string>>
{
    public Task<Result<string>> Handle(UpdateProfileUsernameCommand request, CancellationToken cancellationToken)
        => service.UpdateUsernameAsync(request.ActorId, request.Username, clock.UtcNow, cancellationToken);
}

public sealed record UpdateMyProfileCommand(
    Guid ActorId,
    string? DisplayName,
    string? Bio,
    string? CompanyName,
    string? Location,
    string? WebsiteUrl,
    IReadOnlyList<ProfileSocialLinkDto>? SocialLinks,
    string? StatusEmoji,
    string? StatusMessage,
    string? Timezone,
    string? Locale,
    string? ProfileVisibility,
    bool? ShowPrivateContributions,
    bool HasDisplayName = true,
    bool HasBio = true,
    bool HasCompanyName = true,
    bool HasLocation = true,
    bool HasWebsiteUrl = true,
    bool HasSocialLinks = true,
    bool HasStatusEmoji = true,
    bool HasStatusMessage = true,
    bool HasTimezone = false,
    bool HasLocale = false,
    bool HasProfileVisibility = true,
    bool HasShowPrivateContributions = true) : IRequest<Result<UserProfileDto>>;

public sealed class UpdateMyProfileCommandValidator : AbstractValidator<UpdateMyProfileCommand>
{
    public UpdateMyProfileCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.DisplayName).MaximumLength(User.MaxDisplayNameLength);
        RuleFor(x => x.Bio).MaximumLength(UserProfile.MaxBioLength);
        RuleFor(x => x.CompanyName).MaximumLength(UserProfile.MaxCompanyNameLength);
        RuleFor(x => x.Location).MaximumLength(UserProfile.MaxLocationLength);
        RuleFor(x => x.WebsiteUrl)
            .MaximumLength(UserProfile.MaxWebsiteUrlLength)
            .Must(ProfileValidationRules.IsSafeOptionalHttpUrl)
            .WithMessage("Website URL must be a valid http or https URL.");
        RuleFor(x => x.StatusEmoji).MaximumLength(UserProfile.MaxStatusEmojiLength);
        RuleFor(x => x.StatusMessage).MaximumLength(UserProfile.MaxStatusMessageLength);
        RuleFor(x => x.Timezone)
            .Must(ProfileValidationRules.IsValidOptionalTimezone)
            .When(x => x.HasTimezone)
            .WithMessage("Timezone must be a valid IANA or system timezone identifier.");
        RuleFor(x => x.Locale)
            .Must(ProfileValidationRules.IsValidOptionalLocale)
            .When(x => x.HasLocale)
            .WithMessage("Locale must be a supported language code (en-US or vi-VN).");
        RuleFor(x => x.ProfileVisibility)
            .Must(v => v is not null && ProfileValidationRules.AllowedVisibilities.Contains(v))
            .When(x => x.HasProfileVisibility)
            .WithMessage("Profile visibility must be public, authenticated, or private.");
        RuleFor(x => x.SocialLinks)
            .Must(links => links is null || (links.Count <= 6 && links.All(l => !string.IsNullOrWhiteSpace(l.Label) && l.Label.Length <= 60 && ProfileValidationRules.IsSafeOptionalHttpUrl(l.Url) && !string.IsNullOrWhiteSpace(l.Url))))
            .WithMessage("Up to 6 social links with valid http(s) URLs are allowed.");
    }

    public static bool IsSafeOptionalHttpUrl(string? url) => ProfileValidationRules.IsSafeOptionalHttpUrl(url);
}

public sealed class UpdateMyProfileCommandHandler(IProfileService service, IClock clock)
    : IRequestHandler<UpdateMyProfileCommand, Result<UserProfileDto>>
{
    public Task<Result<UserProfileDto>> Handle(UpdateMyProfileCommand request, CancellationToken cancellationToken)
        => service.UpdateProfileAsync(
            request.ActorId,
            new UpdateProfilePatch(
                request.DisplayName, request.HasDisplayName,
                request.Bio, request.HasBio,
                request.CompanyName, request.HasCompanyName,
                request.Location, request.HasLocation,
                request.WebsiteUrl, request.HasWebsiteUrl,
                request.SocialLinks, request.HasSocialLinks,
                request.StatusEmoji, request.HasStatusEmoji,
                request.StatusMessage, request.HasStatusMessage,
                request.Timezone, request.HasTimezone,
                request.Locale, request.HasLocale,
                request.ProfileVisibility, request.HasProfileVisibility,
                request.ShowPrivateContributions, request.HasShowPrivateContributions),
            clock.UtcNow,
            cancellationToken);
}

public sealed record UpdateMyProfileReadmeCommand(Guid ActorId, string? MarkdownContent, long? ExpectedVersion = null) : IRequest<Result<UserProfileDto>>;

public sealed class UpdateMyProfileReadmeCommandValidator : AbstractValidator<UpdateMyProfileReadmeCommand>
{
    public UpdateMyProfileReadmeCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.MarkdownContent).MaximumLength(ProfileReadme.MaxMarkdownLength);
    }
}

public sealed class UpdateMyProfileReadmeCommandHandler(IProfileReadmeService service, IClock clock)
    : IRequestHandler<UpdateMyProfileReadmeCommand, Result<UserProfileDto>>
{
    public Task<Result<UserProfileDto>> Handle(UpdateMyProfileReadmeCommand request, CancellationToken cancellationToken)
        => service.UpdateReadmeAsync(request.ActorId, request.MarkdownContent, request.ExpectedVersion, clock.UtcNow, cancellationToken);
}

public sealed record DeleteMyProfileReadmeCommand(Guid ActorId, long? ExpectedVersion = null) : IRequest<Result<UserProfileDto>>;

public sealed class DeleteMyProfileReadmeCommandHandler(IProfileReadmeService service, IClock clock)
    : IRequestHandler<DeleteMyProfileReadmeCommand, Result<UserProfileDto>>
{
    public Task<Result<UserProfileDto>> Handle(DeleteMyProfileReadmeCommand request, CancellationToken cancellationToken)
        => service.DeleteReadmeAsync(request.ActorId, request.ExpectedVersion, clock.UtcNow, cancellationToken);
}

public sealed record UpdateMyProfilePinsCommand(Guid ActorId, IReadOnlyList<ProfilePinInputDto> Pins) : IRequest<Result<UserProfileDto>>;

public sealed class UpdateMyProfilePinsCommandValidator : AbstractValidator<UpdateMyProfilePinsCommand>
{
    public UpdateMyProfilePinsCommandValidator()
    {
        RuleFor(x => x.ActorId).NotEmpty();
        RuleFor(x => x.Pins)
            .NotNull()
            .Must(pins => pins.Count <= ProfilePin.MaxPins)
            .WithMessage($"At most {ProfilePin.MaxPins} items can be pinned.")
            .Must(pins => pins.All(p => p.ResourceId != Guid.Empty && (p.Kind is "project" or "repository")))
            .WithMessage("Each pin must target a valid project or repository.");
    }
}

public sealed class UpdateMyProfilePinsCommandHandler(IProfileResourceService service, IProfileService profiles, IClock clock)
    : IRequestHandler<UpdateMyProfilePinsCommand, Result<UserProfileDto>>
{
    public async Task<Result<UserProfileDto>> Handle(UpdateMyProfilePinsCommand request, CancellationToken cancellationToken)
    {
        var updated = await service.UpdatePinsAsync(request.ActorId, request.Pins, clock.UtcNow, cancellationToken);
        if (!updated.IsSuccess)
            return updated;

        var refreshed = await profiles.GetProfileAsync(request.ActorId, request.ActorId, null, cancellationToken);
        return refreshed is null
            ? ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.")
            : refreshed;
    }
}

public sealed record SetFollowUserCommand(Guid ActorId, string Username, bool Follow) : IRequest<Result<FollowStateDto>>;

public sealed class SetFollowUserCommandHandler(IProfileService profiles, IProfileSocialService social, IClock clock)
    : IRequestHandler<SetFollowUserCommand, Result<FollowStateDto>>
{
    public async Task<Result<FollowStateDto>> Handle(SetFollowUserCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Username))
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        var resolved = await profiles.ResolveUsernameAsync(request.Username, cancellationToken);
        if (resolved is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        return await social.SetFollowAsync(request.ActorId, resolved.UserId, request.Follow, clock.UtcNow, cancellationToken);
    }
}

public sealed record SetProjectStarCommand(Guid ActorId, Guid ProjectId, bool Star) : IRequest<Result<StarStateDto>>;

public sealed class SetProjectStarCommandHandler(IProfileSocialService social, IClock clock)
    : IRequestHandler<SetProjectStarCommand, Result<StarStateDto>>
{
    public Task<Result<StarStateDto>> Handle(SetProjectStarCommand request, CancellationToken cancellationToken)
        => social.SetProjectStarAsync(request.ActorId, request.ProjectId, request.Star, clock.UtcNow, cancellationToken);
}

public sealed record SetRepositoryStarCommand(Guid ActorId, Guid RepositoryId, bool Star) : IRequest<Result<StarStateDto>>;

public sealed class SetRepositoryStarCommandHandler(IProfileSocialService social, IClock clock)
    : IRequestHandler<SetRepositoryStarCommand, Result<StarStateDto>>
{
    public Task<Result<StarStateDto>> Handle(SetRepositoryStarCommand request, CancellationToken cancellationToken)
        => social.SetRepositoryStarAsync(request.ActorId, request.RepositoryId, request.Star, clock.UtcNow, cancellationToken);
}

public sealed record UploadMyAvatarCommand(Guid ActorId, Stream Content, string ContentType, long Length) : IRequest<Result<UserProfileDto>>;

public sealed class UploadMyAvatarCommandHandler(IProfileService service, IClock clock)
    : IRequestHandler<UploadMyAvatarCommand, Result<UserProfileDto>>
{
    public Task<Result<UserProfileDto>> Handle(UploadMyAvatarCommand request, CancellationToken cancellationToken)
        => service.UploadAvatarAsync(request.ActorId, request.Content, request.ContentType, request.Length, clock.UtcNow, cancellationToken);
}

public sealed record RemoveMyAvatarCommand(Guid ActorId) : IRequest<Result<UserProfileDto>>;

public sealed class RemoveMyAvatarCommandHandler(IProfileService service, IClock clock)
    : IRequestHandler<RemoveMyAvatarCommand, Result<UserProfileDto>>
{
    public Task<Result<UserProfileDto>> Handle(RemoveMyAvatarCommand request, CancellationToken cancellationToken)
        => service.RemoveAvatarAsync(request.ActorId, clock.UtcNow, cancellationToken);
}
