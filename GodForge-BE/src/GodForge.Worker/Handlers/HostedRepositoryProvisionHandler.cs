using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Domain.Enums;

namespace GodForge.Worker.Handlers;

public sealed class HostedRepositoryProvisionHandler(M2JobExecution execution, IGitRepositoryRepository repositories,
    IProjectRepository projects, IOrganizationRepository organizations, IAuthorizationService authorization,
    IHostedGitService provider, IClock clock)
{
    private sealed record Input(HostedRepositoryProvisionRequest Request, HostedRepositoryProvisionResult? Existing, long ExpectedGeneration);
    private sealed record Output(HostedRepositoryProvisionResult Repository, long HookId);

    public Task<JobExecutionResult> HandleAsync(HostedRepositoryProvisionJobMessage message, CancellationToken cancellationToken)
        => execution.RunAsync<Input, Output>(message, JobType.ProvisionHostedRepository, WorkerQueueNames.HostedRepositoryProvision,
            async (job, token) =>
            {
                var repository = await repositories.GetByIdAsync(message.RepositoryId!.Value, token);
                if (repository is null || repository.ProjectId != message.ProjectId || repository.DeletedAt is not null)
                    throw new HostedGitException("REPOSITORY_PROVISION_OBSOLETE");
                var expectedGeneration = message.ProvisionGeneration > 0 ? message.ProvisionGeneration : 1;
                if (repository.ProvisionGeneration != expectedGeneration)
                    throw new HostedGitException("REPOSITORY_PROVISION_OBSOLETE");
                if (!await EligibleAsync(job.EffectiveActorId, message, token))
                    throw new HostedGitException("REPOSITORY_PERMISSION_DENIED");

                HostedRepositoryProvisionResult? existing = repository.HostedRepositoryId is null ? null :
                    new(repository.HostedRepositoryId, repository.CloneUrlSanitized, repository.CloneUrlSanitized[..^4], repository.DefaultBranch);
                if (existing is null) repository.BeginProvisioning(clock.UtcNow);
                return new(new("", $"{repository.HostedName}-{repository.Id:N}", true, repository.DefaultBranch, repository.ProvisionIdentity), existing, expectedGeneration);
            },
            async (input, token) =>
            {
                HostedRepositoryProvisionResult result;
                if (input.Existing is not null)
                {
                    result = input.Existing;
                }
                else
                {
                    // Check for an already-created repository carrying our exact ProvisionIdentity before creating,
                    // preventing orphaned duplicates after uncertain timeouts or recovery retries.
                    var recovered = !string.IsNullOrWhiteSpace(input.Request.ProvisionIdentity)
                        ? await provider.FindOwnedRepositoryAsync(input.Request.ProvisionIdentity, token)
                        : null;
                    result = recovered ?? await provider.ProvisionAsync(input.Request, token);
                }
                return new(result, await provider.EnsureWebhookAsync(result.ProviderRepositoryId, null, token));
            },
            async (job, input, output, token) =>
            {
                var result = output.Repository;
                var repository = await repositories.GetByIdAsync(message.RepositoryId!.Value, token);
                // Fence obsolete worker completions after abandonment or reconfiguration.
                if (repository is null || repository.DeletedAt is not null || repository.ProvisionGeneration != input.ExpectedGeneration)
                    return;

                // Persist a recovered provider identity even if the project was archived during I/O.
                // It remains mapped and can be revoked/recovered rather than becoming orphaned.
                if (repository.HostedRepositoryId is null)
                    repository.CompleteProvisioning(result.ProviderRepositoryId, result.CloneUrl, clock.UtcNow);
                else if (repository.HostedRepositoryId != result.ProviderRepositoryId)
                    throw new HostedGitException("FORGEJO_IDENTITY_CONFLICT");

                if (!await EligibleAsync(job.EffectiveActorId, message, token))
                {
                    repository.UpdateGitRepositoryStatus(GitRepositoryStatus.Disabled, clock.UtcNow);
                    await execution.QueueReconciliationAsync(repository.Id, message.ProjectId, message.OrganizationId, message.CorrelationId, token);
                    throw new HostedGitException("REPOSITORY_PERMISSION_DENIED");
                }
                repository.UpdateGitRepositoryStatus(GitRepositoryStatus.Ready, clock.UtcNow);
                repository.ConfirmWebhook(output.HookId, clock.UtcNow);
            },
            async (code, token) =>
            {
                var repository = await repositories.GetByIdAsync(message.RepositoryId!.Value, token);
                var expectedGeneration = message.ProvisionGeneration > 0 ? message.ProvisionGeneration : 1;
                if (repository is { HostedRepositoryId: null, DeletedAt: null } &&
                    repository.ProvisionGeneration == expectedGeneration &&
                    code != "REPOSITORY_PROVISION_OBSOLETE")
                {
                    repository.FailProvisioning(code, clock.UtcNow);
                }
            }, cancellationToken);

    private async Task<bool> EligibleAsync(Guid? actor, HostedRepositoryProvisionJobMessage message, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(message.ProjectId, token);
        var organization = await organizations.GetByIdAsync(message.OrganizationId, token);
        return project?.OrganizationId == message.OrganizationId && project.Status == ProjectStatus.Active &&
            organization?.Status == OrganizationStatus.Active && actor is not null &&
            await authorization.HasPermissionAsync(actor.Value, message.ProjectId, Permissions.RepositoryManage, token);
    }
}
