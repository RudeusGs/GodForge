using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Security;
using GodForge.Application.Common.Text;
using GodForge.Application.Features.Repositories.DTOs;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using MediatR;

namespace GodForge.Application.Features.Repositories.Commands.LinkRepository;

public sealed class LinkRepositoryCommandHandler : IRequestHandler<LinkRepositoryCommand, Result<RepositoryDto>>
{
    private static readonly TimeSpan ActiveProvisionLeaseWindow = TimeSpan.FromMinutes(3);

    private readonly IGitRepositoryRepository _repositories;
    private readonly IAuthorizationService _authorization;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IActivityWriter _activityWriter;
    private readonly IClock _clock;
    private readonly IJobRepository? _jobs;
    private readonly IHostedGitService? _hostedProvider;
    private readonly IWorkspaceRealtimePublisher? _realtime;

    public LinkRepositoryCommandHandler(
        IGitRepositoryRepository repositories,
        IAuthorizationService authorization,
        IUnitOfWork unitOfWork,
        IActivityWriter activityWriter,
        IClock clock,
        IJobRepository? jobs = null,
        IHostedGitService? hostedProvider = null,
        IWorkspaceRealtimePublisher? realtime = null)
    {
        _repositories = repositories;
        _authorization = authorization;
        _unitOfWork = unitOfWork;
        _activityWriter = activityWriter;
        _clock = clock;
        _jobs = jobs;
        _hostedProvider = hostedProvider;
        _realtime = realtime;
    }

    public async Task<Result<RepositoryDto>> Handle(
        LinkRepositoryCommand request,
        CancellationToken cancellationToken)
    {
        if (!await _authorization.HasPermissionAsync(
                request.ActorId,
                request.ProjectId,
                Permissions.RepositoryManage,
                cancellationToken))
        {
            return ApplicationError.Forbidden("SECURITY_FORBIDDEN", "You do not have permission to configure this repository.");
        }

        if (!EnumText.TryParseDefined<GitProvider>(request.Provider, out var provider) || provider == GitProvider.Forgejo)
        {
            return ApplicationError.Validation("REPOSITORY_PROVIDER_INVALID", "Use GitHub, GitLab, Bitbucket, or Generic for an external linked repository.");
        }

        var now = _clock.UtcNow;
        var existing = await _repositories.GetByProjectIdAsync(request.ProjectId, cancellationToken);
        if (existing is not null)
        {
            var canReplaceFailedHosted = existing.Mode == RepositoryMode.InternalHosted &&
                existing.HostedRepositoryId is null &&
                existing.GitRepositoryStatus is GitRepositoryStatus.ProvisioningFailed or GitRepositoryStatus.RecoveryRequired;

            if (!canReplaceFailedHosted)
            {
                return ApplicationError.Conflict("REPOSITORY_ALREADY_CONNECTED", "A repository is already connected to this project.");
            }

            if (_jobs is not null && await _jobs.HasActiveHostedProvisionJobAsync(existing.Id, now.Subtract(ActiveProvisionLeaseWindow), cancellationToken))
            {
                return ApplicationError.Conflict("REPOSITORY_PROVISIONING_IN_PROGRESS", "A repository provisioning attempt is still active.");
            }

            if (_hostedProvider is { IsConfigured: true } && !string.IsNullOrWhiteSpace(existing.ProvisionIdentity))
            {
                try
                {
                    if (await _hostedProvider.FindOwnedRepositoryAsync(existing.ProvisionIdentity, cancellationToken) is not null)
                    {
                        existing.MarkRecoveryRequired("REPOSITORY_RECOVERY_REQUIRED", now);
                        await _unitOfWork.SaveChangesAsync(cancellationToken);
                        return ApplicationError.Conflict("REPOSITORY_RECOVERY_REQUIRED", "The hosted repository already exists on the provider and must be recovered instead of replaced.");
                    }
                }
                catch (HostedGitException)
                {
                    // Provider unreachable during outage: allow switching away from the failed unprovisioned setup.
                }
            }

            existing.AbandonFailedHostedSetup(now);
            if (_jobs is not null)
                await _jobs.CancelHostedProvisionJobsAsync(existing.Id, now, cancellationToken);

            // Flush soft-delete before inserting replacement so partial unique index (deleted_at IS NULL) succeeds cleanly.
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var repository = GitRepository.CreateLinked(
            request.ProjectId,
            request.RemoteUrl,
            provider,
            request.DefaultBranch,
            request.ExternalRepositoryId,
            request.AutoAnalyzeEnabled,
            now);

        await _repositories.AddAsync(repository, cancellationToken);
        await _activityWriter.WriteAsync(
            request.ProjectId,
            request.ActorId,
            "repository.linked",
            "repository",
            repository.Id.ToString(),
            ActivityStatus.Succeeded,
            request.CorrelationId,
            null,
            cancellationToken);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintConflictException exception)
            when (exception.Constraint == UniqueConstraintKind.RepositoryProject)
        {
            _unitOfWork.ClearTrackedChanges();
            return ApplicationError.Conflict(
                "REPOSITORY_ALREADY_CONNECTED",
                "A repository is already connected to this project.");
        }

        if (_realtime is not null)
        {
            await _realtime.PublishAsync(
                new WorkspaceRealtimeEvent("repository.updated", request.ProjectId, null, null, repository.GitRepositoryStatus.ToString()),
                cancellationToken);
        }

        return RepositoryDto.From(repository);
    }
}
