using GodForge.Application.Features.Profiles;
using GodForge.Domain.Entities.Identity;
using GodForge.Infrastructure.Persistence.Repositories.Profiles;

namespace GodForge.UnitTests.Profiles;

public sealed class ProfileValidationTests
{
    [Theory]
    [InlineData("https://godotengine.org", true)]
    [InlineData("http://localhost:5173", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,<script>", false)]
    public void WebsiteUrlValidator_RejectsUnsafeSchemes(string? url, bool expectedValid)
    {
        Assert.Equal(expectedValid, UpdateMyProfileCommandValidator.IsSafeOptionalHttpUrl(url));
    }

    [Fact]
    public void UpdateMyProfileValidator_RejectsInvalidVisibilityTimezoneLocaleAndTooManySocialLinks()
    {
        var validator = new UpdateMyProfileCommandValidator();
        var links = Enumerable.Range(1, 7).Select(i => new ProfileSocialLinkDto($"Link {i}", $"https://example.com/{i}")).ToArray();
        var cmd = new UpdateMyProfileCommand(
            Guid.NewGuid(),
            "Dev",
            "Bio",
            null,
            null,
            "javascript:alert(1)",
            links,
            null,
            null,
            "Mars/Olympus_Mons",
            "xx-YY",
            "everyone",
            false,
            HasTimezone: true,
            HasLocale: true);

        var result = validator.Validate(cmd);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateMyProfileCommand.WebsiteUrl));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateMyProfileCommand.ProfileVisibility));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateMyProfileCommand.SocialLinks));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateMyProfileCommand.Timezone));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdateMyProfileCommand.Locale));
    }

    [Theory]
    [InlineData("UTC", true)]
    [InlineData("Asia/Ho_Chi_Minh", true)]
    [InlineData("Invalid/Zone_Name", false)]
    public void TimezoneValidator_ValidatesRealTimezones(string tz, bool expected)
    {
        Assert.Equal(expected, ProfileValidationRules.IsValidOptionalTimezone(tz));
    }

    [Fact]
    public void CommitAttribution_MatchesCaseInsensitiveVerifiedEmailAndPrioritizesForgejoProviderId()
    {
        var emailUserId = Guid.NewGuid();
        var forgejoUserId = Guid.NewGuid();
        var forgejoMap = new Dictionary<long, Guid> { [42L] = forgejoUserId };
        var emailMap = new Dictionary<string, Guid>(StringComparer.Ordinal)
        {
            [User.NormalizeEmail("Dev.User@Example.COM")] = emailUserId
        };

        // Regression test for P0 bug: User.NormalizeEmail is UPPERCASE while commit emails are often lowercase
        var byEmail = CommitAttributionResolver.Resolve("dev.user@example.com", null, forgejoMap, emailMap);
        Assert.NotNull(byEmail);
        Assert.Equal(emailUserId, byEmail.UserId);
        Assert.Equal(AttributionSources.EmailVerified, byEmail.AttributionSource);

        // Priority 1: Forgejo verified provider ID takes precedence over unverified/different email
        var byProvider = CommitAttributionResolver.Resolve("other@noreply.local", 42L, forgejoMap, emailMap);
        Assert.NotNull(byProvider);
        Assert.Equal(forgejoUserId, byProvider.UserId);
        Assert.Equal(AttributionSources.ForgejoProviderVerified, byProvider.AttributionSource);

        // Unverified / unknown email returns null (never attributed by display name or repo ownership)
        var unattributed = CommitAttributionResolver.Resolve("unverified@example.com", null, forgejoMap, emailMap);
        Assert.Null(unattributed);
    }

    [Fact]
    public void CommitEligibility_AllowsHistoricalPreRegistrationCommits_ExcludesMergesAndFutureDates()
    {
        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        Assert.True(CommitAttributionResolver.IsEligibleGitCommit(1, new DateTimeOffset(2021, 5, 1, 0, 0, 0, TimeSpan.Zero), now));
        Assert.True(CommitAttributionResolver.IsEligibleGitCommit(0, now, now));
        Assert.False(CommitAttributionResolver.IsEligibleGitCommit(2, now.AddHours(-1), now)); // Merge commit
        Assert.False(CommitAttributionResolver.IsEligibleGitCommit(1, now.AddHours(2), now));  // Future commit
    }

    [Fact]
    public void AvatarDetection_AcceptsRasterImagesAndRejectsSvgOrScripts()
    {
        var pngHeader = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 };
        var jpegHeader = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0 };
        var svgPayload = System.Text.Encoding.UTF8.GetBytes("<svg onload=\"alert(1)\"></svg>");
        var htmlPayload = System.Text.Encoding.UTF8.GetBytes("<script>alert(1)</script>");

        Assert.Equal(("image/png", "png"), ProfileService.DetectSafeRasterImage(pngHeader));
        Assert.Equal(("image/jpeg", "jpg"), ProfileService.DetectSafeRasterImage(jpegHeader));
        Assert.Null(ProfileService.DetectSafeRasterImage(svgPayload));
        Assert.Null(ProfileService.DetectSafeRasterImage(htmlPayload));
    }

    [Fact]
    public void AutoUsernameCandidate_NeverUsesEmailAndAvoidsReservedNames()
    {
        Assert.Equal("avery-chen", ProfileUsername.BuildAutoCandidateBase("Avery Chen"));
        Assert.Equal("creator", ProfileUsername.BuildAutoCandidateBase("admin"));
        Assert.Equal("creator", ProfileUsername.BuildAutoCandidateBase("   "));
    }
}
