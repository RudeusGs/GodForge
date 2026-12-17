using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.Collaboration;
using GodForge.Application.Features.Delivery;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/notifications")]
public sealed class NotificationsController(
    IMediator mediator,
    ICurrentUser currentUser,
    ICollaborationStore? collaborationStore = null,
    IDeliveryPlatformService? delivery = null) : BaseApiController
{
    private Guid ActorId => RequireActorId(currentUser);

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] bool unreadOnly = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? category = null,
        [FromQuery] Guid? projectId = null,
        [FromQuery] bool includeArchived = false,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(new ListNotificationsQuery(ActorId, unreadOnly, page, pageSize, category, projectId, includeArchived), ct));

    [HttpGet("unread-count")]
    public async Task<IActionResult> UnreadCount(CancellationToken ct)
    {
        var count = collaborationStore is not null
            ? await collaborationStore.GetUnreadNotificationCountAsync(ActorId, ct)
            : 0;
        return Ok(new ApiResponse<object> { Data = new { unreadCount = count }, Meta = new ApiMeta { CorrelationId = CorrelationId } });
    }

    [HttpGet("action-required")]
    public async Task<IActionResult> ActionRequired([FromQuery] Guid? projectId = null, [FromQuery] int limit = 50, CancellationToken ct = default)
        => HandleResult(await mediator.Send(new GetActionRequiredQuery(ActorId, projectId, limit), ct));

    [HttpPost("{notificationId:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid notificationId, CancellationToken ct)
    {
        var res = await mediator.Send(new MarkNotificationReadCommand(ActorId, notificationId), ct);
        return res.IsSuccess ? NoContent() : HandleResult(res);
    }

    [HttpPost("{notificationId:guid}/unread")]
    public async Task<IActionResult> MarkUnread(Guid notificationId, CancellationToken ct)
    {
        var res = await mediator.Send(new MarkNotificationUnreadCommand(ActorId, notificationId), ct);
        return res.IsSuccess ? NoContent() : HandleResult(res);
    }

    [HttpPost("{notificationId:guid}/archive")]
    public async Task<IActionResult> Archive(Guid notificationId, CancellationToken ct)
    {
        var res = await mediator.Send(new ArchiveNotificationCommand(ActorId, notificationId), ct);
        return res.IsSuccess ? NoContent() : HandleResult(res);
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        var res = await mediator.Send(new MarkAllNotificationsReadCommand(ActorId), ct);
        return res.IsSuccess ? NoContent() : HandleResult(res);
    }

    [HttpGet("/api/v1/users/me/notification-preferences")]
    public async Task<IActionResult> GetPreferences(CancellationToken ct)
        => HandleResult(await delivery!.GetNotificationPreferencesAsync(ActorId, ct));

    [HttpPut("/api/v1/users/me/notification-preferences")]
    public async Task<IActionResult> UpdatePreferences([FromBody] UpdateNotificationPreferencesRequestDto request, CancellationToken ct)
        => HandleResult(await delivery!.UpdateNotificationPreferencesAsync(ActorId, request, ct));
}
