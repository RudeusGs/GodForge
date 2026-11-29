using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Features.AssetVault;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Entities.Storage;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Configuration;
using GodForge.Infrastructure.HostedGit;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GodForge.Infrastructure.HostedGit;

/// <summary>
/// Orchestrates the repository protected-asset policy and the installation of the
/// server-side Git guard.
///
/// The service is deliberately conservative: it only ever reports that server-side
/// enforcement is active when the guard file was actually written to the Git server's
/// repository directory and read back successfully. When enforcement cannot be
/// installed, the policy is stored but flagged as unenforced so the UI can tell the
/// truth instead of advertising a protection guarantee that does not exist.
/// </summary>
public sealed class ProtectedAssetPolicyService(
    IRepositoryAssetPolicyStore policies,
    IGitRepositoryRepository repositories,
    IHostedGitService hostedGit,
    ProtectedAssetGuardInstaller guardInstaller,
    IOptions<ProtectedAssetGuardSettings> guardSettings,
    IAuditWriter audit,
    IActivityWriter activity,
    IClock clock,
    ILogger<ProtectedAssetPolicyService> logger) : IProtectedAssetPolicyService
{
    public const string ManifestPath = ".godforge/assets.json";

    public async Task<RepositoryAssetPolicyDto?> GetAsync(Guid projectId, CancellationToken ct = default)
    {
        var policy = await policies.GetByProjectAsync(projectId, ct);
        return policy is null ? null : ToDto(policy);
    }

    public async Task<(RepositoryAssetPolicyDto? Policy, Result Result)> ConfigureAsync(
        Guid projectId,
        Guid actorId,
        bool enabled,
        string defaultVisibility,
        IReadOnlyList<string> protectedPatterns,
        IReadOnlyList<string> protectedExtensions,
        IReadOnlyList<string> excludedPatterns,
        string correlationId,
        CancellationToken ct = default)
    {
        var repository = await repositories.GetByProjectIdAsync(projectId, ct);
        if (repository is null || repository.Mode != RepositoryMode.InternalHosted ||
            repository.HostedRepositoryId is null || repository.GitRepositoryStatus == GitRepositoryStatus.Disabled)
            return (null, ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Managed repository was not found."));

        string normalizedVisibility;
        try { normalizedVisibility = VaultAsset.NormalizeVisibility(defaultVisibility); }
        catch (ArgumentException ex) { return (null, ApplicationError.Validation("VALIDATION_ERROR", ex.Message)); }

        var patterns = ProtectedPathMatcher.NormalizePatterns(string.Join("\n", protectedPatterns));
        var extensions = ProtectedPathMatcher.NormalizeExtensions(string.Join("\n", protectedExtensions));
        var excluded = ProtectedPathMatcher.NormalizePatterns(string.Join("\n", excludedPatterns));

        // Enabling protection without any protected path or extension would silently
        // promise a guarantee that the guard cannot enforce.
        if (enabled && patterns.Count == 0 && extensions.Count == 0)
            return (null, ApplicationError.Validation(
                "ASSET_POLICY_EMPTY",
                "Select at least one protected path pattern or file extension."));

        // Enabling protection REQUIRES verifiable server-side enforcement. If the guard
        // cannot be installed and verified, the request is rejected outright rather
        // than storing a policy that advertises protection the platform cannot
        // deliver. Client-side tooling (CLI, .gitignore) is a usability aid and never
        // the enforcement point.
        if (enabled && guardSettings.Value.RequireVerifiedEnforcement && !guardSettings.Value.IsConfigured)
            return (null, ApplicationError.Conflict(
                "PROTECTED_ASSET_GUARD_UNAVAILABLE",
                "Server-side protected-asset enforcement is not configured on this deployment. " +
                "Protection cannot be enabled until the guard can be installed and verified."));

        var now = clock.UtcNow;
        var existing = await policies.GetByProjectAsync(projectId, ct);
        var policy = existing ?? RepositoryAssetPolicy.Create(
            projectId, repository.Id, enabled, normalizedVisibility,
            string.Join("\n", patterns), string.Join("\n", extensions), string.Join("\n", excluded),
            enabled, now);

        if (existing is not null)
        {
            policy.Update(
                enabled, normalizedVisibility,
                string.Join("\n", patterns), string.Join("\n", extensions), string.Join("\n", excluded),
                enabled, now);
        }
        else
        {
            await policies.AddAsync(policy, ct);
        }

        await policies.SaveChangesAsync(ct);

        // Attempt to install (or remove) the server-side guard immediately so the
        // reported state reflects reality rather than intent.
        await ApplyGuardAsync(repository, policy, ct);

        await policies.SaveChangesAsync(ct);

        await audit.WriteAuditAsync(actorId, projectId, "repository.asset_policy.updated", "repository", repository.Id,
            "succeeded", new { enabled, defaultVisibility = normalizedVisibility, patternCount = patterns.Count, extensionCount = extensions.Count }, ct);
        await activity.WriteAsync(projectId, actorId, "repository.asset_policy.updated", "repository",
            repository.Id.ToString(), ActivityStatus.Succeeded, correlationId, null, ct);

        return (ToDto(policy), Result.Success());
    }

    public async Task<Result> ApplyServerEnforcementAsync(Guid projectId, Guid actorId, CancellationToken ct = default)
    {
        var repository = await repositories.GetByProjectIdAsync(projectId, ct);
        if (repository is null || repository.Mode != RepositoryMode.InternalHosted ||
            repository.HostedRepositoryId is null || repository.GitRepositoryStatus == GitRepositoryStatus.Disabled)
            return ApplicationError.NotFound("REPOSITORY_NOT_CONNECTED", "Managed repository was not found.");

        var policy = await policies.GetByProjectAsync(projectId, ct);
        if (policy is null)
            return ApplicationError.NotFound("ASSET_POLICY_NOT_CONFIGURED", "Protected asset management is not configured for this repository.");

        await ApplyGuardAsync(repository, policy, ct);
        await policies.SaveChangesAsync(ct);

        if (policy.ServerEnforcementEnabled && policy.EnforcementErrorCode is not null)
            return ApplicationError.Conflict(
                "PROTECTED_ASSET_GUARD_UNAVAILABLE",
                "The server-side protected-asset guard could not be installed or verified. Direct Git pushes are not protected yet.");

        return Result.Success();
    }

    private async Task ApplyGuardAsync(GitRepository repository, RepositoryAssetPolicy policy, CancellationToken ct)
    {
        var now = clock.UtcNow;
        policy.RequestEnforcementVerification(now);

        if (!policy.Enabled || !policy.ServerEnforcementEnabled)
        {
            if (repository.HostedRepositoryId is not null)
            {
                try
                {
                    var (owner, name) = await hostedGit.ResolveIdentityAsync(repository.HostedRepositoryId, ct);
                    if (!string.IsNullOrWhiteSpace(owner) && !string.IsNullOrWhiteSpace(name))
                        guardInstaller.TryRemove(owner, name, out _);
                }
                catch (HostedGitException exception)
                {
                    logger.LogWarning(exception, "Unable to resolve the hosted repository identity while removing the protected-asset guard.");
                }
                catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException)
                {
                    logger.LogWarning(exception, "Unable to resolve the hosted repository identity while removing the protected-asset guard.");
                }
            }

            policy.CompleteEnforcementVerification(now);
            return;
        }

        if (repository.HostedRepositoryId is null)
        {
            policy.FailEnforcementVerification("PROTECTED_ASSET_GUARD_REPOSITORY_NOT_FOUND", now);
            return;
        }

        string ownerName;
        string repositoryName;
        try
        {
            (ownerName, repositoryName) = await hostedGit.ResolveIdentityAsync(repository.HostedRepositoryId, ct);
        }
        catch (HostedGitException exception)
        {
            logger.LogWarning(exception, "Unable to resolve the hosted repository identity for the protected-asset guard.");
            policy.FailEnforcementVerification("PROTECTED_ASSET_GUARD_REPOSITORY_NOT_FOUND", now);
            return;
        }

        if (string.IsNullOrWhiteSpace(ownerName) || string.IsNullOrWhiteSpace(repositoryName))
        {
            policy.FailEnforcementVerification("PROTECTED_ASSET_GUARD_REPOSITORY_NOT_FOUND", now);
            return;
        }

        var patterns = ProtectedPathMatcher.NormalizePatterns(policy.ProtectedPatterns);
        var extensions = ProtectedPathMatcher.NormalizeExtensions(policy.ProtectedExtensions);
        var excluded = ProtectedPathMatcher.NormalizePatterns(policy.ExcludedPatterns);

        var installed = guardInstaller.TryInstall(
            repository.HostedRepositoryId, ownerName, repositoryName, patterns, extensions, excluded, ManifestPath,
            out var errorCode, ct);

        if (installed)
        {
            policy.CompleteEnforcementVerification(now);
            logger.LogInformation(
                "Verified the server-side protected-asset guard for repository {Owner}/{Repository}.",
                ownerName, repositoryName);
        }
        else
        {
            policy.FailEnforcementVerification(errorCode, now);
            logger.LogError(
                "The server-side protected-asset guard could not be installed for {Owner}/{Repository}: {ErrorCode}.",
                ownerName, repositoryName, errorCode);
        }
    }

    private static RepositoryAssetPolicyDto ToDto(RepositoryAssetPolicy policy) => new(
        policy.Id,
        policy.ProjectId,
        policy.RepositoryId,
        policy.Enabled,
        policy.DefaultVisibility,
        ProtectedPathMatcher.NormalizePatterns(policy.ProtectedPatterns),
        ProtectedPathMatcher.NormalizeExtensions(policy.ProtectedExtensions),
        ProtectedPathMatcher.NormalizePatterns(policy.ExcludedPatterns),
        policy.ServerEnforcementEnabled,
        policy.EnforcementConfirmedGeneration >= policy.EnforcementGeneration && policy.EnforcementErrorCode is null,
        policy.EnforcementErrorCode,
        policy.EnforcementVerifiedAt,
        policy.CreatedAt,
        policy.UpdatedAt);
}
