using GodForge.Application.Common.Interfaces;
using GodForge.Application.Features.Repositories.Commands.BindForgejoIdentity;
using GodForge.Application.Features.Repositories.GitIdentity;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GodForge.Api.Controllers;

[Authorize]
public sealed class ForgejoIdentityController(IMediator mediator, ICurrentUser currentUser) : BaseApiController
{
    public sealed class BindRequest
    {
        public string PersonalToken { get; init; } = "";
        public override string ToString() => nameof(BindRequest);
    }

    public sealed record AddSshKeyRequest(string Title, string PublicKey);

    /// <summary>
    /// Legacy manual Forgejo token binding retained for backward compatibility when automated provisioning is disabled.
    /// </summary>
    [HttpPost("/api/v1/users/me/forgejo-identity")]
    [RequestSizeLimit(2048)]
    public async Task<IActionResult> Bind(BindRequest request, CancellationToken cancellationToken)
        => HandleResult(await mediator.Send(new BindForgejoIdentityCommand(RequireActorId(currentUser), request.PersonalToken), cancellationToken));

    /// <summary>
    /// Returns the authenticated user's managed Git identity status.
    /// </summary>
    [HttpGet("/api/v1/users/me/git-identity")]
    [ProducesResponseType(typeof(ApiResponse<GitIdentityStatusDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetGitIdentity(CancellationToken cancellationToken)
        => HandleResult(await mediator.Send(new GetGitIdentityStatusQuery(RequireActorId(currentUser)), cancellationToken));

    /// <summary>
    /// Idempotently requests or retries automatic Git identity provisioning for the authenticated user.
    /// </summary>
    [HttpPost("/api/v1/users/me/git-identity/provision")]
    [ProducesResponseType(typeof(ApiResponse<GitIdentityStatusDto>), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ApiResponse<GitIdentityStatusDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> RequestProvisioning(CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new RequestGitIdentityProvisioningCommand(RequireActorId(currentUser), CorrelationId), cancellationToken);
        if (!result.IsSuccess)
            return HandleResult(result);

        if (string.Equals(result.Value?.Status, "Ready", StringComparison.Ordinal))
            return HandleResult(result);

        return Accepted(new ApiResponse<GitIdentityStatusDto>
        {
            Data = result.Value,
            Meta = new ApiMeta { CorrelationId = CorrelationId }
        });
    }

    /// <summary>
    /// Lists personal SSH public keys registered on the authenticated user's managed Git identity.
    /// </summary>
    [HttpGet("/api/v1/users/me/git-ssh-keys")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GitSshKeyDto>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListSshKeys(CancellationToken cancellationToken)
        => HandleResult(await mediator.Send(new ListGitSshKeysQuery(RequireActorId(currentUser)), cancellationToken));

    /// <summary>
    /// Registers an SSH public key on the authenticated user's managed Git identity for individual Git clone/push access.
    /// </summary>
    [HttpPost("/api/v1/users/me/git-ssh-keys")]
    [RequestSizeLimit(8192)]
    [ProducesResponseType(typeof(ApiResponse<GitSshKeyDto>), StatusCodes.Status201Created)]
    public async Task<IActionResult> AddSshKey([FromBody] AddSshKeyRequest request, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new AddGitSshKeyCommand(RequireActorId(currentUser), request.Title, request.PublicKey), cancellationToken);
        if (!result.IsSuccess)
            return HandleResult(result);

        return StatusCode(StatusCodes.Status201Created, new ApiResponse<GitSshKeyDto>
        {
            Data = result.Value,
            Meta = new ApiMeta { CorrelationId = CorrelationId }
        });
    }

    /// <summary>
    /// Removes an SSH public key from the authenticated user's managed Git identity.
    /// </summary>
    [HttpDelete("/api/v1/users/me/git-ssh-keys/{keyId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteSshKey(long keyId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new DeleteGitSshKeyCommand(RequireActorId(currentUser), keyId), cancellationToken);
        return result.IsSuccess ? NoContent() : HandleResult(result);
    }

    /// <summary>
    /// Generates one-time personal HTTPS Git credentials for cloning and pushing with the user's own permissions.
    /// </summary>
    [HttpPost("/api/v1/users/me/git-credentials")]
    [ProducesResponseType(typeof(ApiResponse<GitCredentialsDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GenerateCredentials(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        return HandleResult(await mediator.Send(new GenerateGitCredentialsCommand(RequireActorId(currentUser)), cancellationToken));
    }
}
