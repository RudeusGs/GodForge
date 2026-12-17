using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Repo;

public sealed class GitRepository : BaseAuditableEntity, ISoftDeletable
{
    public Guid ProjectId { get; private set; }
    public RepositoryMode Mode { get; private set; }
    public GitProvider Provider { get; private set; }
    public string RemoteUrl { get; private set; } = default!;
    public string CloneUrlSanitized { get; private set; } = default!;
    public string DefaultBranch { get; private set; } = default!;
    public string? ExternalRepositoryId { get; private set; }
    public string? HostedRepositoryId { get; private set; }
    public string? HostedName { get; private set; }
    public string? ProvisionIdentity { get; private set; }
    public DateTimeOffset? AccessRequestedAt { get; private set; }
    public DateTimeOffset? AccessReconciledAt { get; private set; }
    public string? AccessErrorCode { get; private set; }
    public long AccessGeneration { get; private set; }
    public long AccessConfirmedGeneration { get; private set; }
    public long? WebhookId { get; private set; }
    public DateTimeOffset? WebhookConfirmedAt { get; private set; }
    public long SyncGeneration { get; private set; }
    public long ProvisionGeneration { get; private set; } = 1;
    public void BeginMetadataSync() { SyncGeneration = checked(SyncGeneration + 1); }
    public string? WorkspaceKey { get; private set; }
    public GitRepositoryStatus GitRepositoryStatus { get; private set; }
    public bool AutoAnalyzeEnabled { get; private set; }
    public DateTimeOffset? LastSyncedAt { get; private set; }
    public long? RepoSizeBytes { get; private set; }
    public string? CurrentCommitHash { get; private set; }
    public string? LastErrorCode { get; private set; }
    public string HistoryBackfillStatus { get; private set; } = "pending";
    public DateTimeOffset? HistoryLastBackfilledAt { get; private set; }
    public string? HistoryCheckpointBranch { get; private set; }
    public int HistoryCheckpointPage { get; private set; }
    public int HistoryIngestedCommitCount { get; private set; }
    public bool HistoryIsComplete { get; private set; }
    public DateTimeOffset? DeletedAt { get; private set; }

    private GitRepository() { }

    public void RequestAccessReconciliation(DateTimeOffset now) { AccessGeneration = checked(AccessGeneration + 1); AccessRequestedAt = now; AccessErrorCode = null; }
    public void CompleteAccessReconciliation(DateTimeOffset now) { AccessConfirmedGeneration = AccessGeneration; AccessReconciledAt = now; AccessErrorCode = null; }
    public void FailAccessReconciliation(string code) { AccessErrorCode = code; }
    public void ConfirmWebhook(long id, DateTimeOffset now) { if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id)); WebhookId = id; WebhookConfirmedAt = now; }

    public static GitRepository RequestHosted(Guid projectId, string name, string defaultBranch, bool autoAnalyzeEnabled, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultBranch);
        if (projectId == Guid.Empty) throw new ArgumentException("Project is required.", nameof(projectId));
        return new GitRepository
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            Mode = RepositoryMode.InternalHosted,
            Provider = GitProvider.Forgejo,
            RemoteUrl = string.Empty,
            CloneUrlSanitized = string.Empty,
            HostedName = name,
            ProvisionIdentity = Guid.NewGuid().ToString("N"),
            DefaultBranch = defaultBranch,
            AutoAnalyzeEnabled = autoAnalyzeEnabled,
            ProvisionGeneration = 1,
            GitRepositoryStatus = GitRepositoryStatus.ProvisioningPending,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void BeginProvisioning(DateTimeOffset now)
    {
        if (Mode != RepositoryMode.InternalHosted || HostedRepositoryId is not null || DeletedAt is not null)
            throw new InvalidOperationException("Repository cannot be provisioned.");
        GitRepositoryStatus = GitRepositoryStatus.Provisioning;
        LastErrorCode = null;
        UpdatedAt = now;
    }

    public void CompleteProvisioning(string providerId, string cloneUrl, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(cloneUrl);
        if (GitRepositoryStatus is not (GitRepositoryStatus.Provisioning or GitRepositoryStatus.RecoveryRequired))
            throw new InvalidOperationException("Repository is not provisioning.");
        HostedRepositoryId = providerId;
        RemoteUrl = cloneUrl;
        CloneUrlSanitized = SanitizeCloneUrl(cloneUrl);
        GitRepositoryStatus = GitRepositoryStatus.Ready;
        LastErrorCode = null;
        UpdatedAt = now;
    }

    public void FailProvisioning(string errorCode, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        if (Mode != RepositoryMode.InternalHosted || HostedRepositoryId is not null)
            throw new InvalidOperationException("Repository cannot fail provisioning.");
        GitRepositoryStatus = GitRepositoryStatus.ProvisioningFailed;
        LastErrorCode = errorCode;
        UpdatedAt = now;
    }

    public void MarkRecoveryRequired(string errorCode, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        if (Mode != RepositoryMode.InternalHosted || HostedRepositoryId is not null || DeletedAt is not null)
            throw new InvalidOperationException("Repository cannot enter recovery state.");
        GitRepositoryStatus = GitRepositoryStatus.RecoveryRequired;
        LastErrorCode = errorCode.Trim();
        UpdatedAt = now;
    }

    public void ReconfigureFailedHostedProvisioning(string name, string defaultBranch, bool autoAnalyzeEnabled, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultBranch);
        if (Mode != RepositoryMode.InternalHosted || HostedRepositoryId is not null || DeletedAt is not null ||
            GitRepositoryStatus is not (GitRepositoryStatus.ProvisioningFailed or GitRepositoryStatus.RecoveryRequired))
            throw new InvalidOperationException("Only a failed or recovery-required hosted setup can be reconfigured.");

        HostedName = name.Trim();
        DefaultBranch = defaultBranch.Trim();
        AutoAnalyzeEnabled = autoAnalyzeEnabled;
        ProvisionGeneration = checked(ProvisionGeneration + 1);
        GitRepositoryStatus = GitRepositoryStatus.ProvisioningPending;
        LastErrorCode = null;
        UpdatedAt = now;
    }

    public void PrepareHostedRecovery(DateTimeOffset now)
    {
        if (Mode != RepositoryMode.InternalHosted || HostedRepositoryId is not null || DeletedAt is not null ||
            GitRepositoryStatus is not (GitRepositoryStatus.ProvisioningFailed or GitRepositoryStatus.RecoveryRequired))
            throw new InvalidOperationException("Only a failed or recovery-required hosted setup can be recovered.");

        ProvisionGeneration = checked(ProvisionGeneration + 1);
        GitRepositoryStatus = GitRepositoryStatus.ProvisioningPending;
        LastErrorCode = null;
        UpdatedAt = now;
    }

    public void AbandonFailedHostedSetup(DateTimeOffset now)
    {
        if (Mode != RepositoryMode.InternalHosted || HostedRepositoryId is not null || DeletedAt is not null ||
            GitRepositoryStatus is not (GitRepositoryStatus.ProvisioningFailed or GitRepositoryStatus.RecoveryRequired))
            throw new InvalidOperationException("Only an unprovisioned failed hosted setup can be abandoned.");

        ProvisionGeneration = checked(ProvisionGeneration + 1);
        DeletedAt = now;
        GitRepositoryStatus = GitRepositoryStatus.Disabled;
        UpdatedAt = now;
    }

    public static GitRepository Create(
        Guid projectId,
        string remoteUrl,
        GitProvider provider,
        string defaultBranch,
        DateTimeOffset now)
        => CreateLinked(projectId, remoteUrl, provider, defaultBranch, null, false, now);

    public static GitRepository CreateLinked(
        Guid projectId,
        string remoteUrl,
        GitProvider provider,
        string defaultBranch,
        string? externalRepositoryId,
        bool autoAnalyzeEnabled,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remoteUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultBranch);
        EnumGuard.ThrowIfUndefined(provider, nameof(provider));

        return new GitRepository
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            Mode = RepositoryMode.ExternalLinked,
            Provider = provider,
            RemoteUrl = remoteUrl.Trim(),
            CloneUrlSanitized = SanitizeCloneUrl(remoteUrl),
            DefaultBranch = defaultBranch.Trim(),
            ExternalRepositoryId = externalRepositoryId,
            AutoAnalyzeEnabled = autoAnalyzeEnabled,
            GitRepositoryStatus = GitRepositoryStatus.Configured,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public static GitRepository CreateHosted(
        Guid projectId,
        string remoteUrl,
        string hostedRepositoryId,
        string defaultBranch,
        bool autoAnalyzeEnabled,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remoteUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostedRepositoryId);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultBranch);

        return new GitRepository
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            Mode = RepositoryMode.InternalHosted,
            Provider = GitProvider.Forgejo,
            RemoteUrl = remoteUrl.Trim(),
            CloneUrlSanitized = SanitizeCloneUrl(remoteUrl),
            HostedRepositoryId = hostedRepositoryId.Trim(),
            DefaultBranch = defaultBranch.Trim(),
            AutoAnalyzeEnabled = autoAnalyzeEnabled,
            GitRepositoryStatus = GitRepositoryStatus.Configured,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void MarkSyncStarted(string workspaceKey, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceKey);
        WorkspaceKey = workspaceKey;
        GitRepositoryStatus = GitRepositoryStatus.Cloning;
        LastErrorCode = null;
        UpdatedAt = now;
    }

    public void MarkSynchronized(string commitHash, long? repositorySizeBytes, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commitHash);
        CurrentCommitHash = commitHash.Trim();
        RepoSizeBytes = repositorySizeBytes;
        LastSyncedAt = now;
        LastErrorCode = null;
        GitRepositoryStatus = GitRepositoryStatus.Ready;
        UpdatedAt = now;
    }

    public void RecoverReadyAfterSync(DateTimeOffset now)
    {
        if (GitRepositoryStatus == GitRepositoryStatus.Error)
        {
            GitRepositoryStatus = GitRepositoryStatus.Ready;
            LastErrorCode = null;
        }
        LastSyncedAt = now;
        UpdatedAt = now;
    }

    public void RestoreFromCloning(DateTimeOffset now)
    {
        if (GitRepositoryStatus != GitRepositoryStatus.Cloning)
            return;

        GitRepositoryStatus = !string.IsNullOrWhiteSpace(CurrentCommitHash)
            ? GitRepositoryStatus.Ready
            : GitRepositoryStatus.Configured;
        UpdatedAt = now;
    }

    public void MarkError(string errorCode, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        LastErrorCode = errorCode.Trim();
        GitRepositoryStatus = GitRepositoryStatus.Error;
        UpdatedAt = now;
    }

    public void BeginHistoryBackfill(string branch, int checkpointPage, DateTimeOffset now)
    {
        HistoryBackfillStatus = "in_progress";
        HistoryCheckpointBranch = string.IsNullOrWhiteSpace(branch) ? DefaultBranch : branch.Trim();
        HistoryCheckpointPage = Math.Max(0, checkpointPage);
        UpdatedAt = now;
    }

    public void AdvanceHistoryCheckpoint(string branch, int nextPage, int ingestedDelta, DateTimeOffset now)
    {
        HistoryBackfillStatus = "in_progress";
        HistoryCheckpointBranch = string.IsNullOrWhiteSpace(branch) ? DefaultBranch : branch.Trim();
        HistoryCheckpointPage = Math.Max(1, nextPage);
        HistoryIngestedCommitCount = checked(HistoryIngestedCommitCount + Math.Max(0, ingestedDelta));
        UpdatedAt = now;
    }

    public void CompleteHistoryBackfill(int totalIngestedCount, bool isComplete, DateTimeOffset now)
    {
        HistoryIngestedCommitCount = Math.Max(0, totalIngestedCount);
        HistoryIsComplete = isComplete;
        HistoryBackfillStatus = isComplete ? "completed" : "partial";
        HistoryCheckpointBranch = null;
        HistoryCheckpointPage = 0;
        HistoryLastBackfilledAt = now;
        UpdatedAt = now;
    }

    public void MarkHistoryBackfillFailed(DateTimeOffset now)
    {
        HistoryBackfillStatus = "failed";
        UpdatedAt = now;
    }

    public void UpdateSettings(string defaultBranch, bool autoAnalyzeEnabled, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultBranch);
        DefaultBranch = defaultBranch.Trim();
        AutoAnalyzeEnabled = autoAnalyzeEnabled;
        UpdatedAt = now;
    }

    public void UpdateGitRepositoryStatus(GitRepositoryStatus newStatus, DateTimeOffset now)
    {
        EnumGuard.ThrowIfUndefined(newStatus, nameof(newStatus));
        GitRepositoryStatus = newStatus;
        UpdatedAt = now;
    }

    public void SoftDelete(DateTimeOffset now)
    {
        if (DeletedAt is not null)
        {
            return;
        }

        DeletedAt = now;
        GitRepositoryStatus = GitRepositoryStatus.Disabled;
        UpdatedAt = now;
    }

    private static string SanitizeCloneUrl(string remoteUrl)
    {
        if (!Uri.TryCreate(remoteUrl, UriKind.Absolute, out var uri))
        {
            return remoteUrl.Trim();
        }

        var builder = new UriBuilder(uri)
        {
            UserName = string.Empty,
            Password = string.Empty
        };

        return builder.Uri.ToString();
    }
}
