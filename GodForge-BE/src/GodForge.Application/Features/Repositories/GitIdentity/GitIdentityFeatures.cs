using System.Text.RegularExpressions;
using FluentValidation;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Messages;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using MediatR;

namespace GodForge.Application.Features.Repositories.GitIdentity;

public sealed class AutomaticGitIdentityEnqueuer(
    IForgejoIdentityProvisioner provisioner,
    IHostedRepositoryAccessStore accessStore,
    IOutboxWriter outbox) : IAutomaticGitIdentityEnqueuer
{
    public async Task EnqueueForNewUserAsync(
        Guid userId,
        string displayName,
        string correlationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (!provisioner.IsConfigured)
            return;

        var existing = await accessStore.GetIdentityAsync(userId, cancellationToken);
        if (existing is not null)
            return;

        var identity = ForgejoIdentity.CreatePendingAutomatic(userId, now);
        await accessStore.AddIdentityAsync(identity, cancellationToken);
        await outbox.EnqueueAsync(
            WorkerQueueNames.ForgejoIdentityProvision,
            new ForgejoIdentityProvisionJobMessage
            {
                JobId = identity.Id,
                UserId = userId,
                DisplayName = displayName,
                ProvisionMarker = identity.ProvisionMarker!,
                ProjectId = Guid.Empty,
                OrganizationId = Guid.Empty,
                CorrelationId = correlationId,
                InputHash = identity.ProvisionMarker,
                CreatedAt = now
            },
            cancellationToken);
    }
}

public sealed record GetGitIdentityStatusQuery(Guid ActorId) : IRequest<Result<GitIdentityStatusDto>>;

public sealed class GetGitIdentityStatusQueryHandler(
    IHostedRepositoryAccessStore accessStore,
    IForgejoIdentityProvisioner provisioner)
    : IRequestHandler<GetGitIdentityStatusQuery, Result<GitIdentityStatusDto>>
{
    public async Task<Result<GitIdentityStatusDto>> Handle(
        GetGitIdentityStatusQuery request,
        CancellationToken cancellationToken)
    {
        var identity = await accessStore.GetIdentityAsync(request.ActorId, cancellationToken);
        if (identity is null)
        {
            return new GitIdentityStatusDto(
                AutomaticProvisioningEnabled: provisioner.IsConfigured,
                Status: "NotProvisioned",
                Source: null,
                Username: null,
                ProviderUrl: provisioner.PublicUrl,
                LastErrorCode: null,
                VerifiedAt: null,
                UpdatedAt: null,
                CanRetryProvisioning: provisioner.IsConfigured);
        }

        var canRetry = provisioner.IsConfigured &&
            identity.Status is ForgejoIdentityStatus.Failed or ForgejoIdentityStatus.Conflict or ForgejoIdentityStatus.Pending;

        return new GitIdentityStatusDto(
            AutomaticProvisioningEnabled: provisioner.IsConfigured,
            Status: identity.Status.ToString(),
            Source: identity.Source.ToString(),
            Username: identity.Login,
            ProviderUrl: provisioner.PublicUrl,
            LastErrorCode: identity.LastErrorCode,
            VerifiedAt: identity.VerifiedAt,
            UpdatedAt: identity.UpdatedAt,
            CanRetryProvisioning: canRetry);
    }
}

public sealed record RequestGitIdentityProvisioningCommand(Guid ActorId, string CorrelationId)
    : IRequest<Result<GitIdentityStatusDto>>;

public sealed class RequestGitIdentityProvisioningCommandHandler(
    IUserRepository users,
    IHostedRepositoryAccessStore accessStore,
    IForgejoIdentityProvisioner provisioner,
    IOutboxWriter outbox,
    IUnitOfWork unitOfWork,
    IAuditWriter audit,
    IClock clock)
    : IRequestHandler<RequestGitIdentityProvisioningCommand, Result<GitIdentityStatusDto>>
{
    public async Task<Result<GitIdentityStatusDto>> Handle(
        RequestGitIdentityProvisioningCommand request,
        CancellationToken cancellationToken)
    {
        if (!provisioner.IsConfigured)
            return ApplicationError.Conflict("GIT_IDENTITY_PROVISIONING_DISABLED", "Automated Git identity provisioning is not enabled.");

        var user = await users.GetByIdAsync(request.ActorId, cancellationToken);
        if (user is null || user.Status != UserStatus.Active)
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "Only active users can provision a Git identity.");

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await unitOfWork.AcquireResourceLockAsync("forgejo-identity", request.ActorId, cancellationToken);
            unitOfWork.ClearTrackedChanges();

            var now = clock.UtcNow;
            var identity = await accessStore.GetIdentityAsync(request.ActorId, cancellationToken);
            if (identity is { IsReady: true })
            {
                return new GitIdentityStatusDto(
                    AutomaticProvisioningEnabled: true,
                    Status: identity.Status.ToString(),
                    Source: identity.Source.ToString(),
                    Username: identity.Login,
                    ProviderUrl: provisioner.PublicUrl,
                    LastErrorCode: null,
                    VerifiedAt: identity.VerifiedAt,
                    UpdatedAt: identity.UpdatedAt,
                    CanRetryProvisioning: false);
            }

            if (identity is null)
            {
                identity = ForgejoIdentity.CreatePendingAutomatic(request.ActorId, now);
                await accessStore.AddIdentityAsync(identity, cancellationToken);
            }
            else if (identity.Status != ForgejoIdentityStatus.Provisioning)
            {
                identity.RequestAutomaticRetry(now);
            }

            await outbox.EnqueueAsync(
                WorkerQueueNames.ForgejoIdentityProvision,
                new ForgejoIdentityProvisionJobMessage
                {
                    JobId = identity.Id,
                    UserId = request.ActorId,
                    DisplayName = user.DisplayName,
                    ProvisionMarker = identity.ProvisionMarker ?? ForgejoIdentity.BuildMarker(request.ActorId),
                    ProjectId = Guid.Empty,
                    OrganizationId = Guid.Empty,
                    CorrelationId = request.CorrelationId,
                    InputHash = identity.ProvisionMarker,
                    CreatedAt = now
                },
                cancellationToken);

            await audit.WriteAuditAsync(
                request.ActorId,
                null,
                "git.identity.provisioning_requested",
                "user",
                request.ActorId,
                "queued",
                new { status = identity.Status.ToString() },
                cancellationToken);

            await unitOfWork.SaveChangesAsync(cancellationToken);
            await unitOfWork.CommitTransactionAsync(cancellationToken);

            return new GitIdentityStatusDto(
                AutomaticProvisioningEnabled: true,
                Status: identity.Status.ToString(),
                Source: identity.Source.ToString(),
                Username: identity.Login,
                ProviderUrl: provisioner.PublicUrl,
                LastErrorCode: identity.LastErrorCode,
                VerifiedAt: identity.VerifiedAt,
                UpdatedAt: identity.UpdatedAt,
                CanRetryProvisioning: false);
        }
        finally
        {
            await unitOfWork.RollbackTransactionAsync(CancellationToken.None);
        }
    }
}

public sealed record ListGitSshKeysQuery(Guid ActorId) : IRequest<Result<IReadOnlyList<GitSshKeyDto>>>;

public sealed class ListGitSshKeysQueryHandler(
    IHostedRepositoryAccessStore accessStore,
    IForgejoIdentityProvisioner provisioner)
    : IRequestHandler<ListGitSshKeysQuery, Result<IReadOnlyList<GitSshKeyDto>>>
{
    public async Task<Result<IReadOnlyList<GitSshKeyDto>>> Handle(
        ListGitSshKeysQuery request,
        CancellationToken cancellationToken)
    {
        if (!provisioner.IsConfigured)
            return ApplicationError.Conflict("GIT_IDENTITY_PROVISIONING_DISABLED", "Automated Git identity management is not enabled.");

        var identity = await accessStore.GetIdentityAsync(request.ActorId, cancellationToken);
        if (identity is not { IsReady: true })
            return ApplicationError.Conflict("GIT_IDENTITY_NOT_READY", "Your Git identity is not ready yet.");

        try
        {
            var keys = await provisioner.ListSshKeysAsync(identity.Login!, identity.ProviderUserId!.Value, cancellationToken);
            return Result<IReadOnlyList<GitSshKeyDto>>.Success(keys);
        }
        catch (HostedGitException ex)
        {
            return ApplicationError.ServiceUnavailable(ex.Code, "Git provider is temporarily unavailable.");
        }
    }
}

public sealed record AddGitSshKeyCommand(Guid ActorId, string Title, string PublicKey) : IRequest<Result<GitSshKeyDto>>;

public sealed class AddGitSshKeyCommandValidator : AbstractValidator<AddGitSshKeyCommand>
{
    private static readonly Regex SupportedSshKeyPattern = new(
        @"^(ssh-ed25519|ssh-rsa|ecdsa-sha2-nistp256|ecdsa-sha2-nistp384|ecdsa-sha2-nistp521|sk-ssh-ed25519@openssh\.com)\s+[A-Za-z0-9+/=]{20,}(\s+[^\r\n]{1,120})?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public AddGitSshKeyCommandValidator()
    {
        RuleFor(x => x.Title)
            .NotEmpty()
            .MaximumLength(80);
        RuleFor(x => x.PublicKey)
            .NotEmpty()
            .MaximumLength(4096)
            .Must(key => !string.IsNullOrWhiteSpace(key) && SupportedSshKeyPattern.IsMatch(key.Trim()))
            .WithMessage("Provide a valid OpenSSH public key (ssh-ed25519, ssh-rsa, or ecdsa-sha2).");
    }
}

public sealed class AddGitSshKeyCommandHandler(
    IHostedRepositoryAccessStore accessStore,
    IForgejoIdentityProvisioner provisioner,
    IAuditWriter audit,
    IUnitOfWork unitOfWork)
    : IRequestHandler<AddGitSshKeyCommand, Result<GitSshKeyDto>>
{
    public async Task<Result<GitSshKeyDto>> Handle(
        AddGitSshKeyCommand request,
        CancellationToken cancellationToken)
    {
        if (!provisioner.IsConfigured)
            return ApplicationError.Conflict("GIT_IDENTITY_PROVISIONING_DISABLED", "Automated Git identity management is not enabled.");

        var identity = await accessStore.GetIdentityAsync(request.ActorId, cancellationToken);
        if (identity is not { IsReady: true })
            return ApplicationError.Conflict("GIT_IDENTITY_NOT_READY", "Your Git identity is not ready yet.");

        try
        {
            var created = await provisioner.AddSshKeyAsync(
                identity.Login!,
                identity.ProviderUserId!.Value,
                request.Title.Trim(),
                request.PublicKey.Trim(),
                cancellationToken);

            await audit.WriteAuditAsync(
                request.ActorId,
                null,
                "git.ssh_key.added",
                "user",
                request.ActorId,
                "success",
                new { keyId = created.Id, title = created.Title, keyType = created.KeyType },
                cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            return created;
        }
        catch (HostedGitException ex) when (ex.Code is "GIT_SSH_KEY_INVALID" or "GIT_SSH_KEY_DUPLICATE")
        {
            return ex.Code == "GIT_SSH_KEY_DUPLICATE"
                ? ApplicationError.Conflict(ex.Code, "This SSH public key is already registered.")
                : ApplicationError.Validation(ex.Code, "The SSH public key is invalid.");
        }
        catch (HostedGitException ex)
        {
            return ApplicationError.ServiceUnavailable(ex.Code, "Git provider is temporarily unavailable.");
        }
    }
}

public sealed record DeleteGitSshKeyCommand(Guid ActorId, long KeyId) : IRequest<Result>;

public sealed class DeleteGitSshKeyCommandHandler(
    IHostedRepositoryAccessStore accessStore,
    IForgejoIdentityProvisioner provisioner,
    IAuditWriter audit,
    IUnitOfWork unitOfWork)
    : IRequestHandler<DeleteGitSshKeyCommand, Result>
{
    public async Task<Result> Handle(
        DeleteGitSshKeyCommand request,
        CancellationToken cancellationToken)
    {
        if (!provisioner.IsConfigured)
            return ApplicationError.Conflict("GIT_IDENTITY_PROVISIONING_DISABLED", "Automated Git identity management is not enabled.");

        if (request.KeyId <= 0)
            return ApplicationError.Validation("GIT_SSH_KEY_INVALID", "Invalid SSH key identifier.");

        var identity = await accessStore.GetIdentityAsync(request.ActorId, cancellationToken);
        if (identity is not { IsReady: true })
            return ApplicationError.Conflict("GIT_IDENTITY_NOT_READY", "Your Git identity is not ready yet.");

        try
        {
            await provisioner.DeleteSshKeyAsync(
                identity.Login!,
                identity.ProviderUserId!.Value,
                request.KeyId,
                cancellationToken);

            await audit.WriteAuditAsync(
                request.ActorId,
                null,
                "git.ssh_key.removed",
                "user",
                request.ActorId,
                "success",
                new { keyId = request.KeyId },
                cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            return Result.Success();
        }
        catch (HostedGitException ex) when (ex.Code == "GIT_SSH_KEY_NOT_FOUND")
        {
            return ApplicationError.NotFound(ex.Code, "SSH key was not found.");
        }
        catch (HostedGitException ex)
        {
            return ApplicationError.ServiceUnavailable(ex.Code, "Git provider is temporarily unavailable.");
        }
    }
}

public sealed record GenerateGitCredentialsCommand(Guid ActorId) : IRequest<Result<GitCredentialsDto>>;

public sealed class GenerateGitCredentialsCommandHandler(
    IHostedRepositoryAccessStore accessStore,
    IForgejoIdentityProvisioner provisioner,
    IAuditWriter audit,
    IUnitOfWork unitOfWork)
    : IRequestHandler<GenerateGitCredentialsCommand, Result<GitCredentialsDto>>
{
    public async Task<Result<GitCredentialsDto>> Handle(
        GenerateGitCredentialsCommand request,
        CancellationToken cancellationToken)
    {
        if (!provisioner.IsConfigured)
            return ApplicationError.Conflict("GIT_IDENTITY_PROVISIONING_DISABLED", "Automated Git access management is not enabled.");

        var identity = await accessStore.GetIdentityAsync(request.ActorId, cancellationToken);
        if (identity is not { IsReady: true })
            return ApplicationError.Conflict("GIT_IDENTITY_NOT_READY", "Your Git account is still being prepared.");

        try
        {
            var credentials = await provisioner.RotateGitPasswordAsync(
                identity.Login!,
                identity.ProviderUserId!.Value,
                cancellationToken);

            await audit.WriteAuditAsync(
                request.ActorId,
                null,
                "git.credentials.rotated",
                "user",
                request.ActorId,
                "success",
                null,
                cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            return credentials;
        }
        catch (HostedGitException ex)
        {
            return ApplicationError.ServiceUnavailable(ex.Code, "Git provider is temporarily unavailable.");
        }
    }
}
