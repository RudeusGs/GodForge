using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Messages;
using GodForge.Domain.Enums;

namespace GodForge.Worker.Handlers;

public sealed class ForgejoIdentityProvisionHandler(
    IUserRepository users,
    IHostedRepositoryAccessStore accessStore,
    IForgejoIdentityProvisioner provisioner,
    IOutboxWriter outbox,
    IUnitOfWork unitOfWork,
    IClock clock,
    ILogger<ForgejoIdentityProvisionHandler> logger,
    IWorkspaceRealtimePublisher? realtime = null)
{
    private const int MaxAttempts = 8;

    public async Task<JobExecutionResult> HandleAsync(
        ForgejoIdentityProvisionJobMessage message,
        CancellationToken cancellationToken)
    {
        if (message.SchemaVersion != "1.0" || message.UserId == Guid.Empty || string.IsNullOrWhiteSpace(message.ProvisionMarker))
            return JobExecutionResult.DeadLetter();

        if (!provisioner.IsConfigured)
            return JobExecutionResult.Completed();

        string displayName;
        string provisionMarker;
        int currentAttempt;

        await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await unitOfWork.AcquireResourceLockAsync("forgejo-identity", message.UserId, cancellationToken);
            unitOfWork.ClearTrackedChanges();

            var user = await users.GetByIdAsync(message.UserId, cancellationToken);
            var identity = await accessStore.GetIdentityAsync(message.UserId, cancellationToken);
            var now = clock.UtcNow;

            if (identity is null)
                return JobExecutionResult.Completed();

            if (identity.IsReady)
                return JobExecutionResult.Completed();

            if (user is null || user.Status != UserStatus.Active)
            {
                if (user is null || user.Status == UserStatus.Deleted)
                    identity.MarkRevoked(now);
                else
                    identity.MarkSuspended(now);

                await unitOfWork.SaveChangesAsync(cancellationToken);
                await unitOfWork.CommitTransactionAsync(cancellationToken);
                return JobExecutionResult.Completed();
            }

            if (identity.AttemptCount >= MaxAttempts)
            {
                identity.MarkFailed("FORGEJO_IDENTITY_RETRY_EXHAUSTED", now);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                await unitOfWork.CommitTransactionAsync(cancellationToken);
                return JobExecutionResult.DeadLetter();
            }

            identity.MarkProvisioning(now);
            displayName = string.IsNullOrWhiteSpace(user.DisplayName) ? message.DisplayName : user.DisplayName;
            provisionMarker = identity.ProvisionMarker ?? message.ProvisionMarker;
            currentAttempt = identity.AttemptCount;

            await unitOfWork.SaveChangesAsync(cancellationToken);
            await unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        finally
        {
            await unitOfWork.RollbackTransactionAsync(CancellationToken.None);
        }

        // Perform Forgejo provider provisioning strictly outside any open database transaction.
        ForgejoUserDto? provisioned = null;
        HostedGitException? failure = null;
        using var execCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        execCts.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            provisioned = await provisioner.EnsureUserAsync(
                new ForgejoIdentityProvisionRequest(message.UserId, displayName, provisionMarker),
                execCts.Token);
        }
        catch (HostedGitException ex)
        {
            failure = ex;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            failure = new HostedGitException("FORGEJO_UNAVAILABLE", true);
        }
        catch (TimeoutException)
        {
            failure = new HostedGitException("FORGEJO_UNAVAILABLE", true);
        }

        using var completionCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var finalToken = completionCts.Token;
        await unitOfWork.BeginTransactionAsync(finalToken);
        try
        {
            await unitOfWork.AcquireResourceLockAsync("forgejo-identity", message.UserId, finalToken);
            unitOfWork.ClearTrackedChanges();

            var now = clock.UtcNow;
            var user = await users.GetByIdAsync(message.UserId, finalToken);
            var identity = await accessStore.GetIdentityAsync(message.UserId, finalToken);
            if (identity is null || identity.IsReady)
                return JobExecutionResult.Completed();

            if (failure is null && provisioned is not null)
            {
                if (user is null || user.Status != UserStatus.Active)
                {
                    if (user is null || user.Status == UserStatus.Deleted)
                        identity.MarkRevoked(now);
                    else
                        identity.MarkSuspended(now);
                    await unitOfWork.SaveChangesAsync(finalToken);
                    await unitOfWork.CommitTransactionAsync(finalToken);
                    try { await provisioner.SetUserActiveAsync(provisioned.Login, provisioned.Id, false, finalToken); } catch { /* best-effort deactivation */ }
                    return JobExecutionResult.Completed();
                }

                // Marking Ready triggers HostedReconciliationIntents.StageChangesAsync in SaveChangesAsync,
                // automatically reconciling collaborator access on any hosted repositories this user belongs to.
                identity.MarkReady(provisioned.Id, provisioned.Login, now);
                await unitOfWork.SaveChangesAsync(finalToken);
                await unitOfWork.CommitTransactionAsync(finalToken);
                logger.LogInformation("Automatic Forgejo identity provisioned for user {UserId} ({Source})", message.UserId, identity.Source);
                if (realtime is not null)
                    await realtime.PublishAsync(new WorkspaceRealtimeEvent("git-identity.updated", null, message.UserId, null, "Ready"), CancellationToken.None);
                return JobExecutionResult.Completed();
            }

            var code = failure?.Code ?? "FORGEJO_UNAVAILABLE";
            var retryable = failure?.Retryable ?? true;
            if (code == "FORGEJO_IDENTITY_CONFLICT")
            {
                identity.MarkConflict(code, now);
                await unitOfWork.SaveChangesAsync(finalToken);
                await unitOfWork.CommitTransactionAsync(finalToken);
                logger.LogWarning("Automatic Forgejo identity conflict for user {UserId}: {ErrorCode}", message.UserId, code);
                if (realtime is not null)
                    await realtime.PublishAsync(new WorkspaceRealtimeEvent("git-identity.updated", null, message.UserId, null, "Conflict", ErrorCode: code), CancellationToken.None);
                return JobExecutionResult.DeadLetter();
            }

            identity.MarkFailed(code, now);
            if (retryable && currentAttempt < MaxAttempts)
            {
                var delaySeconds = Math.Min(300, 5 * Math.Pow(2, Math.Min(currentAttempt, 6))) + Random.Shared.Next(0, 4);
                var nextAvailable = now.AddSeconds(delaySeconds);
                await outbox.EnqueueScheduledAsync(
                    WorkerQueueNames.ForgejoIdentityProvision,
                    message with { MessageId = Guid.NewGuid(), AttemptCount = message.AttemptCount + 1 },
                    nextAvailable,
                    finalToken);
                await unitOfWork.SaveChangesAsync(finalToken);
                await unitOfWork.CommitTransactionAsync(finalToken);
                logger.LogWarning("Automatic Forgejo identity provisioning retry scheduled for user {UserId} (attempt {Attempt}, code {ErrorCode})",
                    message.UserId, currentAttempt, code);
                return JobExecutionResult.Completed();
            }

            await unitOfWork.SaveChangesAsync(finalToken);
            await unitOfWork.CommitTransactionAsync(finalToken);
            logger.LogWarning("Automatic Forgejo identity provisioning failed permanently for user {UserId}: {ErrorCode}", message.UserId, code);
            return JobExecutionResult.DeadLetter();
        }
        finally
        {
            await unitOfWork.RollbackTransactionAsync(CancellationToken.None);
        }
    }
}
