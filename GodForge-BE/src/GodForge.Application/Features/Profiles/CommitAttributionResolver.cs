using GodForge.Domain.Entities.Identity;

namespace GodForge.Application.Features.Profiles;

public static class AttributionSources
{
    public const string ForgejoProviderVerified = "forgejo_provider_verified";
    public const string EmailVerified = "email_verified";
    public const string GodForgeActorAuthenticated = "godforge_actor_authenticated";
}

public static class ContributionCategories
{
    public const string Git = "git";
    public const string GodForge = "godforge";
}

public sealed record CommitAttributionCandidate(
    Guid UserId,
    string NormalizedEmail,
    bool IsEmailVerified,
    long? ForgejoProviderUserId);

public sealed record CommitAttributionResult(
    Guid UserId,
    string AttributionSource);

/// <summary>
/// Authoritative, deterministic commit-to-user attribution policy.
/// Never attributes by display name, repository ownership, or sync trigger actor.
/// Never attributes to unverified email addresses.
/// </summary>
public static class CommitAttributionResolver
{
    public static readonly TimeSpan MaxFutureClockSkew = TimeSpan.FromMinutes(5);

    public static bool IsEligibleGitCommit(int parentCount, DateTimeOffset authoredAtUtc, DateTimeOffset nowUtc)
    {
        // Exclude merge commits (parentCount > 1) and future-dated commits beyond small clock skew.
        // Historical commits authored before account registration ARE eligible.
        return parentCount <= 1 && authoredAtUtc <= nowUtc.Add(MaxFutureClockSkew);
    }

    public static string BuildGitCommitSourceKey(Guid repositoryId, string commitHash)
        => $"{repositoryId:N}:{commitHash.Trim().ToLowerInvariant()}";

    public static CommitAttributionResult? Resolve(
        string? authorEmail,
        long? providerAuthorId,
        IReadOnlyDictionary<long, Guid> verifiedForgejoUsersByProviderId,
        IReadOnlyDictionary<string, Guid> verifiedUsersByNormalizedEmail)
    {
        // Priority 1: Provider-verified Forgejo account ID mapped to an active Ready ForgejoIdentity.
        if (providerAuthorId is > 0 &&
            verifiedForgejoUsersByProviderId.TryGetValue(providerAuthorId.Value, out var forgejoUserId))
        {
            return new CommitAttributionResult(forgejoUserId, AttributionSources.ForgejoProviderVerified);
        }

        // Priority 2: Case-insensitive match against an active user's verified NormalizedEmail (ToUpperInvariant).
        if (!string.IsNullOrWhiteSpace(authorEmail))
        {
            var normalized = User.NormalizeEmail(authorEmail);
            if (verifiedUsersByNormalizedEmail.TryGetValue(normalized, out var emailUserId))
            {
                return new CommitAttributionResult(emailUserId, AttributionSources.EmailVerified);
            }
        }

        return null;
    }
}
