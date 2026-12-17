using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Domain.Enums;
using MediatR;

namespace GodForge.Application.Features.Organizations.Queries.ListIncomingInvitations;

public sealed record IncomingOrganizationInvitationDto(Guid Id, Guid OrganizationId, string OrganizationName, string Role, DateTimeOffset ExpiresAt);
public sealed record ListIncomingInvitationsQuery(Guid ActorId, int Page, int PageSize) : IRequest<Result<PagedResult<IncomingOrganizationInvitationDto>>>;

public sealed class ListIncomingInvitationsQueryHandler(IUserInviteRepository invitations, IUserRepository users, IClock clock)
    : IRequestHandler<ListIncomingInvitationsQuery, Result<PagedResult<IncomingOrganizationInvitationDto>>>
{
    public async Task<Result<PagedResult<IncomingOrganizationInvitationDto>>> Handle(ListIncomingInvitationsQuery request, CancellationToken cancellationToken)
    {
        var page = Math.Clamp(request.Page, 1, 1000000);
        var pageSize = Math.Clamp(request.PageSize, 1, 50);
        var user = await users.GetByIdAsync(request.ActorId, cancellationToken);
        if (user is null || user.Status != UserStatus.Active || user.EmailVerifiedAt is null || user.DeletedAt is not null)
            return new PagedResult<IncomingOrganizationInvitationDto>([], page, pageSize, 0);
        return await invitations.GetIncomingAsync(user.NormalizedEmail, clock.UtcNow, page, pageSize, cancellationToken);
    }
}
