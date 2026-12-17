using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.Delivery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/projects/{projectId:guid}")]
public sealed class PlanningController(IDeliveryPlatformService delivery, ICurrentUser currentUser) : BaseApiController
{
    private Guid ActorId => RequireActorId(currentUser);

    // --- Project Plan & Baselines ---

    [HttpGet("plan")]
    public async Task<IActionResult> GetPlan(Guid projectId, CancellationToken ct)
        => HandleResult(await delivery.GetProjectPlanAsync(projectId, ActorId, ct));

    [HttpPut("plan")]
    public async Task<IActionResult> UpsertPlan(Guid projectId, [FromBody] UpsertProjectPlanRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.UpsertProjectPlanAsync(projectId, ActorId, request, CorrelationId, ct));

    [HttpPost("plan/baseline")]
    public async Task<IActionResult> ApproveBaseline(Guid projectId, [FromBody] ApproveBaselineRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.ApprovePlanBaselineAsync(projectId, ActorId, request, CorrelationId, ct));

    [HttpGet("plan/versions")]
    public async Task<IActionResult> ListPlanVersions(Guid projectId, CancellationToken ct)
        => HandleResult(await delivery.ListPlanVersionsAsync(projectId, ActorId, ct));

    // --- Milestones ---

    [HttpGet("milestones")]
    public async Task<IActionResult> ListMilestones(Guid projectId, CancellationToken ct)
        => HandleResult(await delivery.ListMilestonesAsync(projectId, ActorId, ct));

    [HttpPost("milestones")]
    public async Task<IActionResult> CreateMilestone(Guid projectId, [FromBody] CreateMilestoneRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.CreateMilestoneAsync(projectId, ActorId, request, CorrelationId, ct));

    [HttpPatch("milestones/{milestoneId:guid}")]
    public async Task<IActionResult> UpdateMilestone(Guid projectId, Guid milestoneId, [FromBody] UpdateMilestoneRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.UpdateMilestoneAsync(projectId, ActorId, milestoneId, request, CorrelationId, ct));

    [HttpPost("milestones/{milestoneId:guid}/accept")]
    public async Task<IActionResult> AcceptMilestone(Guid projectId, Guid milestoneId, [FromBody] MilestoneActionRequestDto? request, CancellationToken ct)
        => HandleResult(await delivery.AcceptMilestoneAsync(projectId, ActorId, milestoneId, request ?? new MilestoneActionRequestDto(), CorrelationId, ct));

    [HttpPost("milestones/{milestoneId:guid}/cancel")]
    public async Task<IActionResult> CancelMilestone(Guid projectId, Guid milestoneId, [FromBody] MilestoneActionRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.CancelMilestoneAsync(projectId, ActorId, milestoneId, request, CorrelationId, ct));

    [HttpPost("milestones/{milestoneId:guid}/reopen")]
    public async Task<IActionResult> ReopenMilestone(Guid projectId, Guid milestoneId, [FromBody] MilestoneActionRequestDto? request, CancellationToken ct)
        => HandleResult(await delivery.ReopenMilestoneAsync(projectId, ActorId, milestoneId, request ?? new MilestoneActionRequestDto(), CorrelationId, ct));

    // --- Optional Sprints ---

    [HttpGet("sprints")]
    public async Task<IActionResult> ListSprints(Guid projectId, CancellationToken ct)
        => HandleResult(await delivery.ListSprintsAsync(projectId, ActorId, ct));

    [HttpPost("sprints")]
    public async Task<IActionResult> CreateSprint(Guid projectId, [FromBody] CreateSprintRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.CreateSprintAsync(projectId, ActorId, request, ct));

    [HttpPatch("sprints/{sprintId:guid}")]
    public async Task<IActionResult> UpdateSprint(Guid projectId, Guid sprintId, [FromBody] UpdateSprintRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.UpdateSprintAsync(projectId, ActorId, sprintId, request, ct));

    // --- Explainable Progress & Historical Snapshots ---

    [HttpGet("progress")]
    public async Task<IActionResult> GetProgress(Guid projectId, CancellationToken ct)
        => HandleResult(await delivery.GetProjectProgressAsync(projectId, ActorId, ct));

    [HttpGet("progress/history")]
    public async Task<IActionResult> GetProgressHistory(Guid projectId, [FromQuery] int days = 90, CancellationToken ct = default)
        => HandleResult(await delivery.GetProgressHistoryAsync(projectId, ActorId, days, ct));

    [HttpPost("progress/snapshot")]
    public async Task<IActionResult> CaptureSnapshot(Guid projectId, CancellationToken ct)
        => HandleResult(await delivery.CaptureProgressSnapshotAsync(projectId, ActorId, ct));

    // --- Team Workload & Capacity ---

    [HttpGet("workload")]
    public async Task<IActionResult> GetWorkload(
        Guid projectId,
        [FromQuery] string? windowMode = null,
        [FromQuery] Guid? targetId = null,
        [FromQuery] DateOnly? startDate = null,
        [FromQuery] DateOnly? endDate = null,
        CancellationToken ct = default)
        => HandleResult(await delivery.GetTeamWorkloadAsync(projectId, ActorId, windowMode, targetId, startDate, endDate, ct));

    [HttpPut("workload/capacity/{userId:guid}")]
    public async Task<IActionResult> SetCapacity(Guid projectId, Guid userId, [FromBody] SetMemberCapacityRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.SetMemberCapacityAsync(projectId, ActorId, userId, request, ct));

    // --- Schedule Impact Preview & Project Risks ---

    [HttpPost("planning/schedule-impact-preview")]
    public async Task<IActionResult> PreviewScheduleImpact(Guid projectId, [FromBody] ScheduleImpactPreviewRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.PreviewScheduleImpactAsync(projectId, ActorId, request, ct));

    [HttpGet("risks")]
    public async Task<IActionResult> GetProjectRisks(Guid projectId, CancellationToken ct)
        => HandleResult(await delivery.GetProjectRisksAsync(projectId, ActorId, ct));

    // --- Delivery Policy & Delegations ---

    [HttpGet("delivery-policy")]
    public async Task<IActionResult> GetDeliveryPolicy(Guid projectId, CancellationToken ct)
        => HandleResult(await delivery.GetDeliveryPolicyAsync(projectId, ActorId, ct));

    [HttpPut("delivery-policy")]
    public async Task<IActionResult> UpdateDeliveryPolicy(Guid projectId, [FromBody] UpdateProjectDeliveryPolicyRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.UpdateDeliveryPolicyAsync(projectId, ActorId, request, CorrelationId, ct));

    [HttpGet("delegations")]
    public async Task<IActionResult> ListDelegations(Guid projectId, CancellationToken ct)
        => HandleResult(await delivery.ListDelegationsAsync(projectId, ActorId, ct));

    [HttpPost("delegations")]
    public async Task<IActionResult> GrantDelegation(Guid projectId, [FromBody] GrantDelegationRequestDto request, CancellationToken ct)
        => HandleResult(await delivery.GrantDelegationAsync(projectId, ActorId, request, CorrelationId, ct));

    [HttpDelete("delegations/{delegationId:guid}")]
    public async Task<IActionResult> RevokeDelegation(Guid projectId, Guid delegationId, CancellationToken ct)
    {
        var res = await delivery.RevokeDelegationAsync(projectId, ActorId, delegationId, CorrelationId, ct);
        return res.IsSuccess ? NoContent() : HandleResult(res);
    }
}
