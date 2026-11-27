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
    public async Task JoinProject(Guid projectId)
    {
        var userIdClaim = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? Context.User?.FindFirstValue("sub");
        if (!Guid.TryParse(userIdClaim, out var userId))
            throw new HubException("UNAUTHORIZED");

        if (!await authorization.HasPermissionAsync(userId, projectId, Permissions.ProjectsRead, Context.ConnectionAborted))
            throw new HubException("RESOURCE_NOT_FOUND");

        await Groups.AddToGroupAsync(Context.ConnectionId, ProjectGroup(projectId), Context.ConnectionAborted);
    }

    public Task LeaveProject(Guid projectId)
        => Groups.RemoveFromGroupAsync(Context.ConnectionId, ProjectGroup(projectId), Context.ConnectionAborted);

    public static string ProjectGroup(Guid projectId) => $"project:{projectId:N}";
}
