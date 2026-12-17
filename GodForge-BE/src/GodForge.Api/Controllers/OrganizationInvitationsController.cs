using GodForge.Api.Contracts.Organizations;
using GodForge.Application.Common.Interfaces;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/organization-invitations")]
public sealed class OrganizationInvitationsController : BaseApiController
{
    private readonly IMediator _mediator;
    private readonly ICurrentUser _currentUser;

    public OrganizationInvitationsController(IMediator mediator, ICurrentUser currentUser)
    {
        _mediator = mediator;
        _currentUser = currentUser;
    }

    [HttpGet("incoming")]
    public async Task<IActionResult> Incoming([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default)
        => HandleResult(await _mediator.Send(new GodForge.Application.Features.Organizations.Queries.ListIncomingInvitations.ListIncomingInvitationsQuery(
            RequireActorId(_currentUser), page, pageSize), cancellationToken));

    [HttpPost("incoming/{organizationId:guid}/{invitationId:guid}/accept")]
    public async Task<IActionResult> AcceptIncoming(Guid organizationId, Guid invitationId, CancellationToken cancellationToken)
        => HandleResult(await _mediator.Send(new GodForge.Application.Features.Organizations.Commands.AcceptOrganizationInvitation.AcceptOrganizationInvitationCommand(
            RequireActorId(_currentUser), string.Empty, organizationId, invitationId), cancellationToken));

    [HttpPost("accept")]
    public async Task<IActionResult> Accept([FromBody] AcceptOrganizationInvitationRequest request, CancellationToken cancellationToken)
    {
        return HandleResult(await _mediator.Send(
            new GodForge.Application.Features.Organizations.Commands.AcceptOrganizationInvitation.AcceptOrganizationInvitationCommand(
                RequireActorId(_currentUser),
                request.Token),
            cancellationToken));
    }
}
