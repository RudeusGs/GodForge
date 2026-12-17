using GodForge.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace GodForge.UnitTests.Infrastructure.Configuration;

public sealed class ProductionSecurityGuardTests
{
    [Fact]
    public void Validate_RejectsDefaultPlaceholdersHttpFrontendAndInsecureFlagsInProduction()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Secret"] = "godforge-root-jwt-signing-key-0000000000000000000000000000",
                ["SecretHashing:Key"] = "godforge-root-secret-hashing-key-1111111111111111111111",
                ["OutboxEncryption:Key"] = "godforge-root-outbox-encryption-key-22222222222222222222",
                ["ConnectionStrings:DefaultConnection"] = "Host=postgres;Password=godforge_local_password",
                ["RabbitMQ:Enabled"] = "true",
                ["RabbitMQ:Password"] = "godforge_local_password",
                ["MinIO:Enabled"] = "true",
                ["MinIO:SecretKey"] = "godforge_local_password",
                ["Frontend:BaseUrl"] = "http://localhost:8080",
                ["Forgejo:Enabled"] = "true",
                ["Forgejo:AllowLocalHttp"] = "true",
                ["RepositoryProcessing:AllowPrivateNetworkRemotes"] = "true"
            })
            .Build();

        var errors = ProductionSecurityGuard.Validate(config, requireJwt: true);

        Assert.Contains(errors, e => e.Contains("Jwt:Secret", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("SecretHashing:Key", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("OutboxEncryption:Key", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("ConnectionStrings:DefaultConnection", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("RabbitMQ:Password", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("MinIO:SecretKey", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Frontend:BaseUrl", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Forgejo:AllowLocalHttp", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("AllowPrivateNetworkRemotes", StringComparison.Ordinal));

        Assert.Throws<InvalidOperationException>(() =>
            ProductionSecurityGuard.ValidateIfProduction(config, new FakeHostEnvironment(Environments.Production), requireJwt: true));
    }

    [Fact]
    public void Validate_AllowsStrongDistinctSecretsAndHttpsInProductionAndSkipsDevelopment()
    {
        var strongConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Secret"] = "K8vR3mQ9pL2nX7wB5cT4yF6hJ1dZ8sA3uE0gN9kP4qW7vM2x",
                ["SecretHashing:Key"] = "R9zT4bV6nM1xC8kL3pQ5wS7dF2gH0jK4mN6pR8tV2yB5xZ9q",
                ["OutboxEncryption:Key"] = "M4nB7vC2xZ9lK5jH8gF1dS6aP3oI0uY4tR7eW2qA5sD8fG1h",
                ["ConnectionStrings:DefaultConnection"] = "Host=postgres;Database=godforge;Username=gf;Password=Str0ng!ProdDb#2026",
                ["RabbitMQ:Enabled"] = "true",
                ["RabbitMQ:Password"] = "Str0ng!ProdMq#2026",
                ["MinIO:Enabled"] = "true",
                ["MinIO:SecretKey"] = "Str0ng!ProdS3#2026",
                ["Frontend:BaseUrl"] = "https://godforge.example.com",
                ["Forgejo:Enabled"] = "true",
                ["Forgejo:AllowLocalHttp"] = "false",
                ["RepositoryProcessing:AllowPrivateNetworkRemotes"] = "false"
            })
            .Build();

        Assert.Empty(ProductionSecurityGuard.Validate(strongConfig, requireJwt: true));
        ProductionSecurityGuard.ValidateIfProduction(strongConfig, new FakeHostEnvironment(Environments.Production), requireJwt: true);

        // Non-production environments remain unaffected for local/demo workflows.
        var emptyConfig = new ConfigurationBuilder().Build();
        ProductionSecurityGuard.ValidateIfProduction(emptyConfig, new FakeHostEnvironment(Environments.Development), requireJwt: true);
        ProductionSecurityGuard.ValidateIfProduction(emptyConfig, new FakeHostEnvironment(Environments.Staging), requireJwt: false);
    }

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "GodForge.Tests";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
