using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Features.AssetVault;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
[Route("api/v1/projects/{projectId:guid}")]
public sealed class AssetVaultController(
    IMediator mediator,
    ICurrentUser currentUser,
    IVaultAssetStore vaultStore,
    IObjectStorageService storage,
    IProjectRepository projects,
    IProjectMemberRepository projectMembers,
    IOrganizationMemberRepository orgMembers,
    IUnitOfWork unitOfWork,
    IClock clock) : BaseApiController
{
    public sealed record UpdateAssetPolicyRequest(string Visibility, string? LicenseSpdx, string? Description, IReadOnlyList<Guid>? GrantedUserIds);
    public sealed record DownloadAssetRequest(int? VersionNumber);
    public sealed record ConfigureAssetPolicyRequest(
        bool Enabled,
        string DefaultVisibility,
        IReadOnlyList<string>? ProtectedPatterns,
        IReadOnlyList<string>? ProtectedExtensions,
        IReadOnlyList<string>? ExcludedPatterns);
    public sealed class UploadAssetFormRequest
    {
        public Guid? RepositoryId { get; set; }
        public Guid? ExpectedAssetId { get; set; }
        public int? ExpectedVersionNumber { get; set; }
        public IFormFile? File { get; set; }
        public string? LogicalPath { get; set; }
        public string? DisplayName { get; set; }
        public string Visibility { get; set; } = "project";
        public string? LicenseSpdx { get; set; }
        public string? Description { get; set; }
    }

    private Guid ActorId => RequireActorId(currentUser);

    [HttpGet("assets")]
    public async Task<IActionResult> ListAssets(
        Guid projectId,
        [FromQuery] string? visibility = null,
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => HandleResult(await mediator.Send(new ListVaultAssetsQuery(projectId, ActorId, visibility, search, page, pageSize), ct));

    [HttpGet("assets/{assetId:guid}")]
    public async Task<IActionResult> GetAsset(Guid projectId, Guid assetId, CancellationToken ct)
        => HandleResult(await mediator.Send(new GetVaultAssetDetailQuery(projectId, assetId, ActorId), ct));

    [HttpPost("assets")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(55 * 1024 * 1024)]
    public async Task<IActionResult> UploadAsset(
        Guid projectId,
        [FromForm] UploadAssetFormRequest form,
        CancellationToken ct = default)
    {
        if (form.File is null || form.File.Length == 0)
            return BadRequest(new { error = new { code = "VALIDATION_ERROR", message = "A non-empty file is required." } });

        using var ms = new MemoryStream();
        await form.File.CopyToAsync(ms, ct);
        var path = string.IsNullOrWhiteSpace(form.LogicalPath) ? $"res://assets/{form.File.FileName}" : form.LogicalPath;
        var result = await mediator.Send(new UploadVaultAssetCommand(
            projectId, ActorId, path, form.DisplayName ?? form.File.FileName, form.Visibility, form.LicenseSpdx, form.Description,
            form.File.FileName, form.File.ContentType ?? "application/octet-stream", ms.ToArray(), CorrelationId, form.RepositoryId, form.ExpectedAssetId, form.ExpectedVersionNumber), ct);

        return result.IsSuccess
            ? Created($"/api/v1/projects/{projectId}/assets/{result.Value.Id}", new ApiResponse<VaultAssetDto> { Data = result.Value, Meta = new ApiMeta { CorrelationId = CorrelationId } })
            : HandleResult(result);
    }

    [HttpPut("assets/{assetId:guid}/permissions")]
    public async Task<IActionResult> UpdatePermissions(Guid projectId, Guid assetId, [FromBody] UpdateAssetPolicyRequest request, CancellationToken ct)
        => HandleResult(await mediator.Send(new UpdateVaultAssetPolicyCommand(
            projectId, assetId, ActorId, request.Visibility, request.LicenseSpdx, request.Description, request.GrantedUserIds, CorrelationId), ct));

    [HttpPost("assets/{assetId:guid}/download")]
    public async Task<IActionResult> RequestDownload(Guid projectId, Guid assetId, [FromBody] DownloadAssetRequest? request, CancellationToken ct)
    {
        var fallback = $"/api/v1/projects/{projectId}/assets/{assetId}/content" + (request?.VersionNumber is int v ? $"?version={v}" : "");
        return HandleResult(await mediator.Send(new RequestVaultAssetDownloadCommand(projectId, assetId, request?.VersionNumber, ActorId, fallback), ct));
    }

    [HttpGet("assets/{assetId:guid}/content")]
    public async Task<IActionResult> DownloadContent(Guid projectId, Guid assetId, [FromQuery] int? version = null, CancellationToken ct = default)
    {
        var project = await projects.GetByIdAsync(projectId, ct);
        if (project is null || project.DeletedAt is not null || project.Status is Domain.Enums.ProjectStatus.Deleted or Domain.Enums.ProjectStatus.Deleting) return NotFound();
        var isOrgActive = await orgMembers.IsActiveAsync(project.OrganizationId, ActorId, ct);
        var membership = isOrgActive ? await projectMembers.GetMembershipAsync(projectId, ActorId, ct) : null;
        var asset = await vaultStore.GetAssetByIdAsync(projectId, assetId, ct);
        if (asset is null || !isOrgActive || !await VaultAccessPolicy.CanReadAssetAsync(asset, ActorId, membership?.Role, isOrgActive, vaultStore, clock.UtcNow, ct))
            return NotFound();

        var versions = await vaultStore.GetVersionsAsync(asset.Id, ct);
        var ver = version.HasValue ? versions.FirstOrDefault(v => v.VersionNumber == version.Value) : versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault();
        if (ver is null || ver.QuarantineStatus != Domain.Enums.VaultAssetQuarantineStatus.Clean) return NotFound();

        var bytes = await storage.GetObjectBytesAsync(ver.ObjectKey, ct);
        if (bytes is null) return NotFound();

        await vaultStore.AddDownloadAuditAsync(Domain.Entities.Storage.VaultAssetDownloadAudit.Create(asset.Id, ver.Id, projectId, ActorId, "allowed", null, clock.UtcNow), ct);
        await unitOfWork.SaveChangesAsync(ct);

        Response.Headers.CacheControl = "private, no-store";
        return File(bytes, ver.MimeType, Path.GetFileName(asset.LogicalPath));
    }

    [HttpDelete("assets/{assetId:guid}")]
    public async Task<IActionResult> DeleteAsset(Guid projectId, Guid assetId, CancellationToken ct)
    {
        var result = await mediator.Send(new DeleteVaultAssetCommand(projectId, assetId, ActorId), ct);
        return result.IsSuccess ? NoContent() : HandleResult(result);
    }

    [HttpGet("repository/asset-manifest")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetRevisionManifest(Guid projectId, [FromQuery] string commitSha, CancellationToken ct)
        => HandleResult(await mediator.Send(new GetRevisionAssetManifestQuery(projectId, ActorId, commitSha), ct));

    [HttpGet("asset-manifest")]
    public async Task<IActionResult> GetManifest(Guid projectId, CancellationToken ct)
        => HandleResult(await mediator.Send(new GetAssetManifestQuery(projectId, ActorId), ct));

    [HttpPost("asset-manifest/validate")]
    public async Task<IActionResult> ValidateManifest(Guid projectId, CancellationToken ct)
        => HandleResult(await mediator.Send(new ValidateAssetManifestCommand(projectId, ActorId), ct));

    [HttpGet("repository/asset-policy")]
    public async Task<IActionResult> GetAssetPolicy(Guid projectId, CancellationToken ct)
        => HandleResult(await mediator.Send(new GetRepositoryAssetPolicyQuery(projectId, ActorId), ct));

    [HttpPut("repository/asset-policy")]
    public async Task<IActionResult> ConfigureAssetPolicy(Guid projectId, [FromBody] ConfigureAssetPolicyRequest request, CancellationToken ct)
        => HandleResult(await mediator.Send(new ConfigureRepositoryAssetPolicyCommand(
            projectId, ActorId, request.Enabled, request.DefaultVisibility,
            request.ProtectedPatterns ?? [], request.ProtectedExtensions ?? [], request.ExcludedPatterns ?? [],
            CorrelationId), ct));

    [HttpPost("repository/asset-policy/enforcement")]
    public async Task<IActionResult> ApplyAssetEnforcement(Guid projectId, CancellationToken ct)
        => HandleResult(await mediator.Send(new ApplyRepositoryAssetEnforcementCommand(projectId, ActorId, CorrelationId), ct));
}
