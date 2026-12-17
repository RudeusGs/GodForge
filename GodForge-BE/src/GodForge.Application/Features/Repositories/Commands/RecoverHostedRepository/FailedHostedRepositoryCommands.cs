using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Enums;
using MediatR;

namespace GodForge.Application.Features.Repositories.Commands.RecoverHostedRepository;

public sealed record AbandonFailedHostedRepositoryCommand(
    Guid ProjectId,
    Guid ActorId,
    string CorrelationId) : IRequest<Result>;

public sealed class AbandonFailedHostedRepositoryCommandHandler(
    IProjectRepository projects,
    IOrganizationRepository organizations,
    IGitRepositoryRepository repositories,
    IJobRepository jobs,
    IAuthorizationService authorization,
    IHostedGitService provider,
    IUnitOfWork unitOfWork,
    IActivityWriter activity,
    IAuditWriter audit,
    IClock clock)
    : IRequestHandler<AbandonFailedHostedRepositoryCommand, Result>
{
    private static readonly TimeSpan ActiveProvisionLeaseWindow = TimeSpan.FromMinutes(3);

    public async Task<Result> Handle(
        AbandonFailedHostedRepositoryCommand request,
        CancellationToken cancellationToken)
    {
        var preview = await repositories.GetByProjectIdAsync(request.ProjectId, cancellationToken);
        var ownedProviderRepoExists = false;
        if (preview is { Mode: RepositoryMode.InternalHosted, HostedRepositoryId: null } &&
            preview.GitRepositoryStatus is GitRepositoryStatus.ProvisioningFailed or GitRepositoryStatus.RecoveryRequired &&
            provider.IsConfigured &&
            !string.IsNullOrWhiteSpace(preview.ProvisionIdentity))
        {
            try
            {
                ownedProviderRepoExists = await provider.FindOwnedRepositoryAsync(preview.ProvisionIdentity, cancellationToken) is not null;
            }
            catch (HostedGitException)
            {
                // Provider unreachable during outage: allow abandoning an unprovisioned failed setup
                // so the user is not trapped and can switch to an external repository.
                ownedProviderRepoExists = false;
            }
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var project = await projects.GetByIdAsync(request.ProjectId, cancellationToken);
            if (project is not null)
            {
                await unitOfWork.AcquireResourceLockAsync("organization-membership", project.OrganizationId, cancellationToken);
                await unitOfWork.AcquireResourceLockAsync("organization-project-catalog", project.OrganizationId, cancellationToken);
                await unitOfWork.AcquireResourceLockAsync("project-membership", request.ProjectId, cancellationToken);
            }
            unitOfWork.ClearTrackedChanges();

            if (!await authorization.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.RepositoryRead, cancellationToken))
                return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository was not found.");
            if (!await authorization.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.RepositoryManage, cancellationToken))
                return ApplicationError.Forbidden("REPOSITORY_PERMISSION_DENIED", "You cannot manage this repository.");

            project = await projects.GetByIdAsync(request.ProjectId, cancellationToken);
            var organization = await organizations.GetByIdAsync(project!.OrganizationId, cancellationToken);
            if (project.Status != ProjectStatus.Active || organization?.Status != OrganizationStatus.Active)
                return ApplicationError.Conflict("PROJECT_NOT_ACTIVE", "An active project and organization are required.");

            var repository = await repositories.GetByProjectIdAsync(request.ProjectId, cancellationToken);
            if (repository is null)
                return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "No repository is configured for this project.");

            if (repository.Mode != RepositoryMode.InternalHosted ||
                repository.HostedRepositoryId is not null ||
                repository.GitRepositoryStatus is not (GitRepositoryStatus.ProvisioningFailed or GitRepositoryStatus.RecoveryRequired))
            {
                return ApplicationError.Conflict("REPOSITORY_ABANDON_NOT_ALLOWED", "Only a failed, unprovisioned hosted repository setup can be abandoned.");
            }

            var now = clock.UtcNow;
            if (await jobs.HasActiveHostedProvisionJobAsync(repository.Id, now.Subtract(ActiveProvisionLeaseWindow), cancellationToken))
                return ApplicationError.Conflict("REPOSITORY_PROVISIONING_IN_PROGRESS", "A repository provisioning attempt is still active.");

            if (ownedProviderRepoExists)
            {
                repository.MarkRecoveryRequired("REPOSITORY_RECOVERY_REQUIRED", now);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                await unitOfWork.CommitTransactionAsync(cancellationToken);
                return ApplicationError.Conflict("REPOSITORY_RECOVERY_REQUIRED", "The hosted repository already exists on the provider and must be recovered instead of abandoned.");
            }

            var abandonedProvisionIdentity = repository.ProvisionIdentity;
            var abandonedHostedName = repository.HostedName;
            repository.AbandonFailedHostedSetup(now);
            await jobs.CancelHostedProvisionJobsAsync(repository.Id, now, cancellationToken);

            await activity.WriteAsync(
                request.ProjectId,
                request.ActorId,
                "repository.failed_setup.abandoned",
                "repository",
                repository.Id.ToString(),
                ActivityStatus.Succeeded,
                request.CorrelationId,
                null,
                cancellationToken);
            await audit.WriteAuditAsync(
                request.ActorId,
                request.ProjectId,
                "repository.failed_setup.abandoned",
                "repository",
                repository.Id,
                "success",
                new { hostedName = abandonedHostedName, provisionIdentity = abandonedProvisionIdentity },
                cancellationToken);

            await unitOfWork.SaveChangesAsync(cancellationToken);
            await unitOfWork.CommitTransactionAsync(cancellationToken);
            return Result.Success();
        }
        finally
        {
            await unitOfWork.RollbackTransactionAsync(CancellationToken.None);
        }
    }
}

public sealed record RecoverHostedRepositoryResult(string Outcome, Guid? JobId);

public sealed record RecoverHostedRepositoryCommand(
    Guid ProjectId,
    Guid ActorId,
    string CorrelationId) : IRequest<Result<RecoverHostedRepositoryResult>>;

public sealed class RecoverHostedRepositoryCommandHandler(
    IProjectRepository projects,
    IOrganizationRepository organizations,
    IGitRepositoryRepository repositories,
    IJobRepository jobs,
    IAuthorizationService authorization,
    IHostedGitService provider,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IActivityWriter activity,
    IClock clock)
    : IRequestHandler<RecoverHostedRepositoryCommand, Result<RecoverHostedRepositoryResult>>
{
    private static readonly TimeSpan ActiveProvisionLeaseWindow = TimeSpan.FromMinutes(3);

    public async Task<Result<RecoverHostedRepositoryResult>> Handle(
        RecoverHostedRepositoryCommand request,
        CancellationToken cancellationToken)
    {
        if (!provider.IsConfigured)
            return ApplicationError.Conflict("FORGEJO_NOT_CONFIGURED", "Hosted Git is not configured.");

        var preview = await repositories.GetByProjectIdAsync(request.ProjectId, cancellationToken);
        HostedRepositoryProvisionResult? foundOnProvider = null;
        if (preview is { Mode: RepositoryMode.InternalHosted, HostedRepositoryId: null } &&
            preview.GitRepositoryStatus is GitRepositoryStatus.ProvisioningFailed or GitRepositoryStatus.RecoveryRequired &&
            !string.IsNullOrWhiteSpace(preview.ProvisionIdentity))
        {
            try
            {
                foundOnProvider = await provider.FindOwnedRepositoryAsync(preview.ProvisionIdentity, cancellationToken);
            }
            catch (HostedGitException)
            {
                return ApplicationError.ServiceUnavailable("HOSTED_GIT_UNAVAILABLE", "Hosted Git provider is still unreachable.");
            }
        }

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var project = await projects.GetByIdAsync(request.ProjectId, cancellationToken);
            if (project is not null)
            {
                await unitOfWork.AcquireResourceLockAsync("organization-membership", project.OrganizationId, cancellationToken);
                await unitOfWork.AcquireResourceLockAsync("organization-project-catalog", project.OrganizationId, cancellationToken);
                await unitOfWork.AcquireResourceLockAsync("project-membership", request.ProjectId, cancellationToken);
            }
            unitOfWork.ClearTrackedChanges();

            if (!await authorization.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.RepositoryRead, cancellationToken))
                return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Repository was not found.");
            if (!await authorization.HasPermissionAsync(request.ActorId, request.ProjectId, Permissions.RepositoryManage, cancellationToken))
                return ApplicationError.Forbidden("REPOSITORY_PERMISSION_DENIED", "You cannot manage this repository.");

            project = await projects.GetByIdAsync(request.ProjectId, cancellationToken);
            var organization = await organizations.GetByIdAsync(project!.OrganizationId, cancellationToken);
            if (project.Status != ProjectStatus.Active || organization?.Status != OrganizationStatus.Active)
                return ApplicationError.Conflict("PROJECT_NOT_ACTIVE", "An active project and organization are required.");

            var repository = await repositories.GetByProjectIdAsync(request.ProjectId, cancellationToken);
            if (repository is null)
                return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "No repository is configured for this project.");

            if (repository.Mode != RepositoryMode.InternalHosted ||
                repository.HostedRepositoryId is not null ||
                repository.GitRepositoryStatus is not (GitRepositoryStatus.ProvisioningFailed or GitRepositoryStatus.RecoveryRequired))
            {
                return ApplicationError.Conflict("REPOSITORY_RECOVERY_NOT_APPLICABLE", "Repository does not require recovery.");
            }

            var now = clock.UtcNow;
            if (await jobs.HasActiveHostedProvisionJobAsync(repository.Id, now.Subtract(ActiveProvisionLeaseWindow), cancellationToken))
                return ApplicationError.Conflict("REPOSITORY_PROVISIONING_IN_PROGRESS", "A repository provisioning attempt is still in progress.");

            if (foundOnProvider is null)
            {
                if (repository.GitRepositoryStatus == GitRepositoryStatus.RecoveryRequired)
                {
                    repository.FailProvisioning(repository.LastErrorCode ?? "REPOSITORY_PROVISION_FAILED", now);
                    await unitOfWork.SaveChangesAsync(cancellationToken);
                    await unitOfWork.CommitTransactionAsync(cancellationToken);
                }
                return new RecoverHostedRepositoryResult("ConfirmedNotCreated", null);
            }

            repository.PrepareHostedRecovery(now);
            await jobs.CancelHostedProvisionJobsAsync(repository.Id, now, cancellationToken);
            var job = Job.Create(
                request.ProjectId,
                repository.Id,
                JobType.ProvisionHostedRepository,
                WorkerQueueNames.HostedRepositoryProvision,
                0,
                null,
                $"hosted:{repository.Id:N}:g{repository.ProvisionGeneration}",
                3,
                request.ActorId,
                request.CorrelationId,
                now,
                now);
            await jobs.AddAsync(job, cancellationToken);
            await outbox.EnqueueAsync(
                WorkerQueueNames.HostedRepositoryProvision,
                new HostedRepositoryProvisionJobMessage
                {
                    JobId = job.Id,
                    ProjectId = request.ProjectId,
                    RepositoryId = repository.Id,
                    OrganizationId = project.OrganizationId,
                    ProvisionGeneration = repository.ProvisionGeneration,
                    CorrelationId = request.CorrelationId,
                    InputHash = job.IdempotencyKey,
                    CreatedAt = now
                },
                cancellationToken);
            await activity.WriteAsync(
                request.ProjectId,
                request.ActorId,
                "repository.hosted.recovery_started",
                "repository",
                repository.Id.ToString(),
                ActivityStatus.Succeeded,
                request.CorrelationId,
                null,
                cancellationToken);

            await unitOfWork.SaveChangesAsync(cancellationToken);
            await unitOfWork.CommitTransactionAsync(cancellationToken);
            return new RecoverHostedRepositoryResult("Recovering", job.Id);
        }
        finally
        {
            await unitOfWork.RollbackTransactionAsync(CancellationToken.None);
        }
    }
}
