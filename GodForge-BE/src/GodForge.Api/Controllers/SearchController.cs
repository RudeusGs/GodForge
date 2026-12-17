using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.Intelligence.Queries;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/search")]
public sealed class SearchController(IMediator mediator, ICurrentUser currentUser) : BaseApiController
{
    [HttpGet]
    public async Task<IActionResult> Search(
        [FromQuery] string q = "",
        [FromQuery] Guid? projectId = null,
        [FromQuery] string? type = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
        => HandleResult(await mediator.Send(
            new GlobalSearchQuery(RequireActorId(currentUser), q, projectId, type, page, pageSize),
            cancellationToken));
}
