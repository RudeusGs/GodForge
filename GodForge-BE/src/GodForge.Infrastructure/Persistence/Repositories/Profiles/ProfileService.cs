using System.Text.Json;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.Profiles;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories.Profiles;

public sealed class ProfileService(
    GodForgeDbContext context,
    ProfileAuthorizationHelper auth,
    IProfileResourceService resources,
    IObjectStorageService storage) : IProfileService, IProfileRegistrationProvisioner, IProfileUsernameLookup
{
    public const long MaxAvatarBytes = 2 * 1024 * 1024; // 2 MiB
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task ProvisionForNewUserAsync(Guid userId, string displayName, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (!await context.UserProfiles.AnyAsync(p => p.UserId == userId, cancellationToken))
        {
            context.UserProfiles.Add(UserProfile.Create(userId, null, "UTC", "en-US", null, now));
        }

        if (!await context.ProfileUsernames.AnyAsync(u => u.UserId == userId, cancellationToken))
        {
            var candidate = await GenerateUniqueUsernameAsync(displayName, userId, cancellationToken);
            context.ProfileUsernames.Add(ProfileUsername.Create(userId, candidate, now));
        }
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetUsernamesByUserIdsAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken = default)
    {
        if (userIds.Count == 0) return new Dictionary<Guid, string>();
        return await context.ProfileUsernames.AsNoTracking()
            .Where(u => userIds.Contains(u.UserId))
            .ToDictionaryAsync(u => u.UserId, u => u.Username, cancellationToken);
    }

    public async Task<IReadOnlyList<RepositoryCommitDto>> EnrichCommitAuthorUsernamesAsync(
        IReadOnlyList<RepositoryCommitDto> commits,
        CancellationToken cancellationToken = default)
    {
        if (commits.Count == 0) return commits;

        var providerIds = commits.Where(c => c.ProviderAuthorId is > 0).Select(c => c.ProviderAuthorId!.Value).Distinct().ToList();
        var normalizedEmails = commits.Where(c => !string.IsNullOrWhiteSpace(c.AuthorEmail)).Select(c => User.NormalizeEmail(c.AuthorEmail)).Distinct().ToList();

        Dictionary<long, Guid> forgejoMap = providerIds.Count == 0
            ? []
            : await (
                from fi in context.ForgejoIdentities.AsNoTracking()
                join u in context.Users.AsNoTracking() on fi.UserId equals u.Id
                where fi.Status == ForgejoIdentityStatus.Ready && fi.ProviderUserId != null && providerIds.Contains(fi.ProviderUserId.Value) &&
                      u.Status == UserStatus.Active && u.DeletedAt == null
                select new { ProviderId = fi.ProviderUserId!.Value, fi.UserId }
            ).ToDictionaryAsync(x => x.ProviderId, x => x.UserId, cancellationToken);

        Dictionary<string, Guid> emailMap = normalizedEmails.Count == 0
            ? []
            : await context.Users.AsNoTracking()
                .Where(u => u.Status == UserStatus.Active && u.DeletedAt == null && u.EmailVerifiedAt != null && normalizedEmails.Contains(u.NormalizedEmail))
                .Select(u => new { u.NormalizedEmail, u.Id })
                .ToDictionaryAsync(x => x.NormalizedEmail, x => x.Id, StringComparer.Ordinal, cancellationToken);

        var matchedIds = new HashSet<Guid>();
        var resolvedPerCommit = new Guid?[commits.Count];
        for (var i = 0; i < commits.Count; i++)
        {
            var res = CommitAttributionResolver.Resolve(commits[i].AuthorEmail, commits[i].ProviderAuthorId, forgejoMap, emailMap);
            if (res is not null)
            {
                resolvedPerCommit[i] = res.UserId;
                matchedIds.Add(res.UserId);
            }
        }

        if (matchedIds.Count == 0) return commits;

        var usernames = await GetUsernamesByUserIdsAsync(matchedIds, cancellationToken);
        var enriched = new List<RepositoryCommitDto>(commits.Count);
        for (var i = 0; i < commits.Count; i++)
        {
            var uid = resolvedPerCommit[i];
            if (uid.HasValue && usernames.TryGetValue(uid.Value, out var uname))
                enriched.Add(commits[i] with { AuthorUsername = uname });
            else
                enriched.Add(commits[i]);
        }

        return enriched;
    }

    public async Task<ResolvedProfileTargetDto?> ResolveUsernameAsync(string username, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username))
            return null;

        var normalized = username.Trim().ToLowerInvariant();
        var direct = await context.ProfileUsernames
            .AsNoTracking()
            .Where(u => u.UsernameNormalized == normalized)
            .Select(u => new { u.UserId, u.Username })
            .SingleOrDefaultAsync(cancellationToken);

        if (direct is not null)
            return new ResolvedProfileTargetDto(direct.UserId, direct.Username, null);

        // Fallback: check previous username history for safe redirect to canonical handle
        var historical = await context.ProfileUsernameHistories
            .AsNoTracking()
            .Where(h => h.PreviousUsernameNormalized == normalized)
            .OrderByDescending(h => h.ChangedAt)
            .Select(h => new { h.UserId, h.PreviousUsername })
            .FirstOrDefaultAsync(cancellationToken);

        if (historical is null)
            return null;

        var current = await context.ProfileUsernames
            .AsNoTracking()
            .Where(u => u.UserId == historical.UserId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(cancellationToken);

        return current is null
            ? null
            : new ResolvedProfileTargetDto(historical.UserId, current, historical.PreviousUsername);
    }

    public async Task<UsernameAvailabilityDto> CheckUsernameAvailabilityAsync(string username, Guid? currentUserId, CancellationToken cancellationToken = default)
    {
        var trimmed = (username ?? string.Empty).Trim();
        try
        {
            ProfileUsername.ValidateUsername(trimmed);
        }
        catch (ArgumentException)
        {
            var reason = ProfileUsername.IsReserved(trimmed) ? "PROFILE_USERNAME_RESERVED" : "PROFILE_USERNAME_INVALID";
            return new UsernameAvailabilityDto(trimmed, false, reason);
        }

        var normalized = trimmed.ToLowerInvariant();
        var existing = await context.ProfileUsernames
            .AsNoTracking()
            .Where(u => u.UsernameNormalized == normalized)
            .Select(u => new { u.UserId })
            .SingleOrDefaultAsync(cancellationToken);

        if (existing is not null && existing.UserId != currentUserId)
            return new UsernameAvailabilityDto(trimmed, false, "PROFILE_USERNAME_TAKEN");

        return new UsernameAvailabilityDto(trimmed, true, null);
    }

    public async Task<string> EnsureUserHasUsernameAsync(Guid userId, string displayName, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var existing = await context.ProfileUsernames
            .AsNoTracking()
            .Where(u => u.UserId == userId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(existing))
            return existing;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var candidate = await GenerateUniqueUsernameAsync(displayName, userId, cancellationToken, attempt);
            context.ProfileUsernames.Add(ProfileUsername.Create(userId, candidate, now));
            try
            {
                await context.SaveChangesAsync(cancellationToken);
                return candidate;
            }
            catch (DbUpdateException)
            {
                context.ChangeTracker.Clear();
                var raced = await context.ProfileUsernames
                    .AsNoTracking()
                    .Where(u => u.UserId == userId)
                    .Select(u => u.Username)
                    .SingleOrDefaultAsync(cancellationToken);
                if (!string.IsNullOrWhiteSpace(raced))
                    return raced;
            }
        }

        throw new InvalidOperationException("Unable to allocate a unique profile username.");
    }

    public async Task<int> BackfillMissingUsernamesAsync(CancellationToken cancellationToken = default)
    {
        var missingUsers = await (
            from u in context.Users.AsNoTracking()
            join pu in context.ProfileUsernames.AsNoTracking() on u.Id equals pu.UserId into puj
            from pu in puj.DefaultIfEmpty()
            where pu == null && u.DeletedAt == null && u.Status == UserStatus.Active
            select new { u.Id, u.DisplayName }
        ).Take(200).ToListAsync(cancellationToken);

        var created = 0;
        var now = DateTimeOffset.UtcNow;
        foreach (var u in missingUsers)
        {
            await EnsureUserHasUsernameAsync(u.Id, u.DisplayName, now, cancellationToken);
            created++;
        }

        return created;
    }

    public async Task<UserProfileDto?> GetProfileAsync(
        Guid targetUserId,
        Guid? viewerId,
        string? redirectedFromUsername = null,
        CancellationToken cancellationToken = default)
    {
        var loaded = await auth.LoadAuthorizedProfileTargetAsync(targetUserId, viewerId, cancellationToken);
        if (loaded is null)
            return null;

        var (user, profile, visibility, isOwner) = loaded.Value;

        var username = await context.ProfileUsernames
            .AsNoTracking()
            .Where(u => u.UserId == targetUserId)
            .Select(u => u.Username)
            .SingleOrDefaultAsync(cancellationToken);

        var readme = await context.ProfileReadmes
            .AsNoTracking()
            .SingleOrDefaultAsync(r => r.UserId == targetUserId, cancellationToken);

        var visibleProjectIds = await auth.GetVisibleProjectIdsAsync(targetUserId, viewerId, isOwner, cancellationToken);

        var repositoriesCount = visibleProjectIds.Count == 0
            ? 0
            : await context.GitRepositories.AsNoTracking()
                .CountAsync(r => visibleProjectIds.Contains(r.ProjectId) && r.DeletedAt == null, cancellationToken);

        // Authorized counts: followers/following exclude deleted/inactive users; starred count filtered to visible resources for non-owners
        var followersCount = await (
            from f in context.UserFollowers.AsNoTracking()
            join u in context.Users.AsNoTracking() on f.FollowerId equals u.Id
            where f.FollowingId == targetUserId && u.Status == UserStatus.Active && u.DeletedAt == null
            select f.Id
        ).CountAsync(cancellationToken);

        var followingCount = await (
            from f in context.UserFollowers.AsNoTracking()
            join u in context.Users.AsNoTracking() on f.FollowingId equals u.Id
            where f.FollowerId == targetUserId && u.Status == UserStatus.Active && u.DeletedAt == null
            select f.Id
        ).CountAsync(cancellationToken);

        var viewerAllowedProjects = isOwner
            ? await auth.GetAuthorizedProjectIdsForUserAsync(targetUserId, cancellationToken)
            : viewerId.HasValue
                ? await auth.GetAuthorizedProjectIdsForUserAsync(viewerId.Value, cancellationToken)
                : [];

        var starredProjectsCount = viewerAllowedProjects.Count == 0
            ? 0
            : await (
                from s in context.UserStars.AsNoTracking()
                join r in context.GitRepositories.AsNoTracking() on s.RepositoryId equals r.Id into rj
                from r in rj.DefaultIfEmpty()
                where s.UserId == targetUserId &&
                      ((s.ProjectId != null && viewerAllowedProjects.Contains(s.ProjectId.Value)) ||
                       (r != null && r.DeletedAt == null && viewerAllowedProjects.Contains(r.ProjectId)))
                select s.Id
            ).CountAsync(cancellationToken);

        var isFollowedByViewer = viewerId.HasValue && !isOwner &&
            await context.UserFollowers.AsNoTracking().AnyAsync(f => f.FollowerId == viewerId.Value && f.FollowingId == targetUserId, cancellationToken);

        // Fetch pins independently (never clipped by Take(30)!)
        var pinnedItems = await resources.GetPinsAsync(targetUserId, viewerId, cancellationToken) ?? [];
        var pinnedProjects = pinnedItems
            .Where(p => p.Project is not null)
            .Select(p => p.Project!)
            .ToList();

        // First page of projects for overview fallback if user has no explicit pins yet
        var firstPageProjects = await resources.GetProjectsAsync(
            targetUserId,
            viewerId,
            new ProfileProjectsQueryParams(Page: 1, PageSize: 6, Sort: "updated"),
            cancellationToken);

        // Organizations shared with viewer (or all active orgs for owner)
        var targetOrgIds = await auth.GetAuthorizedOrganizationIdsForUserAsync(targetUserId, cancellationToken);
        HashSet<Guid> visibleOrgIds;
        if (isOwner)
        {
            visibleOrgIds = targetOrgIds;
        }
        else if (viewerId.HasValue)
        {
            visibleOrgIds = await auth.GetAuthorizedOrganizationIdsForUserAsync(viewerId.Value, cancellationToken);
            visibleOrgIds.IntersectWith(targetOrgIds);
        }
        else
        {
            visibleOrgIds = [];
        }

        var organizations = visibleOrgIds.Count == 0
            ? new List<ProfileOrganizationSummaryDto>()
            : await context.Organizations.AsNoTracking()
                .Where(o => visibleOrgIds.Contains(o.Id) && o.Status == OrganizationStatus.Active && o.DeletedAt == null)
                .OrderBy(o => o.Name)
                .Select(o => new ProfileOrganizationSummaryDto(o.Id, o.Name, o.Slug))
                .ToListAsync(cancellationToken);

        return new UserProfileDto(
            UserId: user.Id,
            Username: username,
            DisplayName: user.DisplayName,
            Email: isOwner ? user.Email : null,
            AvatarUrl: user.AvatarUrl,
            Bio: profile?.Bio,
            CompanyName: profile?.CompanyName,
            Location: profile?.Location,
            WebsiteUrl: profile?.WebsiteUrl,
            SocialLinks: DeserializeSocialLinks(profile?.SocialLinksJson),
            StatusEmoji: profile?.StatusEmoji,
            StatusMessage: profile?.StatusMessage,
            Timezone: profile?.Timezone,
            Locale: profile?.Locale,
            ProfileVisibility: visibility,
            ShowPrivateContributions: profile?.ShowPrivateContributions ?? false,
            CreatedAt: user.CreatedAt,
            FollowersCount: followersCount,
            FollowingCount: followingCount,
            StarredProjectsCount: starredProjectsCount,
            ProjectsCount: visibleProjectIds.Count,
            RepositoriesCount: repositoriesCount,
            IsFollowedByViewer: isFollowedByViewer,
            IsOwner: isOwner,
            ReadmeMarkdown: readme?.MarkdownContent,
            ReadmeVersion: readme?.Version ?? 0,
            PinnedItems: pinnedItems,
            PinnedProjects: pinnedProjects,
            Projects: firstPageProjects?.Items ?? [],
            Organizations: organizations,
            RedirectedFromUsername: redirectedFromUsername);
    }

    public async Task<Result<string>> UpdateUsernameAsync(Guid userId, string username, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var userExists = await context.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.Status == UserStatus.Active && u.DeletedAt == null, cancellationToken);
        if (!userExists)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        string validated;
        try
        {
            validated = ProfileUsername.ValidateUsername(username);
        }
        catch (ArgumentException ex)
        {
            var code = ProfileUsername.IsReserved((username ?? string.Empty).Trim())
                ? "PROFILE_USERNAME_RESERVED"
                : "PROFILE_USERNAME_INVALID";
            return ApplicationError.Validation(code, ex.Message);
        }

        var normalized = validated.ToLowerInvariant();
        var existingForUser = await context.ProfileUsernames.SingleOrDefaultAsync(u => u.UserId == userId, cancellationToken);
        if (existingForUser is not null && string.Equals(existingForUser.Username, validated, StringComparison.Ordinal))
            return existingForUser.Username;

        var takenByOther = await context.ProfileUsernames
            .AsNoTracking()
            .AnyAsync(u => u.UsernameNormalized == normalized && u.UserId != userId, cancellationToken);
        if (takenByOther)
            return ApplicationError.Conflict("PROFILE_USERNAME_TAKEN", "This username is already taken.");

        if (existingForUser is null)
        {
            context.ProfileUsernames.Add(ProfileUsername.Create(userId, validated, now));
        }
        else
        {
            var previous = existingForUser.UpdateUsername(validated, now);
            if (!string.Equals(previous, validated, StringComparison.OrdinalIgnoreCase))
            {
                context.ProfileUsernameHistories.Add(ProfileUsernameHistory.Create(userId, previous, now));
            }
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            return ApplicationError.Conflict("PROFILE_USERNAME_TAKEN", "This username is already taken.");
        }

        return validated;
    }

    public async Task<Result<UserProfileDto>> UpdateProfileAsync(
        Guid userId,
        UpdateProfilePatch patch,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var user = await context.Users.SingleOrDefaultAsync(u => u.Id == userId && u.Status == UserStatus.Active && u.DeletedAt == null, cancellationToken);
        if (user is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User was not found.");

        if (patch.HasDisplayName && !string.IsNullOrWhiteSpace(patch.DisplayName) &&
            !string.Equals(user.DisplayName, patch.DisplayName.Trim(), StringComparison.Ordinal))
        {
            user.UpdateDisplayName(patch.DisplayName.Trim(), now);
        }

        var profile = await context.UserProfiles.SingleOrDefaultAsync(p => p.UserId == userId, cancellationToken);

        // Explicit patch semantics: omitted fields NEVER wipe existing saved values (especially Timezone & Locale)!
        var bio = patch.HasBio ? patch.Bio : profile?.Bio;
        var companyName = patch.HasCompanyName ? patch.CompanyName : profile?.CompanyName;
        var location = patch.HasLocation ? patch.Location : profile?.Location;
        var websiteUrl = patch.HasWebsiteUrl ? patch.WebsiteUrl : profile?.WebsiteUrl;
        var statusEmoji = patch.HasStatusEmoji ? patch.StatusEmoji : profile?.StatusEmoji;
        var statusMessage = patch.HasStatusMessage ? patch.StatusMessage : profile?.StatusMessage;
        var timezone = patch.HasTimezone ? (string.IsNullOrWhiteSpace(patch.Timezone) ? null : patch.Timezone.Trim()) : profile?.Timezone;
        var locale = patch.HasLocale ? (string.IsNullOrWhiteSpace(patch.Locale) ? null : patch.Locale.Trim()) : profile?.Locale;
        var visibility = patch.HasProfileVisibility && !string.IsNullOrWhiteSpace(patch.ProfileVisibility)
            ? patch.ProfileVisibility
            : (profile?.ProfileVisibility ?? "authenticated");
        var showPrivate = patch.HasShowPrivateContributions && patch.ShowPrivateContributions.HasValue
            ? patch.ShowPrivateContributions.Value
            : (profile?.ShowPrivateContributions ?? false);

        string? socialJson;
        if (patch.HasSocialLinks)
        {
            var sanitizedLinks = (patch.SocialLinks ?? [])
                .Where(l => !string.IsNullOrWhiteSpace(l.Label) && !string.IsNullOrWhiteSpace(l.Url))
                .Take(6)
                .Select(l => new ProfileSocialLinkDto(l.Label.Trim(), l.Url.Trim()))
                .ToArray();
            socialJson = sanitizedLinks.Length == 0 ? null : JsonSerializer.Serialize(sanitizedLinks, JsonOptions);
        }
        else
        {
            socialJson = profile?.SocialLinksJson;
        }

        if (profile is null)
        {
            profile = UserProfile.Create(userId, bio, timezone, locale, companyName, now);
            profile.Update(bio, timezone, locale, companyName, location, websiteUrl, socialJson, statusMessage, statusEmoji, visibility, showPrivate, now);
            context.UserProfiles.Add(profile);
        }
        else
        {
            profile.Update(bio, timezone, locale, companyName, location, websiteUrl, socialJson, statusMessage, statusEmoji, visibility, showPrivate, now);
        }

        await context.SaveChangesAsync(cancellationToken);
        return (await GetProfileAsync(userId, userId, null, cancellationToken))!;
    }

    public async Task<Result<UserProfileDto>> UploadAvatarAsync(
        Guid userId,
        Stream content,
        string contentType,
        long length,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (length <= 0 || length > MaxAvatarBytes)
            return ApplicationError.Validation("PROFILE_AVATAR_INVALID", "Avatar image must be between 1 byte and 2 MB.");

        var user = await context.Users.SingleOrDefaultAsync(u => u.Id == userId && u.Status == UserStatus.Active && u.DeletedAt == null, cancellationToken);
        if (user is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User was not found.");

        using var ms = new MemoryStream();
        await content.CopyToAsync(ms, cancellationToken);
        var bytes = ms.ToArray();
        if (bytes.Length == 0 || bytes.Length > MaxAvatarBytes)
            return ApplicationError.Validation("PROFILE_AVATAR_INVALID", "Avatar image must be between 1 byte and 2 MB.");

        var detected = DetectSafeRasterImage(bytes);
        if (detected is null)
            return ApplicationError.Validation("PROFILE_AVATAR_INVALID", "Only valid PNG, JPEG, WebP, or GIF images are supported.");

        var (safeContentType, extension) = detected.Value;
        var key = $"avatars/{userId:N}/avatar.{extension}";

        // Clean up any prior avatar object extension
        await DeleteExistingAvatarObjectsAsync(userId, extension, cancellationToken);

        using var uploadStream = new MemoryStream(bytes);
        await storage.PutObjectAsync(key, uploadStream, safeContentType, cancellationToken);

        var versionStamp = now.ToUnixTimeMilliseconds();
        user.UpdateAvatarUrl($"/api/v1/profiles/{userId}/avatar?v={versionStamp}", now);
        await context.SaveChangesAsync(cancellationToken);

        return (await GetProfileAsync(userId, userId, null, cancellationToken))!;
    }

    public async Task<Result<UserProfileDto>> RemoveAvatarAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var user = await context.Users.SingleOrDefaultAsync(u => u.Id == userId && u.Status == UserStatus.Active && u.DeletedAt == null, cancellationToken);
        if (user is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User was not found.");

        await DeleteExistingAvatarObjectsAsync(userId, null, cancellationToken);
        user.UpdateAvatarUrl(null, now);
        await context.SaveChangesAsync(cancellationToken);
        return (await GetProfileAsync(userId, userId, null, cancellationToken))!;
    }

    public async Task<AvatarContentDto?> GetAvatarAsync(Guid targetUserId, Guid? viewerId, CancellationToken cancellationToken = default)
    {
        var loaded = await auth.LoadAuthorizedProfileTargetAsync(targetUserId, viewerId, cancellationToken);
        if (loaded is null || string.IsNullOrWhiteSpace(loaded.Value.User.AvatarUrl))
            return null;

        var candidates = new (string Ext, string Mime)[]
        {
            ("png", "image/png"),
            ("jpg", "image/jpeg"),
            ("webp", "image/webp"),
            ("gif", "image/gif"),
        };

        foreach (var (ext, mime) in candidates)
        {
            var bytes = await storage.GetObjectBytesAsync($"avatars/{targetUserId:N}/avatar.{ext}", cancellationToken);
            if (bytes is { Length: > 0 })
                return new AvatarContentDto(bytes, mime);
        }

        return null;
    }

    private async Task DeleteExistingAvatarObjectsAsync(Guid userId, string? keepExtension, CancellationToken cancellationToken)
    {
        foreach (var ext in new[] { "png", "jpg", "webp", "gif" })
        {
            if (string.Equals(ext, keepExtension, StringComparison.Ordinal))
                continue;
            try
            {
                await storage.DeleteObjectAsync($"avatars/{userId:N}/avatar.{ext}", cancellationToken);
            }
            catch
            {
                // Best-effort cleanup of previous avatar extension
            }
        }
    }

    /// <summary>
    /// Validates raster image magic bytes. Explicitly rejects SVG, HTML, XML, and scripts to prevent stored XSS.
    /// </summary>
    public static (string ContentType, string Extension)? DetectSafeRasterImage(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12) return null;

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            return ("image/png", "png");

        // JPEG: FF D8 FF
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ("image/jpeg", "jpg");

        // GIF87a or GIF89a
        if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38 &&
            (bytes[4] == 0x37 || bytes[4] == 0x39) && bytes[5] == 0x61)
            return ("image/gif", "gif");

        // WebP: RIFF....WEBP
        if (bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
            return ("image/webp", "webp");

        return null;
    }

    private async Task<string> GenerateUniqueUsernameAsync(string? displayName, Guid userId, CancellationToken cancellationToken, int attemptOffset = 0)
    {
        var baseSlug = ProfileUsername.BuildAutoCandidateBase(displayName);
        var suffixSeed = userId.ToString("N")[..6];

        var candidates = new List<string>();
        if (attemptOffset == 0)
        {
            candidates.Add(baseSlug);
            candidates.Add($"{baseSlug}-{suffixSeed}");
        }
        else
        {
            candidates.Add($"{baseSlug}-{suffixSeed}{attemptOffset}");
        }

        for (var i = 1; i <= 10; i++)
            candidates.Add($"{baseSlug}-{suffixSeed}{i + attemptOffset}");

        candidates.Add($"user-{userId:N}"[..Math.Min(30, 5 + 32)]);

        var normalizedSet = candidates.Select(c => c.ToLowerInvariant()).Distinct().ToList();
        var taken = (await context.ProfileUsernames
            .AsNoTracking()
            .Where(u => normalizedSet.Contains(u.UsernameNormalized))
            .Select(u => u.UsernameNormalized)
            .ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);

        // Also check tracked additions in DbContext
        foreach (var entry in context.ChangeTracker.Entries<ProfileUsername>().Where(e => e.State == EntityState.Added))
            taken.Add(entry.Entity.UsernameNormalized);

        foreach (var candidate in candidates)
        {
            var norm = candidate.ToLowerInvariant();
            if (!ProfileUsername.IsReserved(candidate) && !taken.Contains(norm))
                return candidate;
        }

        return $"u-{Guid.NewGuid():N}"[..18];
    }

    private static IReadOnlyList<ProfileSocialLinkDto> DeserializeSocialLinks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<ProfileSocialLinkDto[]>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
