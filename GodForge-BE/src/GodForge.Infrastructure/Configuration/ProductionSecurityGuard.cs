using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace GodForge.Infrastructure.Configuration;

/// <summary>
/// Enforces fail-closed startup configuration invariants when running in the Production environment
/// so local/demo placeholder keys, weak credentials, or insecure HTTP endpoints can never be deployed
/// to production accidentally.
/// </summary>
public static class ProductionSecurityGuard
{
    private static readonly string[] ForbiddenSecretMarkers =
    [
        "godforge-root-",
        "godforge_local_password",
        "godforge_demo_password",
        "change-me",
        "changeme",
        "replace-with-",
        "your-secret",
        "your-jwt",
        "000000000000",
        "111111111111",
        "222222222222",
        "333333333333",
        "A_TEMPORARY_KEY"
    ];

    public static void ValidateIfProduction(IConfiguration configuration, IHostEnvironment environment, bool requireJwt = true)
    {
        if (!environment.IsProduction())
            return;

        var errors = Validate(configuration, requireJwt);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "Production startup blocked by security configuration validation: " + string.Join(" | ", errors));
        }
    }

    public static IReadOnlyList<string> Validate(IConfiguration configuration, bool requireJwt = true)
    {
        var errors = new List<string>();

        if (requireJwt)
            ValidateSecret(configuration["Jwt:Secret"], "Jwt:Secret", errors);

        ValidateSecret(configuration["SecretHashing:Key"], "SecretHashing:Key", errors);
        ValidateSecret(configuration["OutboxEncryption:Key"], "OutboxEncryption:Key", errors);

        var jwtSecret = configuration["Jwt:Secret"];
        var secretHashKey = configuration["SecretHashing:Key"];
        var outboxKey = configuration["OutboxEncryption:Key"];
        if (!string.IsNullOrWhiteSpace(jwtSecret) && string.Equals(jwtSecret, secretHashKey, StringComparison.Ordinal))
            errors.Add("SecretHashing:Key must be distinct from Jwt:Secret in Production.");
        if (!string.IsNullOrWhiteSpace(outboxKey) && string.Equals(outboxKey, secretHashKey, StringComparison.Ordinal))
            errors.Add("OutboxEncryption:Key must be distinct from SecretHashing:Key in Production.");

        ValidateConnectionSecret(configuration.GetConnectionString("DefaultConnection"), "ConnectionStrings:DefaultConnection", errors);
        ValidatePassword(configuration["RabbitMQ:Password"], "RabbitMQ:Password", configuration.GetValue("RabbitMQ:Enabled", false), errors);
        ValidatePassword(configuration["MinIO:SecretKey"], "MinIO:SecretKey", configuration.GetValue("MinIO:Enabled", false), errors);

        var frontendBaseUrl = configuration["Frontend:BaseUrl"];
        if (requireJwt &&
            (!Uri.TryCreate(frontendBaseUrl, UriKind.Absolute, out var frontendUri) || frontendUri.Scheme != Uri.UriSchemeHttps))
        {
            errors.Add("Frontend:BaseUrl must be an HTTPS URL in Production.");
        }

        if (configuration.GetValue("Forgejo:Enabled", false) && configuration.GetValue("Forgejo:AllowLocalHttp", false))
        {
            errors.Add("Forgejo:AllowLocalHttp must be false in Production.");
        }

        if (configuration.GetValue("ForgejoIdentityProvisioning:Enabled", false) &&
            configuration.GetValue("ForgejoIdentityProvisioning:AllowLocalHttp", false))
        {
            errors.Add("ForgejoIdentityProvisioning:AllowLocalHttp must be false in Production.");
        }

        if (configuration.GetValue("RepositoryProcessing:AllowPrivateNetworkRemotes", false))
        {
            errors.Add("RepositoryProcessing:AllowPrivateNetworkRemotes must be false in Production.");
        }

        return errors;
    }

    private static void ValidateSecret(string? value, string keyName, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length < 32)
        {
            errors.Add($"{keyName} must be configured with at least 32 characters in Production.");
            return;
        }

        if (ContainsForbiddenMarker(value))
            errors.Add($"{keyName} appears to use a development/demo placeholder secret and is rejected in Production.");
    }

    private static void ValidatePassword(string? value, string keyName, bool required, List<string> errors)
    {
        if (!required)
            return;

        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length < 12)
        {
            errors.Add($"{keyName} must be configured with at least 12 characters in Production.");
            return;
        }

        if (ContainsForbiddenMarker(value))
            errors.Add($"{keyName} uses a development/demo placeholder password and is rejected in Production.");
    }

    private static void ValidateConnectionSecret(string? connectionString, string keyName, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            errors.Add($"{keyName} is required in Production.");
            return;
        }

        if (ContainsForbiddenMarker(connectionString))
            errors.Add($"{keyName} contains a development/demo placeholder credential and is rejected in Production.");
    }

    private static bool ContainsForbiddenMarker(string value)
        => ForbiddenSecretMarkers.Any(marker => value.Contains(marker, StringComparison.OrdinalIgnoreCase));
}
