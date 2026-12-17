using GodForge.Application.Common.Models;
using GodForge.Application.Features.Profiles;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories.Profiles;

public sealed class ProfileResourceService(GodForgeDbContext context, ProfileAuthorizationHelper auth) : IProfileResourceService
{
    public async Task<ProfilePagedResultDto<ProfileProjectCardDto>?> GetProjectsAsync(
        Guid targetUserId,
        Guid? viewerId,
        ProfileProjectsQueryParams query,
        CancellationToken cancellationToken = default)
    {
        var loaded = await auth.LoadAuthorizedProfileTargetAsync(targetUserId, viewerId, cancellationToken);
        if (loaded is null)
            return null;

        var (_, _, _, isOwner) = loaded.Value;
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 50);

        var visibleProjectIds = await auth.GetVisibleProjectIdsAsync(targetUserId, viewerId, isOwner, cancellationToken);
        if (visibleProjectIds.Count == 0)
            return new ProfilePagedResultDto<ProfileProjectCardDto>([], page, pageSize, 0, false);

        // Precompute roles and contributed project IDs for target user
        var roleByProject = await context.ProjectMembers.AsNoTracking()
            .Where(pm => pm.UserId == targetUserId && pm.Status == MembershipStatus.Active && visibleProjectIds.Contains(pm.ProjectId))
            .Select(pm => new { pm.ProjectId, pm.Role })
            .ToListAsync(cancellationToken);
        var roleMap = roleByProject.GroupBy(x => x.ProjectId).ToDictionary(g => g.Key, g => g.First().Role);

        var contributedProjectIds = (await context.Contributions.AsNoTracking()
            .Where(c => c.UserId == targetUserId && c.Category == ContributionCategories.Git && c.ProjectId != null && visibleProjectIds.Contains(c.ProjectId.Value))
            .Select(c => c.ProjectId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken)).ToHashSet();

        var filteredIds = visibleProjectIds.AsEnumerable();
        var ownership = (query.Ownership ?? "all").Trim().ToLowerInvariant();
        if (ownership == "owned")
            filteredIds = filteredIds.Where(id => roleMap.TryGetValue(id, out var role) && role == ProjectRole.ProjectOwner);
        else if (ownership == "contributed")
            filteredIds = filteredIds.Where(contributedProjectIds.Contains);

        var idList = filteredIds.ToList();
        if (idList.Count == 0)
            return new ProfilePagedResultDto<ProfileProjectCardDto>([], page, pageSize, 0, false);

        var baseQuery =
            from p in context.Projects.AsNoTracking()
            join o in context.Organizations.AsNoTracking() on p.OrganizationId equals o.Id
            where idList.Contains(p.Id) &&
                  o.Status == OrganizationStatus.Active &&
                  o.DeletedAt == null &&
                  p.DeletedAt == null &&
                  p.Status != ProjectStatus.Deleted &&
                  p.Status != ProjectStatus.Deleting
            select new { Project = p, OrganizationName = o.Name };

        var status = (query.Status ?? "all").Trim().ToLowerInvariant();
        if (status == "active")
            baseQuery = baseQuery.Where(x => x.Project.Status == ProjectStatus.Active);
        else if (status == "archived")
            baseQuery = baseQuery.Where(x => x.Project.Status == ProjectStatus.Archived);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{query.Search.Trim()}%";
            baseQuery = baseQuery.Where(x =>
                EF.Functions.ILike(x.Project.Name, pattern) ||
                (x.Project.Description != null && EF.Functions.ILike(x.Project.Description, pattern)) ||
                EF.Functions.ILike(x.OrganizationName, pattern));
        }

        var totalCount = await baseQuery.CountAsync(cancellationToken);
        if (totalCount == 0)
            return new ProfilePagedResultDto<ProfileProjectCardDto>([], page, pageSize, 0, false);

        var sort = (query.Sort ?? "updated").Trim().ToLowerInvariant();
        var ordered = sort switch
        {
            "name" => baseQuery.OrderBy(x => x.Project.Name).ThenByDescending(x => x.Project.UpdatedAt),
            "stars" => baseQuery
                .OrderByDescending(x => context.UserStars.Count(s => s.ProjectId == x.Project.Id))
                .ThenByDescending(x => x.Project.UpdatedAt),
            _ => baseQuery.OrderByDescending(x => x.Project.UpdatedAt).ThenBy(x => x.Project.Name)
        };

        var rows = await ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                x.Project.Id,
                x.Project.OrganizationId,
                x.OrganizationName,
                x.Project.Name,
                x.Project.Slug,
                x.Project.Description,
                x.Project.GodotVersion,
                Visibility = x.Project.Visibility.ToString().ToLowerInvariant(),
                Status = x.Project.Status.ToString().ToLowerInvariant(),
                x.Project.UpdatedAt
            })
            .ToListAsync(cancellationToken);

        var pageIds = rows.Select(r => r.Id).ToList();
        var starCounts = await context.UserStars.AsNoTracking()
            .Where(s => s.ProjectId != null && pageIds.Contains(s.ProjectId.Value))
            .GroupBy(s => s.ProjectId!.Value)
            .Select(g => new { ProjectId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ProjectId, x => x.Count, cancellationToken);

        var viewerStarred = !viewerId.HasValue
            ? new HashSet<Guid>()
            : (await context.UserStars.AsNoTracking()
                .Where(s => s.UserId == viewerId.Value && s.ProjectId != null && pageIds.Contains(s.ProjectId.Value))
                .Select(s => s.ProjectId!.Value)
                .ToListAsync(cancellationToken)).ToHashSet();

        var items = rows.Select(r => new ProfileProjectCardDto(
            r.Id,
            r.OrganizationId,
            r.OrganizationName,
            r.Name,
            r.Slug,
            r.Description,
            r.GodotVersion,
            r.Visibility,
            r.Status,
            starCounts.GetValueOrDefault(r.Id, 0),
            viewerStarred.Contains(r.Id),
            r.UpdatedAt,
            roleMap.TryGetValue(r.Id, out var role) ? role.ToString() : null,
            contributedProjectIds.Contains(r.Id))).ToList();

        return new ProfilePagedResultDto<ProfileProjectCardDto>(items, page, pageSize, totalCount, page * pageSize < totalCount);
    }

    public async Task<ProfilePagedResultDto<ProfileRepositoryCardDto>?> GetRepositoriesAsync(
        Guid targetUserId,
        Guid? viewerId,
        ProfileRepositoriesQueryParams query,
        CancellationToken cancellationToken = default)
    {
        var loaded = await auth.LoadAuthorizedProfileTargetAsync(targetUserId, viewerId, cancellationToken);
        if (loaded is null)
            return null;

        var (_, _, _, isOwner) = loaded.Value;
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 50);

        var visibleProjectIds = await auth.GetVisibleProjectIdsAsync(targetUserId, viewerId, isOwner, cancellationToken);
        if (visibleProjectIds.Count == 0)
            return new ProfilePagedResultDto<ProfileRepositoryCardDto>([], page, pageSize, 0, false);

        var baseQuery =
            from r in context.GitRepositories.AsNoTracking()
            join p in context.Projects.AsNoTracking() on r.ProjectId equals p.Id
            join o in context.Organizations.AsNoTracking() on p.OrganizationId equals o.Id
            where visibleProjectIds.Contains(r.ProjectId) &&
                  r.DeletedAt == null &&
                  p.DeletedAt == null &&
                  o.DeletedAt == null &&
                  o.Status == OrganizationStatus.Active
            select new { Repo = r, Project = p, OrganizationName = o.Name };

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{query.Search.Trim()}%";
            baseQuery = baseQuery.Where(x =>
                (x.Repo.HostedName != null && EF.Functions.ILike(x.Repo.HostedName, pattern)) ||
                EF.Functions.ILike(x.Project.Name, pattern) ||
                EF.Functions.ILike(x.OrganizationName, pattern));
        }

        var totalCount = await baseQuery.CountAsync(cancellationToken);
        if (totalCount == 0)
            return new ProfilePagedResultDto<ProfileRepositoryCardDto>([], page, pageSize, 0, false);

        var sort = (query.Sort ?? "updated").Trim().ToLowerInvariant();
        var ordered = sort switch
        {
            "name" => baseQuery.OrderBy(x => x.Repo.HostedName ?? x.Project.Name),
            "stars" => baseQuery
                .OrderByDescending(x => context.UserStars.Count(s => s.RepositoryId == x.Repo.Id))
                .ThenByDescending(x => x.Repo.UpdatedAt),
            _ => baseQuery.OrderByDescending(x => x.Repo.LastSyncedAt ?? x.Repo.UpdatedAt)
        };

        var rows = await ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                x.Repo.Id,
                x.Repo.ProjectId,
                x.Project.OrganizationId,
                x.OrganizationName,
                ProjectName = x.Project.Name,
                Name = x.Repo.HostedName ?? x.Project.Name,
                Mode = x.Repo.Mode.ToString(),
                Provider = x.Repo.Provider.ToString(),
                x.Repo.DefaultBranch,
                Status = x.Repo.GitRepositoryStatus.ToString(),
                x.Repo.HistoryBackfillStatus,
                x.Repo.HistoryIsComplete,
                x.Repo.LastSyncedAt,
                x.Repo.UpdatedAt
            })
            .ToListAsync(cancellationToken);

        var repoIds = rows.Select(r => r.Id).ToList();
        var commitCounts = await context.GitCommits.AsNoTracking()
            .Where(c => repoIds.Contains(c.RepositoryId))
            .GroupBy(c => c.RepositoryId)
            .Select(g => new { RepositoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RepositoryId, x => x.Count, cancellationToken);

        var userCommitCounts = await context.Contributions.AsNoTracking()
            .Where(c => c.UserId == targetUserId && c.Category == ContributionCategories.Git && c.RepositoryId != null && repoIds.Contains(c.RepositoryId.Value))
            .GroupBy(c => c.RepositoryId!.Value)
            .Select(g => new { RepositoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RepositoryId, x => x.Count, cancellationToken);

        var starCounts = await context.UserStars.AsNoTracking()
            .Where(s => s.RepositoryId != null && repoIds.Contains(s.RepositoryId.Value))
            .GroupBy(s => s.RepositoryId!.Value)
            .Select(g => new { RepositoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RepositoryId, x => x.Count, cancellationToken);

        var viewerStarred = !viewerId.HasValue
            ? new HashSet<Guid>()
            : (await context.UserStars.AsNoTracking()
                .Where(s => s.UserId == viewerId.Value && s.RepositoryId != null && repoIds.Contains(s.RepositoryId.Value))
                .Select(s => s.RepositoryId!.Value)
                .ToListAsync(cancellationToken)).ToHashSet();

        var items = rows.Select(r => new ProfileRepositoryCardDto(
            r.Id,
            r.ProjectId,
            r.OrganizationId,
            r.OrganizationName,
            r.ProjectName,
            r.Name,
            r.Mode,
            r.Provider,
            r.DefaultBranch,
            r.Status,
            r.HistoryBackfillStatus,
            r.HistoryIsComplete,
            commitCounts.GetValueOrDefault(r.Id, 0),
            userCommitCounts.GetValueOrDefault(r.Id, 0),
            starCounts.GetValueOrDefault(r.Id, 0),
            viewerStarred.Contains(r.Id),
            r.LastSyncedAt,
            r.UpdatedAt)).ToList();

        return new ProfilePagedResultDto<ProfileRepositoryCardDto>(items, page, pageSize, totalCount, page * pageSize < totalCount);
    }

    public async Task<IReadOnlyList<ProfilePinItemDto>?> GetPinsAsync(
        Guid targetUserId,
        Guid? viewerId,
        CancellationToken cancellationToken = default)
    {
        var loaded = await auth.LoadAuthorizedProfileTargetAsync(targetUserId, viewerId, cancellationToken);
        if (loaded is null)
            return null;

        var (_, _, _, isOwner) = loaded.Value;
        var visibleProjectIds = await auth.GetVisibleProjectIdsAsync(targetUserId, viewerId, isOwner, cancellationToken);
        if (visibleProjectIds.Count == 0)
            return [];

        // Fetch pins INDEPENDENTLY of any project pagination or Take(30) limit!
        var pins = await context.ProfilePins.AsNoTracking()
            .Where(p => p.UserId == targetUserId)
            .OrderBy(p => p.PinOrder)
            .Take(ProfilePin.MaxPins)
            .ToListAsync(cancellationToken);

        if (pins.Count == 0)
            return [];

        var pinnedProjectIds = pins.Where(p => p.ProjectId.HasValue && visibleProjectIds.Contains(p.ProjectId.Value)).Select(p => p.ProjectId!.Value).Distinct().ToList();
        var pinnedRepoIds = pins.Where(p => p.RepositoryId.HasValue).Select(p => p.RepositoryId!.Value).Distinct().ToList();

        var projectCards = await LoadProjectCardsByIdsAsync(pinnedProjectIds, viewerId, cancellationToken);
        var repoCards = await LoadRepositoryCardsByIdsAsync(pinnedRepoIds, visibleProjectIds, targetUserId, viewerId, cancellationToken);

        var result = new List<ProfilePinItemDto>(pins.Count);
        foreach (var pin in pins)
        {
            if (pin.ProjectId.HasValue && projectCards.TryGetValue(pin.ProjectId.Value, out var proj))
            {
                result.Add(new ProfilePinItemDto("project", pin.PinOrder, proj, null));
            }
            else if (pin.RepositoryId.HasValue && repoCards.TryGetValue(pin.RepositoryId.Value, out var repo))
            {
                result.Add(new ProfilePinItemDto("repository", pin.PinOrder, null, repo));
            }
        }

        return result;
    }

    public async Task<Result<UserProfileDto>> UpdatePinsAsync(
        Guid userId,
        IReadOnlyList<ProfilePinInputDto> pins,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        // Deduplicate preserving order
        var deduped = new List<ProfilePinInputDto>();
        var seen = new HashSet<(string, Guid)>();
        foreach (var pin in pins.Take(ProfilePin.MaxPins))
        {
            var kind = (pin.Kind ?? string.Empty).Trim().ToLowerInvariant();
            if (pin.ResourceId == Guid.Empty || kind is not ("project" or "repository"))
                return ApplicationError.Validation("PROFILE_PIN_INVALID", "Invalid pinned resource specified.");
            if (seen.Add((kind, pin.ResourceId)))
                deduped.Add(new ProfilePinInputDto(kind, pin.ResourceId));
        }

        // Verify canonical authorization for every requested pin BEFORE mutating
        var authorizedProjectIds = await auth.GetAuthorizedProjectIdsForUserAsync(userId, cancellationToken);
        var requestedProjectIds = deduped.Where(p => p.Kind == "project").Select(p => p.ResourceId).ToList();
        if (requestedProjectIds.Any(id => !authorizedProjectIds.Contains(id)))
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You can only pin projects you actively belong to.");

        var requestedRepoIds = deduped.Where(p => p.Kind == "repository").Select(p => p.ResourceId).ToList();
        if (requestedRepoIds.Count > 0)
        {
            var repoProjects = await context.GitRepositories.AsNoTracking()
                .Where(r => requestedRepoIds.Contains(r.Id) && r.DeletedAt == null)
                .Select(r => new { r.Id, r.ProjectId })
                .ToListAsync(cancellationToken);

            if (repoProjects.Count != requestedRepoIds.Count || repoProjects.Any(r => !authorizedProjectIds.Contains(r.ProjectId)))
                return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You can only pin repositories you actively belong to.");
        }

        // Atomic replacement inside a single explicit transaction so existing pins are NEVER lost if insert fails!
        var hasAmbientTx = context.Database.CurrentTransaction is not null;
        await using var tx = hasAmbientTx ? null : await context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var existingPins = await context.ProfilePins.Where(p => p.UserId == userId).ToListAsync(cancellationToken);
            if (existingPins.Count > 0)
            {
                context.ProfilePins.RemoveRange(existingPins);
                await context.SaveChangesAsync(cancellationToken);
            }

            for (var i = 0; i < deduped.Count; i++)
            {
                var item = deduped[i];
                var entity = item.Kind == "project"
                    ? ProfilePin.CreateForProject(userId, item.ResourceId, i, now)
                    : ProfilePin.CreateForRepository(userId, item.ResourceId, i, now);
                context.ProfilePins.Add(entity);
            }

            await context.SaveChangesAsync(cancellationToken);
            if (tx is not null)
                await tx.CommitAsync(cancellationToken);
        }
        catch
        {
            if (tx is not null)
                await tx.RollbackAsync(CancellationToken.None);
            throw;
        }

        // Caller (CommandHandler) loads full updated UserProfileDto via IProfileService to avoid circular DI
        return Result<UserProfileDto>.Success(default!);
    }

    private async Task<Dictionary<Guid, ProfileProjectCardDto>> LoadProjectCardsByIdsAsync(
        IReadOnlyList<Guid> projectIds,
        Guid? viewerId,
        CancellationToken cancellationToken)
    {
        if (projectIds.Count == 0) return [];

        var rows = await (
            from p in context.Projects.AsNoTracking()
            join o in context.Organizations.AsNoTracking() on p.OrganizationId equals o.Id
            where projectIds.Contains(p.Id) && p.DeletedAt == null && o.DeletedAt == null && o.Status == OrganizationStatus.Active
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
        ).ToListAsync(cancellationToken);

        var starCounts = await context.UserStars.AsNoTracking()
            .Where(s => s.ProjectId != null && projectIds.Contains(s.ProjectId.Value))
            .GroupBy(s => s.ProjectId!.Value)
            .Select(g => new { ProjectId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ProjectId, x => x.Count, cancellationToken);

        var viewerStarred = !viewerId.HasValue
            ? new HashSet<Guid>()
            : (await context.UserStars.AsNoTracking()
                .Where(s => s.UserId == viewerId.Value && s.ProjectId != null && projectIds.Contains(s.ProjectId.Value))
                .Select(s => s.ProjectId!.Value)
                .ToListAsync(cancellationToken)).ToHashSet();

        return rows.ToDictionary(
            r => r.Id,
            r => new ProfileProjectCardDto(
                r.Id, r.OrganizationId, r.OrganizationName, r.Name, r.Slug, r.Description,
                r.GodotVersion, r.Visibility, r.Status,
                starCounts.GetValueOrDefault(r.Id, 0),
                viewerStarred.Contains(r.Id),
                r.UpdatedAt));
    }

    private async Task<Dictionary<Guid, ProfileRepositoryCardDto>> LoadRepositoryCardsByIdsAsync(
        IReadOnlyList<Guid> repoIds,
        HashSet<Guid> visibleProjectIds,
        Guid targetUserId,
        Guid? viewerId,
        CancellationToken cancellationToken)
    {
        if (repoIds.Count == 0) return [];

        var rows = await (
            from r in context.GitRepositories.AsNoTracking()
            join p in context.Projects.AsNoTracking() on r.ProjectId equals p.Id
            join o in context.Organizations.AsNoTracking() on p.OrganizationId equals o.Id
            where repoIds.Contains(r.Id) &&
                  visibleProjectIds.Contains(r.ProjectId) &&
                  r.DeletedAt == null &&
                  p.DeletedAt == null &&
                  o.DeletedAt == null &&
                  o.Status == OrganizationStatus.Active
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
        ).ToListAsync(cancellationToken);

        if (rows.Count == 0) return [];
        var validIds = rows.Select(r => r.Id).ToList();

        var commitCounts = await context.GitCommits.AsNoTracking()
            .Where(c => validIds.Contains(c.RepositoryId))
            .GroupBy(c => c.RepositoryId)
            .Select(g => new { RepositoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RepositoryId, x => x.Count, cancellationToken);

        var userCommitCounts = await context.Contributions.AsNoTracking()
            .Where(c => c.UserId == targetUserId && c.Category == ContributionCategories.Git && c.RepositoryId != null && validIds.Contains(c.RepositoryId.Value))
            .GroupBy(c => c.RepositoryId!.Value)
            .Select(g => new { RepositoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RepositoryId, x => x.Count, cancellationToken);

        var starCounts = await context.UserStars.AsNoTracking()
            .Where(s => s.RepositoryId != null && validIds.Contains(s.RepositoryId.Value))
            .GroupBy(s => s.RepositoryId!.Value)
            .Select(g => new { RepositoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RepositoryId, x => x.Count, cancellationToken);

        var viewerStarred = !viewerId.HasValue
            ? new HashSet<Guid>()
            : (await context.UserStars.AsNoTracking()
                .Where(s => s.UserId == viewerId.Value && s.RepositoryId != null && validIds.Contains(s.RepositoryId.Value))
                .Select(s => s.RepositoryId!.Value)
                .ToListAsync(cancellationToken)).ToHashSet();

        return rows.ToDictionary(
            r => r.Id,
            r => new ProfileRepositoryCardDto(
                r.Id, r.ProjectId, r.OrganizationId, r.OrganizationName, r.ProjectName, r.Name,
                r.Mode, r.Provider, r.DefaultBranch, r.Status, r.HistoryBackfillStatus, r.HistoryIsComplete,
                commitCounts.GetValueOrDefault(r.Id, 0),
                userCommitCounts.GetValueOrDefault(r.Id, 0),
                starCounts.GetValueOrDefault(r.Id, 0),
                viewerStarred.Contains(r.Id),
                r.LastSyncedAt, r.UpdatedAt));
    }
}
