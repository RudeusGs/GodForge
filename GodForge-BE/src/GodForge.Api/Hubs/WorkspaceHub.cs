using System.Security.Claims;
using GodForge.Application.Common.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace GodForge.Api.Hubs;

/// <summary>
/// Optional real-time workspace update hub. Server state remains authoritative and re-fetchable.
/// </summary>
[Authorize]
public sealed class WorkspaceHub(Application.Common.Security.IAuthorizationService authorization) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var userId = TryGetUserId();
        if (userId is not null)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId.Value), Context.ConnectionAborted);
        }

        await base.OnConnectedAsync();
    }

    public async Task JoinProject(Guid projectId)
    {
        var userId = TryGetUserId();
        if (userId is null)
            throw new HubException("UNAUTHORIZED");

        if (!await authorization.HasPermissionAsync(userId.Value, projectId, Permissions.ProjectsRead, Context.ConnectionAborted))
            throw new HubException("RESOURCE_NOT_FOUND");

        await Groups.AddToGroupAsync(Context.ConnectionId, ProjectGroup(projectId), Context.ConnectionAborted);
    }

    public Task LeaveProject(Guid projectId)
        => Groups.RemoveFromGroupAsync(Context.ConnectionId, ProjectGroup(projectId), Context.ConnectionAborted);

    public static string ProjectGroup(Guid projectId) => $"project:{projectId:N}";
    public static string UserGroup(Guid userId) => $"user:{userId:N}";

    private Guid? TryGetUserId()
    {
        var userIdClaim = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? Context.User?.FindFirstValue("sub");
        return Guid.TryParse(userIdClaim, out var userId) ? userId : null;
    }
}
