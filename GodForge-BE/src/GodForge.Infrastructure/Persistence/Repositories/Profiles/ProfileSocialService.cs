using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Profiles;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories.Profiles;

public sealed class ProfileSocialService(
    GodForgeDbContext context,
    ProfileAuthorizationHelper auth,
    IAuthorizationService authorization) : IProfileSocialService
{
    public async Task<Result<FollowStateDto>> SetFollowAsync(
        Guid followerId,
        Guid targetUserId,
        bool follow,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (followerId == targetUserId)
            return ApplicationError.Validation("PROFILE_SELF_FOLLOW_FORBIDDEN", "You cannot follow yourself.");

        // P0 Security: Check target profile visibility BEFORE mutating so private accounts cannot be discovered or followed!
        var target = await auth.LoadAuthorizedProfileTargetAsync(targetUserId, followerId, cancellationToken);
        if (target is null)
            return ApplicationError.NotFound("PROFILE_NOT_FOUND", "User profile was not found.");

        var existing = await context.UserFollowers
            .SingleOrDefaultAsync(f => f.FollowerId == followerId && f.FollowingId == targetUserId, cancellationToken);

        if (follow && existing is null)
        {
            context.UserFollowers.Add(UserFollower.Create(followerId, targetUserId, now));
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Concurrent duplicate follow is idempotent
                context.ChangeTracker.Clear();
            }
        }
        else if (!follow && existing is not null)
        {
            context.UserFollowers.Remove(existing);
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Concurrent unfollow already removed row -> idempotent
                context.ChangeTracker.Clear();
            }
        }

        var count = await (
            from f in context.UserFollowers.AsNoTracking()
            join u in context.Users.AsNoTracking() on f.FollowerId equals u.Id
            where f.FollowingId == targetUserId && u.Status == UserStatus.Active && u.DeletedAt == null
            select f.Id
        ).CountAsync(cancellationToken);

        return new FollowStateDto(follow, count);
    }

    public async Task<Result<StarStateDto>> SetProjectStarAsync(
        Guid userId,
        Guid projectId,
        bool star,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        // Canonical RBAC check via AuthorizationService (checks active user, org membership, project membership, lifecycle!)
        if (!await authorization.HasPermissionAsync(userId, projectId, Permissions.ProjectsRead, cancellationToken))
            return ApplicationError.NotFound("PROJECT_NOT_FOUND", "Project was not found.");

        var existing = await context.UserStars
            .SingleOrDefaultAsync(s => s.UserId == userId && s.ProjectId == projectId, cancellationToken);

        if (star && existing is null)
        {
            context.UserStars.Add(UserStar.CreateForProject(userId, projectId, now));
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Concurrent duplicate star -> idempotent
                context.ChangeTracker.Clear();
            }
        }
        else if (!star && existing is not null)
        {
            context.UserStars.Remove(existing);
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                context.ChangeTracker.Clear();
            }
        }

        var count = await context.UserStars.AsNoTracking().CountAsync(s => s.ProjectId == projectId, cancellationToken);
        return new StarStateDto(star, count);
    }

    public async Task<Result<StarStateDto>> SetRepositoryStarAsync(
        Guid userId,
        Guid repositoryId,
        bool star,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var repo = await context.GitRepositories.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == repositoryId && r.DeletedAt == null, cancellationToken);
        if (repo is null)
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository was not found.");

        if (!await authorization.HasPermissionAsync(userId, repo.ProjectId, Permissions.RepositoryRead, cancellationToken))
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository was not found.");

        var existing = await context.UserStars
            .SingleOrDefaultAsync(s => s.UserId == userId && s.RepositoryId == repositoryId, cancellationToken);

        if (star && existing is null)
        {
            context.UserStars.Add(UserStar.CreateForRepository(userId, repositoryId, now));
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                context.ChangeTracker.Clear();
            }
        }
        else if (!star && existing is not null)
        {
            context.UserStars.Remove(existing);
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                context.ChangeTracker.Clear();
            }
        }

        var count = await context.UserStars.AsNoTracking().CountAsync(s => s.RepositoryId == repositoryId, cancellationToken);
        return new StarStateDto(star, count);
    }

    public Task<ProfilePagedResultDto<ProfileUserSummaryDto>?> GetFollowersAsync(
        Guid targetUserId,
        Guid? viewerId,
        int page,
        int pageSize,
        string? search,
        CancellationToken cancellationToken = default)
        => QueryFollowListAsync(targetUserId, viewerId, isFollowers: true, page, pageSize, search, cancellationToken);

    public Task<ProfilePagedResultDto<ProfileUserSummaryDto>?> GetFollowingAsync(
        Guid targetUserId,
        Guid? viewerId,
        int page,
        int pageSize,
        string? search,
        CancellationToken cancellationToken = default)
        => QueryFollowListAsync(targetUserId, viewerId, isFollowers: false, page, pageSize, search, cancellationToken);

    public async Task<ProfilePagedResultDto<ProfileStarItemDto>?> GetStarsAsync(
        Guid targetUserId,
        Guid? viewerId,
        int page,
        int pageSize,
        string? search,
        CancellationToken cancellationToken = default)
    {
        var loaded = await auth.LoadAuthorizedProfileTargetAsync(targetUserId, viewerId, cancellationToken);
        if (loaded is null)
            return null;

        var (_, _, _, isOwner) = loaded.Value;
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        // Viewer can ONLY see starred projects/repos that the viewer is authorized to read!
        var viewerAuthorizedProjects = isOwner
            ? await auth.GetAuthorizedProjectIdsForUserAsync(targetUserId, cancellationToken)
            : viewerId.HasValue
                ? await auth.GetAuthorizedProjectIdsForUserAsync(viewerId.Value, cancellationToken)
                : [];

        if (viewerAuthorizedProjects.Count == 0)
            return new ProfilePagedResultDto<ProfileStarItemDto>([], page, pageSize, 0, false);

        var rawStars = await (
            from s in context.UserStars.AsNoTracking()
            join p in context.Projects.AsNoTracking() on s.ProjectId equals p.Id into pj
            from p in pj.DefaultIfEmpty()
            join r in context.GitRepositories.AsNoTracking() on s.RepositoryId equals r.Id into rj
            from r in rj.DefaultIfEmpty()
            join rp in context.Projects.AsNoTracking() on r.ProjectId equals rp.Id into rpj
            from rp in rpj.DefaultIfEmpty()
            where s.UserId == targetUserId &&
                  ((p != null && p.DeletedAt == null && viewerAuthorizedProjects.Contains(p.Id)) ||
                   (r != null && r.DeletedAt == null && rp != null && rp.DeletedAt == null && viewerAuthorizedProjects.Contains(rp.Id)))
            orderby s.CreatedAt descending
            select new
            {
                s.CreatedAt,
                s.ProjectId,
                s.RepositoryId,
                MatchName = p != null ? p.Name : (r!.HostedName ?? rp!.Name)
            }
        ).ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            rawStars = rawStars.Where(x => x.MatchName.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var totalCount = rawStars.Count;
        var slice = rawStars.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        if (slice.Count == 0)
            return new ProfilePagedResultDto<ProfileStarItemDto>([], page, pageSize, totalCount, false);

        var projIds = slice.Where(x => x.ProjectId.HasValue).Select(x => x.ProjectId!.Value).Distinct().ToList();
        var repoIds = slice.Where(x => x.RepositoryId.HasValue).Select(x => x.RepositoryId!.Value).Distinct().ToList();

        var projRows = projIds.Count == 0
            ? []
            : await (
                from p in context.Projects.AsNoTracking()
                join o in context.Organizations.AsNoTracking() on p.OrganizationId equals o.Id
                where projIds.Contains(p.Id)
                select new
                {
                    p.Id,
                    p.OrganizationId,
                    OrganizationName = o.Name,
                    p.Name,
                    p.Slug,
                    p.Description,
                    p.GodotVersion,
                    Visibility = p.Visibility.ToString().ToLowerInvariant(),
                    Status = p.Status.ToString().ToLowerInvariant(),
                    p.UpdatedAt
                }
            ).ToDictionaryAsync(x => x.Id, cancellationToken);

        var repoRows = repoIds.Count == 0
            ? []
            : await (
                from r in context.GitRepositories.AsNoTracking()
                join p in context.Projects.AsNoTracking() on r.ProjectId equals p.Id
                join o in context.Organizations.AsNoTracking() on p.OrganizationId equals o.Id
                where repoIds.Contains(r.Id)
                select new
                {
                    r.Id,
                    r.ProjectId,
                    p.OrganizationId,
                    OrganizationName = o.Name,
                    ProjectName = p.Name,
                    Name = r.HostedName ?? p.Name,
                    Mode = r.Mode.ToString(),
                    Provider = r.Provider.ToString(),
                    r.DefaultBranch,
                    Status = r.GitRepositoryStatus.ToString(),
                    r.HistoryBackfillStatus,
                    r.HistoryIsComplete,
                    r.LastSyncedAt,
                    r.UpdatedAt
                }
            ).ToDictionaryAsync(x => x.Id, cancellationToken);

        var projStarCounts = projIds.Count == 0 ? [] : await context.UserStars.AsNoTracking()
            .Where(s => s.ProjectId != null && projIds.Contains(s.ProjectId.Value))
            .GroupBy(s => s.ProjectId!.Value).Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, cancellationToken);

        var repoStarCounts = repoIds.Count == 0 ? [] : await context.UserStars.AsNoTracking()
            .Where(s => s.RepositoryId != null && repoIds.Contains(s.RepositoryId.Value))
            .GroupBy(s => s.RepositoryId!.Value).Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, cancellationToken);

        var viewerProjStars = !viewerId.HasValue || projIds.Count == 0 ? new HashSet<Guid>()
            : (await context.UserStars.AsNoTracking().Where(s => s.UserId == viewerId.Value && s.ProjectId != null && projIds.Contains(s.ProjectId.Value)).Select(s => s.ProjectId!.Value).ToListAsync(cancellationToken)).ToHashSet();

        var viewerRepoStars = !viewerId.HasValue || repoIds.Count == 0 ? new HashSet<Guid>()
            : (await context.UserStars.AsNoTracking().Where(s => s.UserId == viewerId.Value && s.RepositoryId != null && repoIds.Contains(s.RepositoryId.Value)).Select(s => s.RepositoryId!.Value).ToListAsync(cancellationToken)).ToHashSet();

        var items = new List<ProfileStarItemDto>(slice.Count);
        foreach (var row in slice)
        {
            if (row.ProjectId.HasValue && projRows.TryGetValue(row.ProjectId.Value, out var p))
            {
                items.Add(new ProfileStarItemDto(
                    "project",
                    row.CreatedAt,
                    new ProfileProjectCardDto(
                        p.Id, p.OrganizationId, p.OrganizationName, p.Name, p.Slug, p.Description,
                        p.GodotVersion, p.Visibility, p.Status,
                        projStarCounts.GetValueOrDefault(p.Id, 0),
                        viewerProjStars.Contains(p.Id),
                        p.UpdatedAt),
                    null));
            }
            else if (row.RepositoryId.HasValue && repoRows.TryGetValue(row.RepositoryId.Value, out var r))
            {
                items.Add(new ProfileStarItemDto(
                    "repository",
                    row.CreatedAt,
                    null,
                    new ProfileRepositoryCardDto(
                        r.Id, r.ProjectId, r.OrganizationId, r.OrganizationName, r.ProjectName, r.Name,
                        r.Mode, r.Provider, r.DefaultBranch, r.Status, r.HistoryBackfillStatus, r.HistoryIsComplete,
                        0, 0,
                        repoStarCounts.GetValueOrDefault(r.Id, 0),
                        viewerRepoStars.Contains(r.Id),
                        r.LastSyncedAt, r.UpdatedAt)));
            }
        }

        return new ProfilePagedResultDto<ProfileStarItemDto>(items, page, pageSize, totalCount, page * pageSize < totalCount);
    }

    private async Task<ProfilePagedResultDto<ProfileUserSummaryDto>?> QueryFollowListAsync(
        Guid targetUserId,
        Guid? viewerId,
        bool isFollowers,
        int page,
        int pageSize,
        string? search,
        CancellationToken cancellationToken)
    {
        var loaded = await auth.LoadAuthorizedProfileTargetAsync(targetUserId, viewerId, cancellationToken);
        if (loaded is null)
            return null;

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);

        var baseQuery = isFollowers
            ? from f in context.UserFollowers.AsNoTracking()
              join u in context.Users.AsNoTracking() on f.FollowerId equals u.Id
              join pu in context.ProfileUsernames.AsNoTracking() on u.Id equals pu.UserId into puj
              from pu in puj.DefaultIfEmpty()
              join up in context.UserProfiles.AsNoTracking() on u.Id equals up.UserId into upj
              from up in upj.DefaultIfEmpty()
              where f.FollowingId == targetUserId &&
                    u.Status == UserStatus.Active &&
                    u.DeletedAt == null &&
                    ((up != null && up.ProfileVisibility == "public") ||
                     (viewerId.HasValue && (u.Id == viewerId.Value || up == null || up.ProfileVisibility != "private")))
              select new { User = u, Username = pu != null ? pu.Username : null, Profile = up, FollowedAt = f.CreatedAt }
            : from f in context.UserFollowers.AsNoTracking()
              join u in context.Users.AsNoTracking() on f.FollowingId equals u.Id
              join pu in context.ProfileUsernames.AsNoTracking() on u.Id equals pu.UserId into puj
              from pu in puj.DefaultIfEmpty()
              join up in context.UserProfiles.AsNoTracking() on u.Id equals up.UserId into upj
              from up in upj.DefaultIfEmpty()
              where f.FollowerId == targetUserId &&
                    u.Status == UserStatus.Active &&
                    u.DeletedAt == null &&
                    ((up != null && up.ProfileVisibility == "public") ||
                     (viewerId.HasValue && (u.Id == viewerId.Value || up == null || up.ProfileVisibility != "private")))
              select new { User = u, Username = pu != null ? pu.Username : null, Profile = up, FollowedAt = f.CreatedAt };

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = PostgresSearch.ContainsPattern(search);
            baseQuery = baseQuery.Where(x =>
                EF.Functions.ILike(x.User.DisplayName, pattern, PostgresSearch.LikeEscapeCharacter) ||
                (x.Username != null && EF.Functions.ILike(x.Username, pattern, PostgresSearch.LikeEscapeCharacter)));
        }

        var totalCount = await baseQuery.CountAsync(cancellationToken);
        var rows = await baseQuery
            .OrderByDescending(x => x.FollowedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                x.User.Id,
                x.Username,
                x.User.DisplayName,
                x.User.AvatarUrl,
                Bio = x.Profile != null ? x.Profile.Bio : null,
                CompanyName = x.Profile != null ? x.Profile.CompanyName : null,
                Location = x.Profile != null ? x.Profile.Location : null,
                x.FollowedAt
            })
            .ToListAsync(cancellationToken);

        var rowUserIds = rows.Select(r => r.Id).ToList();
        var viewerFollowing = !viewerId.HasValue || rowUserIds.Count == 0
            ? new HashSet<Guid>()
            : (await context.UserFollowers.AsNoTracking()
                .Where(f => f.FollowerId == viewerId.Value && rowUserIds.Contains(f.FollowingId))
                .Select(f => f.FollowingId)
                .ToListAsync(cancellationToken)).ToHashSet();

        var items = rows.Select(r => new ProfileUserSummaryDto(
            r.Id,
            r.Username,
            r.DisplayName,
            r.AvatarUrl,
            r.Bio,
            r.CompanyName,
            r.Location,
            viewerFollowing.Contains(r.Id),
            r.FollowedAt)).ToList();

        return new ProfilePagedResultDto<ProfileUserSummaryDto>(items, page, pageSize, totalCount, page * pageSize < totalCount);
    }
}
