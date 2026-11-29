using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace GodForge.Infrastructure.Persistence.Repositories.Profiles;

/// <summary>
/// Canonical authorization projection for User Profile, Resources, Contributions, and Social queries.
/// Enforces the exact same tenant & membership invariants as AuthorizationService:
/// - Active non-deleted user
/// - Active non-deleted organization
/// - Active organization membership
/// - Active project membership in that SAME organization
/// - Non-deleted/non-deleting project lifecycle state
/// Never treats Internal projects as publicly discoverable and never grants access when org membership is revoked.
/// </summary>
public sealed class ProfileAuthorizationHelper(GodForgeDbContext context)
{
    public static bool CanViewProfile(string visibility, Guid? viewerId, bool isOwner)
        => isOwner || visibility == "public" || (visibility == "authenticated" && viewerId.HasValue);

    public async Task<(User User, UserProfile? Profile, string Visibility, bool IsOwner)?> LoadAuthorizedProfileTargetAsync(
        Guid targetUserId,
        Guid? viewerId,
        CancellationToken cancellationToken)
    {
        var user = await context.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == targetUserId && u.Status == UserStatus.Active && u.DeletedAt == null, cancellationToken);
        if (user is null)
            return null;

        var profile = await context.UserProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.UserId == targetUserId, cancellationToken);

        var visibility = profile?.ProfileVisibility ?? "authenticated";
        var isOwner = viewerId.HasValue && viewerId.Value == targetUserId;

        if (!CanViewProfile(visibility, viewerId, isOwner))
            return null;

        // If viewer is authenticated, verify viewer account itself is active and not deleted
        if (viewerId.HasValue && !isOwner)
        {
            var viewerActive = await context.Users
                .AsNoTracking()
                .AnyAsync(u => u.Id == viewerId.Value && u.Status == UserStatus.Active && u.DeletedAt == null, cancellationToken);
            if (!viewerActive)
                return null;
        }

        return (user, profile, visibility, isOwner);
    }

    /// <summary>
    /// Returns the set of active project IDs where the given user holds BOTH an active organization membership
    /// (in an active non-deleted org) AND an active project membership (on a non-deleted/deleting project).
    /// Matches AuthorizationService.HasPermissionAsync(..., Permissions.ProjectsRead).
    /// </summary>
    public async Task<HashSet<Guid>> GetAuthorizedProjectIdsForUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        var userActive = await context.Users
            .AsNoTracking()
            .AnyAsync(u => u.Id == userId && u.Status == UserStatus.Active && u.DeletedAt == null, cancellationToken);
        if (!userActive)
            return [];

        var ids = await (
            from pm in context.ProjectMembers.AsNoTracking()
            join om in context.OrganizationMembers.AsNoTracking()
                on new { pm.OrganizationId, pm.UserId } equals new { om.OrganizationId, om.UserId }
            join o in context.Organizations.AsNoTracking() on pm.OrganizationId equals o.Id
            join p in context.Projects.AsNoTracking() on pm.ProjectId equals p.Id
            where pm.UserId == userId &&
                  pm.Status == MembershipStatus.Active &&
                  om.Status == MembershipStatus.Active &&
                  o.Status == OrganizationStatus.Active &&
                  o.DeletedAt == null &&
                  p.OrganizationId == pm.OrganizationId &&
                  p.DeletedAt == null &&
                  p.Status != ProjectStatus.Deleted &&
                  p.Status != ProjectStatus.Deleting
            select p.Id
        ).Distinct().ToListAsync(cancellationToken);

        return ids.ToHashSet();
    }

    public async Task<HashSet<Guid>> GetAuthorizedOrganizationIdsForUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        var userActive = await context.Users
            .AsNoTracking()
            .AnyAsync(u => u.Id == userId && u.Status == UserStatus.Active && u.DeletedAt == null, cancellationToken);
        if (!userActive)
            return [];

        var ids = await (
            from om in context.OrganizationMembers.AsNoTracking()
            join o in context.Organizations.AsNoTracking() on om.OrganizationId equals o.Id
            where om.UserId == userId &&
                  om.Status == MembershipStatus.Active &&
                  o.Status == OrganizationStatus.Active &&
                  o.DeletedAt == null
            select o.Id
        ).Distinct().ToListAsync(cancellationToken);

        return ids.ToHashSet();
    }

    /// <summary>
    /// Computes the intersection of projects belonging to targetUserId that viewerId is authorized to read.
    /// Anonymous viewers receive an empty set because GodForge has no Public project visibility (only Private & Internal).
    /// </summary>
    public async Task<HashSet<Guid>> GetVisibleProjectIdsAsync(Guid targetUserId, Guid? viewerId, bool isOwner, CancellationToken cancellationToken)
    {
        var targetProjects = await GetAuthorizedProjectIdsForUserAsync(targetUserId, cancellationToken);
        if (targetProjects.Count == 0)
            return [];

        if (isOwner)
            return targetProjects;

        if (!viewerId.HasValue)
            return [];

        var viewerProjects = await GetAuthorizedProjectIdsForUserAsync(viewerId.Value, cancellationToken);
        targetProjects.IntersectWith(viewerProjects);
        return targetProjects;
    }

    /// <summary>
    /// Checks whether a viewer is allowed to see a specific profile user in follower/following lists.
    /// </summary>
    public async Task<bool> CanViewerSeeTargetProfileAsync(Guid targetUserId, Guid? viewerId, CancellationToken cancellationToken)
    {
        var target = await LoadAuthorizedProfileTargetAsync(targetUserId, viewerId, cancellationToken);
        return target is not null;
    }
}
