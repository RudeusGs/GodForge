using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.Delivery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/projects/{projectId:guid}/work-items")]
public sealed class WorkItemsController(IDeliveryPlatformService delivery, ICurrentUser currentUser) : BaseApiController
{
    private Guid ActorId => RequireActorId(currentUser);

    [HttpGet]
    public async Task<IActionResult> List(
        Guid projectId,
        [FromQuery] string? status = null,
        [FromQuery] string? type = null,
        [FromQuery] string? priority = null,
        [FromQuery] Guid? assigneeId = null,
        [FromQuery] Guid? milestoneId = null,
        [FromQuery] Guid? sprintId = null,
        [FromQuery] bool? blocked = null,
        [FromQuery] bool? needsReassignment = null,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
        => HandleResult(await delivery.ListWorkItemsAsync(projectId, ActorId, status, type, priority, assigneeId, milestoneId, sprintId, blocked, needsReassignment, search, sort, page, pageSize, ct));

    [HttpPost]
    public async Task<IActionResult> Create(Guid projectId, [FromBody] CreateWorkItemRequestDto request, CancellationToken ct)
    {
        var res = await delivery.CreateWorkItemAsync(projectId, ActorId, request, CorrelationId, ct);
        if (!res.IsSuccess) return HandleResult(res);
        return StatusCode(StatusCodes.Status201Created, new ApiResponse<WorkItemDetailDto>
        {
            Data = res.Value,
            Meta = new ApiMeta { CorrelationId = CorrelationId }
        });
    }

    [HttpGet("dependency-graph")]
    public async Task<IActionResult> GetDependencyGraph(Guid projectId, CancellationToken ct)
        => HandleResult(await delivery.GetWorkItemDependencyGraphAsync(projectId, ActorId, ct));

    [HttpPost("bulk-assign")]
    public async Task<IActionResult> BulkAssign(Guid projectId, [FromBody] BulkAssignWorkItemsRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.BulkAssignWorkItemsAsync(projectId, ActorId, request, CorrelationId, ct));

    [HttpGet("saved-filters")]
    public async Task<IActionResult> ListSavedFilters(Guid projectId, CancellationToken ct)
        => HandleResult(await delivery.ListSavedFiltersAsync(projectId, ActorId, ct));

    [HttpPost("saved-filters")]
    public async Task<IActionResult> CreateSavedFilter(Guid projectId, [FromBody] CreateSavedFilterRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.CreateSavedFilterAsync(projectId, ActorId, request, ct));

    [HttpDelete("saved-filters/{filterId:guid}")]
    public async Task<IActionResult> DeleteSavedFilter(Guid projectId, Guid filterId, CancellationToken ct)
    {
        var res = await delivery.DeleteSavedFilterAsync(projectId, ActorId, filterId, ct);
        return res.IsSuccess ? NoContent() : HandleResult(res);
    }

    [HttpGet("{key}")]
    public async Task<IActionResult> GetDetail(Guid projectId, string key, CancellationToken ct)
        => HandleResult(await delivery.GetWorkItemDetailAsync(projectId, ActorId, key, ct));

    [HttpPatch("{key}")]
    public async Task<IActionResult> Update(Guid projectId, string key, [FromBody] UpdateWorkItemRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.UpdateWorkItemAsync(projectId, ActorId, key, request, CorrelationId, ct));

    [HttpPost("{key}/transition")]
    public async Task<IActionResult> Transition(Guid projectId, string key, [FromBody] TransitionWorkItemRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.TransitionWorkItemAsync(projectId, ActorId, key, request, CorrelationId, ct));

    [HttpPost("{key}/dependencies")]
    public async Task<IActionResult> AddDependency(Guid projectId, string key, [FromBody] AddWorkItemDependencyRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.AddWorkItemDependencyAsync(projectId, ActorId, key, request, CorrelationId, ct));

    [HttpDelete("{key}/dependencies/{dependencyId:guid}")]
    public async Task<IActionResult> RemoveDependency(Guid projectId, string key, Guid dependencyId, [FromQuery] string? reason = null, [FromQuery] int? expectedVersion = null, CancellationToken ct = default)
        => HandleResult(await delivery.RemoveWorkItemDependencyAsync(projectId, ActorId, key, dependencyId, CorrelationId, reason, expectedVersion, ct));

    [HttpPost("{key}/checklist")]
    public async Task<IActionResult> AddChecklist(Guid projectId, string key, [FromBody] AddWorkItemChecklistRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.AddChecklistItemAsync(projectId, ActorId, key, request, ct));

    [HttpPatch("{key}/checklist/{itemId:guid}")]
    public async Task<IActionResult> UpdateChecklist(Guid projectId, string key, Guid itemId, [FromBody] UpdateWorkItemChecklistRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.UpdateChecklistItemAsync(projectId, ActorId, key, itemId, request, ct));

    [HttpDelete("{key}/checklist/{itemId:guid}")]
    public async Task<IActionResult> DeleteChecklist(Guid projectId, string key, Guid itemId, [FromQuery] string? reason = null, [FromQuery] int? expectedVersion = null, CancellationToken ct = default)
        => HandleResult(await delivery.DeleteChecklistItemAsync(projectId, ActorId, key, itemId, reason, expectedVersion, ct));

    [HttpPost("{key}/effort")]
    public async Task<IActionResult> LogEffort(Guid projectId, string key, [FromBody] LogWorkItemEffortRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.LogWorkItemEffortAsync(projectId, ActorId, key, request, ct));

    [HttpPost("{key}/git-links")]
    public async Task<IActionResult> AddGitLink(Guid projectId, string key, [FromBody] AddWorkItemGitLinkRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.AddWorkItemGitLinkAsync(projectId, ActorId, key, request, CorrelationId, ct));

    [HttpDelete("{key}/git-links/{linkId:guid}")]
    public async Task<IActionResult> RemoveGitLink(Guid projectId, string key, Guid linkId, [FromQuery] string? reason = null, [FromQuery] int? expectedVersion = null, CancellationToken ct = default)
        => HandleResult(await delivery.RemoveWorkItemGitLinkAsync(projectId, ActorId, key, linkId, reason, expectedVersion, ct));

    [HttpGet("{key}/recommendations")]
    public async Task<IActionResult> GetRecommendations(
        Guid projectId,
        string key,
        [FromQuery] string? windowMode = null,
        [FromQuery] Guid? targetId = null,
        CancellationToken ct = default)
        => HandleResult(await delivery.GetWorkItemRecommendationsAsync(projectId, ActorId, key, windowMode, targetId, ct));

    [HttpGet("{key}/development")]
    public async Task<IActionResult> GetDevelopmentPanel(Guid projectId, string key, CancellationToken ct)
        => HandleResult(await delivery.GetWorkItemDevelopmentPanelAsync(projectId, ActorId, key, ct));

    [HttpPost("{key}/branches")]
    public async Task<IActionResult> CreateBranchFromTask(Guid projectId, string key, [FromBody] CreateTaskBranchRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.CreateBranchFromWorkItemAsync(projectId, ActorId, key, request, CorrelationId, ct));

    [HttpPost("{key}/accept")]
    public async Task<IActionResult> Accept(Guid projectId, string key, [FromBody] WorkItemAcceptanceRequestDto? request, CancellationToken ct)
        => HandleResult(await delivery.AcceptWorkItemAsync(projectId, ActorId, key, request ?? new WorkItemAcceptanceRequestDto(), CorrelationId, ct));

    [HttpPost("{key}/reject")]
    public async Task<IActionResult> Reject(Guid projectId, string key, [FromBody] WorkItemAcceptanceRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.RejectWorkItemAsync(projectId, ActorId, key, request, CorrelationId, ct));

    [HttpPost("{key}/reopen")]
    public async Task<IActionResult> Reopen(Guid projectId, string key, [FromBody] WorkItemAcceptanceRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.ReopenWorkItemAsync(projectId, ActorId, key, request, CorrelationId, ct));

    [HttpGet("/api/v1/my-work")]
    public async Task<IActionResult> GetGlobalMyWork(
        [FromQuery] string? status = null,
        [FromQuery] string? priority = null,
        [FromQuery] string? deadlineBucket = null,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
        => HandleResult(await delivery.GetMyWorkAsync(ActorId, null, status, priority, deadlineBucket, search, page, pageSize, ct));

    [HttpGet("/api/v1/projects/{projectId:guid}/my-work")]
    public async Task<IActionResult> GetProjectMyWork(
        Guid projectId,
        [FromQuery] string? status = null,
        [FromQuery] string? priority = null,
        [FromQuery] string? deadlineBucket = null,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
        => HandleResult(await delivery.GetMyWorkAsync(ActorId, projectId, status, priority, deadlineBucket, search, page, pageSize, ct));
}
