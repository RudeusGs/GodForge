using System.ComponentModel.DataAnnotations;

namespace GodForge.Infrastructure.Configuration;

public sealed class MinioSettings
{
    public const string SectionName = "MinIO";

    public bool Enabled { get; set; }

    [MaxLength(500)]
    public string Endpoint { get; set; } = "http://localhost:9000";

    [MaxLength(500)]
    public string PublicEndpoint { get; set; } = "http://localhost:9000";

    [MaxLength(100)]
    public string BucketName { get; set; } = "godforge-assets";

    [MaxLength(200)]
    public string AccessKey { get; set; } = string.Empty;

    [MaxLength(200)]
    public string SecretKey { get; set; } = string.Empty;

    [MaxLength(64)]
    public string Region { get; set; } = "us-east-1";

    [Range(30, 3600)]
    public int SignedUrlTtlSeconds { get; set; } = 300;

    [MaxLength(500)]
    public string LocalFallbackRoot { get; set; } = ".storage";
}
