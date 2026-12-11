using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Infrastructure.AI;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Auditing;
using GodForge.Infrastructure.Configuration;
using GodForge.Infrastructure.Git;
using GodForge.Infrastructure.HostedGit;
using GodForge.Infrastructure.Messaging;
using GodForge.Infrastructure.Persistence;
using GodForge.Infrastructure.Persistence.Repositories;
using GodForge.Infrastructure.Security;
using GodForge.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace GodForge.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<GodForgeDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("DefaultConnection"))
                .UseSnakeCaseNamingConvention());

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUserSettingRepository, UserSettingRepository>();
        services.AddScoped<IOrganizationSettingRepository, OrganizationSettingRepository>();
        services.AddSingleton<GodForge.Application.Features.Settings.IPlatformCapabilities, PlatformCapabilities>();
        services.AddScoped<GodForge.Application.Features.Settings.EffectiveSettingsPolicy>();
        services.AddScoped<GodForge.Application.Features.Settings.IAiExecutionPolicy, GodForge.Application.Features.Settings.AiExecutionPolicy>();
        services.AddScoped<GodForge.Application.Features.Settings.IAiExecutionStateReader, AiExecutionStateReader>();
        services.AddScoped<IAuthChallengeRepository, AuthChallengeRepository>();
        services.AddScoped<IUserSessionRepository, UserSessionRepository>();
        services.AddScoped<IUserInviteRepository, UserInviteRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IOrganizationRepository, OrganizationRepository>();
        services.AddScoped<IOrganizationMemberRepository, OrganizationMemberRepository>();
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<IProjectMemberRepository, ProjectMemberRepository>();
        services.AddScoped<IGitRepositoryRepository, GitRepositoryRepository>();
        services.AddScoped<IHostedRepositoryAccessStore, HostedRepositoryAccessStore>();
        services.AddScoped<IHostedWebhookStore, HostedWebhookStore>();
        services.AddSingleton<IForgejoWebhookSignature, ForgejoWebhookSignature>();
        services.AddScoped<IRepositorySnapshotRepository, RepositorySnapshotRepository>();
        services.AddScoped<IAiAnalysisRepository, AiAnalysisRepository>();
        services.AddScoped<IHealthReportRepository, HealthReportRepository>();
        services.AddScoped<IIdempotencyRepository, IdempotencyRepository>();
        services.AddScoped<IDependencyGraphSnapshotRepository, DependencyGraphSnapshotRepository>();
        services.AddScoped<IAnalysisRunRepository, AnalysisRunRepository>();
        services.AddScoped<IJobRepository, JobRepository>();
        services.AddScoped<IJobOperationsStore, JobOperationsStore>();
        services.AddScoped<GodForge.Application.Features.AssetVault.IRevisionAssetStore, VaultAssetStore>();
        services.AddScoped<GodForge.Application.Features.AssetVault.IVaultAssetStore, VaultAssetStore>();
        services.AddScoped<GodForge.Application.Features.AssetVault.IRepositoryAssetPolicyStore, RepositoryAssetPolicyStore>();
        services.AddScoped<GodForge.Application.Features.AssetVault.IProtectedAssetPolicyService, ProtectedAssetPolicyService>();
        services.AddSingleton<ProtectedAssetGuardInstaller>();
        services.AddScoped<GodForge.Application.Features.Collaboration.ICollaborationStore, CollaborationStore>();
        services.AddScoped<GodForge.Application.Features.Delivery.IDeliveryPlatformService, GodForge.Infrastructure.Delivery.DeliveryPlatformService>();
        services.AddSingleton<GodForge.Application.Features.Collaboration.IReportDocumentBuilder, GodForge.Infrastructure.Reports.SimplePdfReportBuilder>();
        services.AddScoped<IActivityRepository, ActivityRepository>();
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<GodForge.Infrastructure.Persistence.Repositories.Profiles.ProfileAuthorizationHelper>();
        services.AddScoped<GodForge.Application.Features.Profiles.IProfileService, GodForge.Infrastructure.Persistence.Repositories.Profiles.ProfileService>();
        services.AddScoped<GodForge.Application.Features.Profiles.IProfileRegistrationProvisioner, GodForge.Infrastructure.Persistence.Repositories.Profiles.ProfileService>();
        services.AddScoped<GodForge.Application.Features.Profiles.IProfileUsernameLookup, GodForge.Infrastructure.Persistence.Repositories.Profiles.ProfileService>();
        services.AddScoped<GodForge.Application.Features.Profiles.IProfileReadmeService, GodForge.Infrastructure.Persistence.Repositories.Profiles.ProfileReadmeService>();
        services.AddScoped<GodForge.Application.Features.Profiles.IProfileResourceService, GodForge.Infrastructure.Persistence.Repositories.Profiles.ProfileResourceService>();
        services.AddScoped<GodForge.Application.Features.Profiles.IContributionQueryService, GodForge.Infrastructure.Persistence.Repositories.Profiles.ContributionQueryService>();
        services.AddScoped<GodForge.Application.Features.Profiles.IProfileSocialService, GodForge.Infrastructure.Persistence.Repositories.Profiles.ProfileSocialService>();

        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IM1QuotaPolicy, M1QuotaPolicy>();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddScoped<IActivityWriter, ActivityWriter>();
        // The audit writer and its request context are shared infrastructure: the API
        // overrides `IRequestContext` with the HTTP-bound implementation, while the
        // Worker uses the ambient fallback (no HTTP request exists in a background
        // process). Registering the audit writer here keeps the shared composition root
        // self-contained instead of depending on the API-specific identity module.
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddScoped<IRequestContext, AmbientRequestContext>();
        services.AddScoped<IEmailService, EmailService>();
        services.AddSingleton<IFrontendUrlBuilder, FrontendUrlBuilder>();
        services.AddSingleton<IJobPublisher, RabbitMqJobPublisher>();
        services.AddScoped<IOutboxWriter, OutboxWriter>();
        services.AddScoped<IEmailOutbox, EmailOutbox>();

        services.AddOptions<OutboxEncryptionSettings>()
            .Bind(configuration.GetSection(OutboxEncryptionSettings.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                settings => !string.Equals(settings.Key, configuration["Jwt:Secret"], StringComparison.Ordinal),
                "Outbox encryption key must be different from the JWT signing secret.")
            .ValidateOnStart();
        services.AddOptions<OutboxDispatcherSettings>()
            .Bind(configuration.GetSection(OutboxDispatcherSettings.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<EmailSettings>()
            .Bind(configuration.GetSection("Email"))
            .ValidateDataAnnotations()
            .Validate(
                settings => settings.Smtp.IsUnconfigured ||
                            (!string.IsNullOrWhiteSpace(settings.Smtp.Host) &&
                             !string.IsNullOrWhiteSpace(settings.Smtp.FromEmail) &&
                             !string.IsNullOrWhiteSpace(settings.Smtp.FromName)),
                "SMTP configuration must be either omitted or include Host, FromEmail, and FromName.")
            .Validate(
                settings => settings.Smtp.IsUnconfigured ||
                            System.Net.Mail.MailAddress.TryCreate(settings.Smtp.FromEmail, out _),
                "SMTP FromEmail must be a valid email address.")
            .ValidateOnStart();
        services
            .AddOptions<RabbitMqSettings>()
            .Bind(configuration.GetSection(RabbitMqSettings.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                settings =>
                    !settings.Enabled ||
                    !string.IsNullOrWhiteSpace(settings.HostName),
                "RabbitMQ HostName is required when RabbitMQ is enabled.")
            .Validate(
                settings =>
                    !settings.Enabled ||
                    !string.IsNullOrWhiteSpace(settings.UserName),
                "RabbitMQ UserName is required when RabbitMQ is enabled.")
            .Validate(
                settings =>
                    !settings.Enabled ||
                    !string.IsNullOrWhiteSpace(settings.Password),
                "RabbitMQ Password is required when RabbitMQ is enabled.")
            .Validate(
                settings =>
                    !settings.Enabled ||
                    !string.IsNullOrWhiteSpace(settings.VirtualHost),
                "RabbitMQ VirtualHost is required when RabbitMQ is enabled.")
            .Validate(
                settings =>
                    !settings.Enabled ||
                    !(
                        string.Equals(
                            settings.UserName,
                            "guest",
                            StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(
                            settings.Password,
                            "guest",
                            StringComparison.Ordinal)
                    ),
                "RabbitMQ guest/guest credentials are not allowed.")
            .ValidateOnStart();
        services.AddOptions<RepositoryProcessingSettings>()
            .Bind(configuration.GetSection("RepositoryProcessing"))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<ProtectedAssetGuardSettings>()
            .Bind(configuration.GetSection(ProtectedAssetGuardSettings.SectionName))
            .ValidateDataAnnotations()
            // The guard repository root is deliberately NOT validated at startup. The
            // directory only exists on the host that runs the Git server, and it may
            // legitimately be absent (external Git host, containerized Forgejo, local
            // development). Failing startup would take the whole API down for a
            // condition that only matters when a user enables protected-asset
            // management. The invariant is enforced where it is meaningful instead:
            // enabling protection must fail with a truthful error when the guard
            // cannot be installed and verified.
            .ValidateOnStart();
        services.AddOptions<GeminiSettings>()
            .Bind(configuration.GetSection("Gemini"))
            .ValidateDataAnnotations()
            .Validate(
                settings => Uri.TryCreate(settings.Endpoint, UriKind.Absolute, out var endpoint) &&
                            endpoint.Scheme == Uri.UriSchemeHttps,
                "Gemini Endpoint must be an absolute HTTPS URL.")
            .Validate(
                settings => !settings.Enabled ||
                            (!string.IsNullOrWhiteSpace(settings.ApiKey) && !string.IsNullOrWhiteSpace(settings.Model)),
                "Gemini ApiKey and Model are required when Gemini is enabled.")
            .ValidateOnStart();
        services.AddOptions<ForgejoSettings>()
            .Bind(configuration.GetSection("Forgejo"))
            .ValidateDataAnnotations()
            .Validate(
                settings => Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out _),
                "Forgejo BaseUrl must be an absolute URL.")
            .Validate(
                settings => !settings.Enabled ||
                            (settings.HasSafeEndpoints && !string.IsNullOrWhiteSpace(settings.ApiToken)),
                "Forgejo requires a token and HTTPS internal/public URLs; AllowLocalHttp permits only loopback or the forgejo development service.")
            .Validate(settings => !settings.Enabled || settings.WebhookSecret.Length >= 32, "Enabled Forgejo requires a webhook secret of at least 32 characters.")
            .Validate(settings => !settings.Enabled || settings.HasSafeWebhook, "Enabled Forgejo requires a trusted webhook callback URL.")
            .ValidateOnStart();
        services.AddOptions<ForgejoIdentityProvisioningSettings>()
            .Bind(configuration.GetSection(ForgejoIdentityProvisioningSettings.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                settings => Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out _),
                "ForgejoIdentityProvisioning BaseUrl must be an absolute URL.")
            .Validate(
                settings => !settings.Enabled ||
                            (settings.HasSafeEndpoints && !string.IsNullOrWhiteSpace(settings.AdminApiToken)),
                "Enabled ForgejoIdentityProvisioning requires a dedicated AdminApiToken and safe internal/public URLs.")
            .Validate(
                settings => !settings.Enabled ||
                            string.IsNullOrWhiteSpace(configuration["Forgejo:ApiToken"]) ||
                            !string.Equals(settings.AdminApiToken, configuration["Forgejo:ApiToken"], StringComparison.Ordinal),
                "ForgejoIdentityProvisioning AdminApiToken must be isolated from the non-admin Forgejo:ApiToken hosting credential.")
            .ValidateOnStart();
        services.AddOptions<M1QuotaSettings>()
            .Bind(configuration.GetSection(M1QuotaSettings.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<FrontendSettings>()
            .Bind(configuration.GetSection("Frontend"))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<MinioSettings>()
            .Bind(configuration.GetSection(MinioSettings.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddHttpClient<IObjectStorageService, GodForge.Infrastructure.Storage.MinioObjectStorageService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(60);
        });

        var redisConfiguration = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConfiguration))
        {
            services.AddStackExchangeRedisCache(options =>
            {
                options.Configuration = redisConfiguration;
                options.InstanceName = "GodForge:";
            });
            services.TryAddSingleton<IConnectionMultiplexer>(_ =>
            {
                var options = ConfigurationOptions.Parse(redisConfiguration);
                options.AbortOnConnectFail = false;
                return ConnectionMultiplexer.Connect(options);
            });
        }
        else
        {
            services.AddDistributedMemoryCache();
        }

        services.AddSingleton<RedisWorkspaceRealtimePublisher>();
        services.AddSingleton<IWorkspaceRealtimePublisher>(sp => sp.GetRequiredService<RedisWorkspaceRealtimePublisher>());

        services.AddMemoryCache();
        services.AddSingleton<ICacheService, GodForge.Infrastructure.Caching.RedisCacheService>();
        services.AddScoped<ITokenBlacklistService, TokenBlacklistService>();
        services.AddScoped<ISessionValidationService>(serviceProvider => new SessionValidationService(
            serviceProvider.GetRequiredService<IUserSessionRepository>(),
            serviceProvider.GetRequiredService<IDistributedCache>(),
            serviceProvider.GetRequiredService<IOptions<JwtSettings>>(),
            serviceProvider.GetRequiredService<ILogger<SessionValidationService>>(),
            enablePositiveCache: !string.IsNullOrWhiteSpace(redisConfiguration),
            realtime: serviceProvider.GetService<IWorkspaceRealtimePublisher>()));

        services.AddSingleton<ISecretRedactor, SecretRedactor>();
        services.AddScoped<IRepositoryContextBuilder, RepositoryContextBuilder>();
        services.AddScoped<IDeterministicProjectAnalyzer, DeterministicProjectAnalyzer>();
        services.AddScoped<IGodotParserEngine, GodotParserEngine>();
        services.AddSingleton<IDeterministicHealthEngine, DeterministicHealthEngine>();
        services.AddScoped<ProjectIntelligenceStore>();
        services.AddScoped<IProjectIntelligenceStore>(sp => sp.GetRequiredService<ProjectIntelligenceStore>());
        services.AddScoped<IProjectExplorationStore>(sp => sp.GetRequiredService<ProjectIntelligenceStore>());
        services.AddScoped<IAiContextExportGenerator, GodForge.Infrastructure.Reports.AiContextExportGenerator>();
        services.AddSingleton<GodForge.Infrastructure.Media.MediaPreviewProcessor>();
        services.AddScoped<GodForge.Application.Features.Media.IUnifiedMediaPreviewService, GodForge.Infrastructure.Media.UnifiedMediaPreviewService>();
        services.AddScoped<IDependencyGraphBuilder, DependencyGraphBuilder>();
        services.AddSingleton<IRepositoryLockProvider, PostgresRepositoryLockProvider>();
        services.AddScoped<IRepositoryWorkspaceService, GitWorkspaceService>();
        services.AddScoped<ILinkedRepositoryBrowser, GitWorkspaceService>();

        services.AddHttpClient<IAiAnalysisProvider, GeminiAnalysisProvider>((serviceProvider, client) =>
        {
            var settings = serviceProvider.GetRequiredService<IOptions<GeminiSettings>>().Value;
            client.BaseAddress = new Uri(settings.Endpoint.TrimEnd('/') + "/", UriKind.Absolute);
            client.Timeout = Timeout.InfiniteTimeSpan;
        });

        services.AddHttpClient<IHostedGitService, ForgejoHostedGitService>((serviceProvider, client) =>
        {
            var settings = serviceProvider.GetRequiredService<IOptions<ForgejoSettings>>().Value;
            client.BaseAddress = new Uri(settings.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
            client.Timeout = Timeout.InfiniteTimeSpan;
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        services.AddHttpClient<IForgejoIdentityProvisioner, ForgejoIdentityProvisioner>((serviceProvider, client) =>
        {
            var settings = serviceProvider.GetRequiredService<IOptions<ForgejoIdentityProvisioningSettings>>().Value;
            client.BaseAddress = new Uri(settings.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
            client.Timeout = Timeout.InfiniteTimeSpan;
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        return services;
    }

    public static IServiceCollection AddIdentityInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // `IAuditWriter` is registered by `AddInfrastructure` because it is shared
        // infrastructure (the Worker needs it too). The API overrides `IRequestContext`
        // with the HTTP-bound implementation in `AddApiServices`.
        services.AddScoped<ITokenService, JwtTokenService>();
        services.AddSingleton<ISecretHashService, SecretHashService>();
        services.AddOptions<JwtSettings>()
            .Bind(configuration.GetSection("Jwt"))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<SecretHashSettings>()
            .Bind(configuration.GetSection(SecretHashSettings.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                settings => !string.Equals(settings.Key, configuration["Jwt:Secret"], StringComparison.Ordinal),
                "SecretHashing key must be different from the JWT signing secret.")
            .Validate(
                settings => string.IsNullOrWhiteSpace(settings.LegacyKey) || settings.LegacyKey.Length >= 32,
                "SecretHashing legacy key must be empty or at least 32 characters.")
            .Validate(
                settings => string.IsNullOrWhiteSpace(settings.LegacyKey) ||
                            !string.Equals(settings.Key, settings.LegacyKey, StringComparison.Ordinal),
                "SecretHashing legacy key must differ from the active key.")
            .ValidateOnStart();
        return services;
    }

    public static IServiceCollection AddOutboxDispatching(this IServiceCollection services)
    {
        services.AddHostedService<OutboxDispatcherService>();
        return services;
    }
}
