using GodForge.Domain.Common;

namespace GodForge.Domain.Entities.Identity;

public sealed class UserProfile : BaseAuditableEntity
{
    public const int MaxBioLength = 500;
    public const int MaxLocationLength = 255;
    public const int MaxWebsiteUrlLength = 2048;
    public const int MaxCompanyNameLength = 255;
    public const int MaxStatusMessageLength = 255;
    public const int MaxStatusEmojiLength = 10;
    public const int MaxSocialLinksJsonLength = 2000;

    public Guid UserId { get; private set; }
    public string? Bio { get; private set; }
    public string? Timezone { get; private set; }
    public string? Locale { get; private set; }
    public string? CompanyName { get; private set; }
    public string? Location { get; private set; }
    public string? WebsiteUrl { get; private set; }
    public string? SocialLinksJson { get; private set; }
    public string? StatusMessage { get; private set; }
    public string? StatusEmoji { get; private set; }
    public string ProfileVisibility { get; private set; } = "authenticated"; // "public", "authenticated", "private"
    public bool ShowPrivateContributions { get; private set; }

    private UserProfile() { } // EF Core

    public static UserProfile Create(
        Guid userId,
        string? bio,
        string? timezone,
        string? locale,
        string? companyName,
        DateTimeOffset now)
    {
        return new UserProfile
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Bio = ValidateLength(bio, MaxBioLength, nameof(bio)),
            Timezone = timezone,
            Locale = locale,
            CompanyName = ValidateLength(companyName, MaxCompanyNameLength, nameof(companyName)),
            Location = null,
            WebsiteUrl = null,
            SocialLinksJson = null,
            StatusMessage = null,
            StatusEmoji = null,
            ProfileVisibility = "authenticated",
            ShowPrivateContributions = false,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void Update(
        string? bio,
        string? timezone,
        string? locale,
        string? companyName,
        string? location,
        string? websiteUrl,
        string? socialLinksJson,
        string? statusMessage,
        string? statusEmoji,
        string profileVisibility,
        bool showPrivateContributions,
        DateTimeOffset now)
    {
        Bio = ValidateLength(bio, MaxBioLength, nameof(bio));
        Timezone = timezone;
        Locale = locale;
        CompanyName = ValidateLength(companyName, MaxCompanyNameLength, nameof(companyName));
        Location = ValidateLength(location, MaxLocationLength, nameof(location));
        WebsiteUrl = ValidateLength(websiteUrl, MaxWebsiteUrlLength, nameof(websiteUrl));
        SocialLinksJson = ValidateLength(socialLinksJson, MaxSocialLinksJsonLength, nameof(socialLinksJson));
        StatusMessage = ValidateLength(statusMessage, MaxStatusMessageLength, nameof(statusMessage));
        StatusEmoji = ValidateLength(statusEmoji, MaxStatusEmojiLength, nameof(statusEmoji));
        ProfileVisibility = ValidateProfileVisibility(profileVisibility);
        ShowPrivateContributions = showPrivateContributions;
        UpdatedAt = now;
    }

    private static string? ValidateLength(string? value, int maxLength, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length > maxLength)
            throw new ArgumentException($"{paramName} exceeds maximum length of {maxLength}.", paramName);
        return value.Trim();
    }

    private static string ValidateProfileVisibility(string visibility)
    {
        return visibility switch
        {
            "public" or "authenticated" or "private" => visibility,
            _ => throw new ArgumentException($"Invalid profile visibility: {visibility}.")
        };
    }
}
