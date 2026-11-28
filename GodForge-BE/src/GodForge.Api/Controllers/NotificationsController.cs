using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.Collaboration;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/notifications")]
public sealed class NotificationsController(IMediator mediator, ICurrentUser currentUser) : BaseApiController
{
    private Guid ActorId => RequireActorId(currentUser);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool unreadOnly = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => HandleResult(await mediator.Send(new ListNotificationsQuery(ActorId, unreadOnly, page, pageSize), ct));

    [HttpPost("{notificationId:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid notificationId, CancellationToken ct)
    {
        var res = await mediator.Send(new MarkNotificationReadCommand(ActorId, notificationId), ct);
        return res.IsSuccess ? NoContent() : HandleResult(res);
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        var res = await mediator.Send(new MarkAllNotificationsReadCommand(ActorId), ct);
        return res.IsSuccess ? NoContent() : HandleResult(res);
    }
}
