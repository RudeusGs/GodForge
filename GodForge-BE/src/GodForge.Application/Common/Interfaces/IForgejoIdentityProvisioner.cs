using GodForge.Application.Common.Models;

namespace GodForge.Application.Common.Interfaces;

public sealed record ForgejoIdentityProvisionRequest(
    Guid UserId,
    string DisplayName,
    string ProvisionMarker);

public sealed record GitSshKeyDto(
    long Id,
    string Title,
    string Fingerprint,
    string KeyType,
    DateTimeOffset CreatedAt);

public sealed class GitCredentialsDto(string username, string password)
{
    public string Username { get; } = username;
    public string Password { get; } = password;
    public override string ToString() => nameof(GitCredentialsDto);
}

public sealed record GitIdentityStatusDto(
    bool AutomaticProvisioningEnabled,
    string Status,
    string? Source,
    string? Username,
    string? ProviderUrl,
    string? LastErrorCode,
    DateTimeOffset? VerifiedAt,
    DateTimeOffset? UpdatedAt,
    bool CanRetryProvisioning);

/// <summary>
/// Strictly isolated Forgejo identity provisioning and user SSH key adapter.
/// Must never reuse or promote the non-admin repository hosting service token.
/// </summary>
public interface IForgejoIdentityProvisioner
{
    bool IsConfigured { get; }
    string? PublicUrl { get; }
    Task<ForgejoUserDto> EnsureUserAsync(ForgejoIdentityProvisionRequest request, CancellationToken cancellationToken = default);
    Task SetUserActiveAsync(string login, long providerUserId, bool active, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitSshKeyDto>> ListSshKeysAsync(string login, long providerUserId, CancellationToken cancellationToken = default);
    Task<GitSshKeyDto> AddSshKeyAsync(string login, long providerUserId, string title, string publicKey, CancellationToken cancellationToken = default);
    Task DeleteSshKeyAsync(string login, long providerUserId, long keyId, CancellationToken cancellationToken = default);
    Task<GitCredentialsDto> RotateGitPasswordAsync(string login, long providerUserId, CancellationToken cancellationToken = default);
}

public interface IAutomaticGitIdentityEnqueuer
{
    Task EnqueueForNewUserAsync(
        Guid userId,
        string displayName,
        string correlationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}
