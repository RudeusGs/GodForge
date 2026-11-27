using GodForge.Domain.Common;
using GodForge.Domain.Enums;

namespace GodForge.Domain.Entities.Repo;

public sealed class ForgejoIdentity : BaseEntity
{
    public Guid UserId { get; private set; }
    public long? ProviderUserId { get; private set; }
    public string? Login { get; private set; }
    public ForgejoIdentityStatus Status { get; private set; } = ForgejoIdentityStatus.Ready;
    public ForgejoIdentitySource Source { get; private set; } = ForgejoIdentitySource.ManualLegacy;
    public string? ProvisionMarker { get; private set; }
    public string? LastErrorCode { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTimeOffset? VerifiedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    private ForgejoIdentity() { }

    public static ForgejoIdentity Bind(Guid userId, long providerUserId, string login, DateTimeOffset now)
    {
        if (userId == Guid.Empty || providerUserId <= 0) throw new ArgumentException("A user identity is required.");
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        return new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProviderUserId = providerUserId,
            Login = login.Trim(),
            Status = ForgejoIdentityStatus.Ready,
            Source = ForgejoIdentitySource.ManualLegacy,
            VerifiedAt = now,
            UpdatedAt = now
        };
    }

    public static ForgejoIdentity CreatePendingAutomatic(Guid userId, DateTimeOffset now)
    {
        if (userId == Guid.Empty) throw new ArgumentException("A user identity is required.", nameof(userId));
        return new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Status = ForgejoIdentityStatus.Pending,
            Source = ForgejoIdentitySource.Automatic,
            ProvisionMarker = BuildMarker(userId),
            AttemptCount = 0,
            UpdatedAt = now
        };
    }

    public static string BuildMarker(Guid userId) => $"gf-uid:{userId:N}";

    public bool IsReady => Status == ForgejoIdentityStatus.Ready && ProviderUserId is > 0 && !string.IsNullOrWhiteSpace(Login);

    public void MarkProvisioning(DateTimeOffset now)
    {
        if (Status == ForgejoIdentityStatus.Ready)
            throw new InvalidOperationException("Identity is already provisioned.");
        ProvisionMarker ??= BuildMarker(UserId);
        Status = ForgejoIdentityStatus.Provisioning;
        LastErrorCode = null;
        AttemptCount = checked(AttemptCount + 1);
        UpdatedAt = now;
    }

    public void MarkReady(long providerUserId, string login, DateTimeOffset now)
    {
        if (providerUserId <= 0) throw new ArgumentOutOfRangeException(nameof(providerUserId));
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        ProviderUserId = providerUserId;
        Login = login.Trim();
        Status = ForgejoIdentityStatus.Ready;
        LastErrorCode = null;
        VerifiedAt = now;
        UpdatedAt = now;
    }

    public void MarkFailed(string errorCode, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        if (Status == ForgejoIdentityStatus.Ready)
            return;
        Status = ForgejoIdentityStatus.Failed;
        LastErrorCode = errorCode.Trim();
        UpdatedAt = now;
    }

    public void MarkConflict(string errorCode, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        if (Status == ForgejoIdentityStatus.Ready)
            return;
        Status = ForgejoIdentityStatus.Conflict;
        LastErrorCode = errorCode.Trim();
        UpdatedAt = now;
    }

    public void RequestAutomaticRetry(DateTimeOffset now)
    {
        if (Status == ForgejoIdentityStatus.Ready)
            return;
        Source = ForgejoIdentitySource.Automatic;
        ProvisionMarker ??= BuildMarker(UserId);
        Status = ForgejoIdentityStatus.Pending;
        LastErrorCode = null;
        UpdatedAt = now;
    }

    public void MarkManualLegacyBinding(long providerUserId, string login, DateTimeOffset now)
    {
        if (providerUserId <= 0) throw new ArgumentOutOfRangeException(nameof(providerUserId));
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        ProviderUserId = providerUserId;
        Login = login.Trim();
        Source = ForgejoIdentitySource.ManualLegacy;
        Status = ForgejoIdentityStatus.Ready;
        LastErrorCode = null;
        VerifiedAt = now;
        UpdatedAt = now;
    }

    public void MarkSuspended(DateTimeOffset now)
    {
        Status = ForgejoIdentityStatus.Suspended;
        UpdatedAt = now;
    }

    public void MarkRevoked(DateTimeOffset now)
    {
        Status = ForgejoIdentityStatus.Revoked;
        UpdatedAt = now;
    }
}
