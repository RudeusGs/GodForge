using System.ComponentModel.DataAnnotations;

namespace GodForge.Infrastructure.Configuration;

/// <summary>
/// Strictly isolated configuration for automated Forgejo user identity provisioning.
/// Never shares or elevates the non-admin repository hosting service token (Forgejo:ApiToken).
/// </summary>
public sealed class ForgejoIdentityProvisioningSettings
{
    public const string SectionName = "ForgejoIdentityProvisioning";

    public bool Enabled { get; set; }

    [MaxLength(500)]
    public string BaseUrl { get; set; } = "http://localhost:3000";

    [MaxLength(500)]
    public string PublicUrl { get; set; } = "http://localhost:3000";

    public bool AllowLocalHttp { get; set; }

    [MaxLength(1000)]
    public string AdminApiToken { get; set; } = string.Empty;

    [MaxLength(120)]
    public string ManagedEmailDomain { get; set; } = "users.godforge.local";

    [Range(1, 120)]
    public int TimeoutSeconds { get; set; } = 30;

    public bool HasSafeEndpoints => SafeEndpoint(BaseUrl) && SafeEndpoint(PublicUrl);

    private bool SafeEndpoint(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) && uri.AbsolutePath == "/" &&
        (uri.Scheme == Uri.UriSchemeHttps || AllowLocalHttp && uri.Scheme == Uri.UriSchemeHttp &&
            (uri.IsLoopback || string.Equals(uri.Host, "forgejo", StringComparison.OrdinalIgnoreCase)));
}
