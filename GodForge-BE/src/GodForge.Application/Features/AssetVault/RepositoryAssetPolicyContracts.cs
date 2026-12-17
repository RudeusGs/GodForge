using GodForge.Domain.Entities.Storage;

namespace GodForge.Application.Features.AssetVault;

/// <summary>
/// Effective protected-asset configuration for a managed repository.
/// </summary>
public sealed record RepositoryAssetPolicyDto(
    Guid Id,
    Guid ProjectId,
    Guid RepositoryId,
    bool Enabled,
    string DefaultVisibility,
    IReadOnlyList<string> ProtectedPatterns,
    IReadOnlyList<string> ProtectedExtensions,
    IReadOnlyList<string> ExcludedPatterns,
    bool ServerEnforcementEnabled,
    bool ServerEnforcementVerified,
    string? EnforcementErrorCode,
    DateTimeOffset? EnforcementVerifiedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    /// <summary>
    /// Whether the repository currently claims a server-side protected-asset gate.
    /// This is only true when the guard was actually installed and verified.
    /// </summary>
    public bool ClaimsServerSideEnforcement => ServerEnforcementEnabled && ServerEnforcementVerified;
}

public interface IRepositoryAssetPolicyStore
{
    Task<RepositoryAssetPolicy?> GetByRepositoryAsync(Guid repositoryId, CancellationToken ct = default);
    Task<RepositoryAssetPolicy?> GetByProjectAsync(Guid projectId, CancellationToken ct = default);
    Task AddAsync(RepositoryAssetPolicy policy, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}
