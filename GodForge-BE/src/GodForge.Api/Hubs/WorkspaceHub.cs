using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Security;
using GodForge.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace GodForge.Api.Hubs;

/// <summary>
/// Real-time workspace update hub with server-side session, JWT expiry, and membership enforcement.
/// Server state remains authoritative and re-fetchable.
/// </summary>
[Authorize]
public sealed class WorkspaceHub(
    Application.Common.Security.IAuthorizationService authorization,
    ISessionValidationService sessionValidation,
    ITokenBlacklistService tokenBlacklist,
    IUserRepository users,
    IClock clock,
    WorkspaceConnectionRegistry registry) : Hub
{
    public override async Task OnConnectedAsync()
    {
        if (!TryExtractIdentity(out var identity))
        {
            Context.Abort();
            return;
        }

        if (!await IsConnectionStillAuthenticatedAsync(identity, Context.ConnectionAborted))
        {
            Context.Abort();
            return;
        }

        var state = WorkspaceConnectionState.FromHubContext(
            Context,
            identity.UserId,
            identity.SessionId,
            identity.SecurityStamp,
            identity.Jti,
            identity.ExpiresAt);
        registry.Register(state);

        await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(identity.UserId), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Unregister(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    public async Task JoinProject(Guid projectId)
    {
        if (!TryExtractIdentity(out var identity))
        {
            Context.Abort();
            throw new HubException("UNAUTHORIZED");
        }

        if (!await IsConnectionStillAuthenticatedAsync(identity, Context.ConnectionAborted))
        {
            registry.Unregister(Context.ConnectionId);
            Context.Abort();
            throw new HubException("UNAUTHORIZED");
        }

        if (!await authorization.HasPermissionAsync(identity.UserId, projectId, Permissions.ProjectsRead, Context.ConnectionAborted))
            throw new HubException("RESOURCE_NOT_FOUND");

        registry.AddProject(Context.ConnectionId, projectId);
        await Groups.AddToGroupAsync(Context.ConnectionId, ProjectGroup(projectId), Context.ConnectionAborted);
    }

    public Task LeaveProject(Guid projectId)
    {
        registry.RemoveProject(Context.ConnectionId, projectId);
        return Groups.RemoveFromGroupAsync(Context.ConnectionId, ProjectGroup(projectId), Context.ConnectionAborted);
    }

    public static string ProjectGroup(Guid projectId) => $"project:{projectId:N}";
    public static string UserGroup(Guid userId) => $"user:{userId:N}";

    private async Task<bool> IsConnectionStillAuthenticatedAsync(HubIdentity identity, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        if (identity.ExpiresAt <= now)
            return false;

        if (!string.IsNullOrWhiteSpace(identity.Jti) &&
            await tokenBlacklist.IsBlacklistedAsync(identity.Jti, cancellationToken))
        {
            return false;
        }

        if (!await sessionValidation.IsValidAsync(
                identity.SessionId,
                identity.UserId,
                identity.SecurityStamp,
                now,
                cancellationToken))
        {
            return false;
        }

        var user = await users.GetByIdAsync(identity.UserId, cancellationToken);
        return user is { Status: UserStatus.Active, DeletedAt: null }
            && string.Equals(user.SecurityStamp, identity.SecurityStamp, StringComparison.Ordinal);
    }

    private bool TryExtractIdentity(out HubIdentity identity)
    {
        identity = default;
        var principal = Context.User;
        if (principal is null)
            return false;

        var userIdClaim = principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
            ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var sessionIdClaim = principal.FindFirstValue("sid");
        var securityStamp = principal.FindFirstValue("security_stamp");
        var expClaim = principal.FindFirstValue(JwtRegisteredClaimNames.Exp);
        var jti = principal.FindFirstValue(JwtRegisteredClaimNames.Jti);

        if (!Guid.TryParse(userIdClaim, out var userId) ||
            !Guid.TryParse(sessionIdClaim, out var sessionId) ||
            string.IsNullOrWhiteSpace(securityStamp) ||
            !long.TryParse(expClaim, out var expSeconds))
        {
            return false;
        }

        identity = new HubIdentity(
            userId,
            sessionId,
            securityStamp,
            jti,
            DateTimeOffset.FromUnixTimeSeconds(expSeconds));
        return true;
    }

    private readonly record struct HubIdentity(
        Guid UserId,
        Guid SessionId,
        string SecurityStamp,
        string? Jti,
        DateTimeOffset ExpiresAt);
}
