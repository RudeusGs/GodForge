using System.Net;
using System.Text;
using System.Text.Json;
using GodForge.Application.Common.Constants;
using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Interfaces.Repositories;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Common.Security;
using GodForge.Application.Features.Repositories.Commands.LinkRepository;
using GodForge.Application.Features.Repositories.Commands.RecoverHostedRepository;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Configuration;
using GodForge.Infrastructure.HostedGit;
using GodForge.Worker.Handlers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace GodForge.UnitTests.Repositories;

public sealed class AutomatedGitOnboardingAndRecoveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BuildBaseLogin_NormalizesVietnameseDiacriticsAndIsDeterministic()
    {
        var userId = Guid.Parse("12345678-90ab-cdef-1234-567890abcdef");
        var login = ForgejoIdentityProvisioner.BuildBaseLogin("Nguyễn Văn Đạt", userId);

        Assert.StartsWith("gf-nguyen-van-dat-", login, StringComparison.Ordinal);
        Assert.EndsWith("12345678", login, StringComparison.Ordinal);
        Assert.Matches("^[a-z0-9-]+$", login);
    }

    [Fact]
    public async Task EnsureUserAsync_DoesNotAdoptForeignAccount_RetriesWithCollisionSafeSuffix()
    {
        var userId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var marker = ForgejoIdentity.BuildMarker(userId);
        var baseLogin = ForgejoIdentityProvisioner.BuildBaseLogin("Studio Dev", userId);
        var secondLogin = $"{baseLogin}-2";
        var createdLogins = new List<string>();
        var patchedMarker = false;

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Get && path == $"/api/v1/users/{baseLogin}")
            {
                // Foreign user with same username but DIFFERENT description: must NOT be adopted!
                return JsonResponse(HttpStatusCode.OK, new { id = 11, login = baseLogin, is_admin = false, description = "someone-else" });
            }
            if (req.Method == HttpMethod.Get && path == $"/api/v1/users/{secondLogin}")
            {
                return patchedMarker
                    ? JsonResponse(HttpStatusCode.OK, new { id = 22, login = secondLogin, is_admin = false, description = marker })
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (req.Method == HttpMethod.Post && path == "/api/v1/admin/users")
            {
                createdLogins.Add(secondLogin);
                return JsonResponse(HttpStatusCode.Created, new { id = 22, login = secondLogin, is_admin = false });
            }
            if (req.Method == HttpMethod.Patch && path == $"/api/v1/admin/users/{secondLogin}")
            {
                patchedMarker = true;
                return JsonResponse(HttpStatusCode.OK, new { id = 22, login = secondLogin, is_admin = false, description = marker });
            }
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });

        var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:13000/") };
        var provisioner = new ForgejoIdentityProvisioner(client, Options.Create(new ForgejoIdentityProvisioningSettings
        {
            Enabled = true,
            BaseUrl = "http://localhost:13000",
            PublicUrl = "http://localhost:13000",
            AllowLocalHttp = true,
            AdminApiToken = new string('a', 40)
        }));

        var result = await provisioner.EnsureUserAsync(new ForgejoIdentityProvisionRequest(userId, "Studio Dev", marker));

        Assert.Equal(22, result.Id);
        Assert.Equal(secondLogin, result.Login);
        Assert.Single(createdLogins);
    }

    [Fact]
    public async Task EnsureUserAsync_RecoversIdempotentlyWhenMarkerMatchesAndNonAdmin()
    {
        var userId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var marker = ForgejoIdentity.BuildMarker(userId);
        var login = ForgejoIdentityProvisioner.BuildBaseLogin("Alpha", userId);
        var postCalls = 0;

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == $"/api/v1/users/{login}")
                return JsonResponse(HttpStatusCode.OK, new { id = 77, login, is_admin = false, description = marker });
            if (req.Method == HttpMethod.Post)
                postCalls++;
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });

        var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:13000/") };
        var provisioner = new ForgejoIdentityProvisioner(client, Options.Create(new ForgejoIdentityProvisioningSettings
        {
            Enabled = true,
            BaseUrl = "http://localhost:13000",
            PublicUrl = "http://localhost:13000",
            AllowLocalHttp = true,
            AdminApiToken = new string('b', 40)
        }));

        var result = await provisioner.EnsureUserAsync(new ForgejoIdentityProvisionRequest(userId, "Alpha", marker));

        Assert.Equal(77, result.Id);
        Assert.Equal(login, result.Login);
        Assert.Equal(0, postCalls);
    }

    [Fact]
    public async Task ForgejoIdentityProvisionHandler_SchedulesDurableRetryOnProviderOutage()
    {
        var user = User.Create("outage@example.test", "Outage User", "hash", Now);
        var identity = ForgejoIdentity.CreatePendingAutomatic(user.Id, Now);

        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);
        var access = new Mock<IHostedRepositoryAccessStore>();
        access.Setup(x => x.GetIdentityAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(identity);
        var provisioner = new Mock<IForgejoIdentityProvisioner>();
        provisioner.SetupGet(x => x.IsConfigured).Returns(true);
        provisioner.Setup(x => x.EnsureUserAsync(It.IsAny<ForgejoIdentityProvisionRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HostedGitException("FORGEJO_UNAVAILABLE", true));
        var outbox = new Mock<IOutboxWriter>();
        var uow = new Mock<IUnitOfWork>();
        var clock = new Mock<IClock>();
        clock.SetupGet(x => x.UtcNow).Returns(Now);

        var handler = new ForgejoIdentityProvisionHandler(
            users.Object, access.Object, provisioner.Object, outbox.Object, uow.Object, clock.Object,
            NullLogger<ForgejoIdentityProvisionHandler>.Instance);

        var msg = new ForgejoIdentityProvisionJobMessage
        {
            JobId = identity.Id,
            UserId = user.Id,
            DisplayName = user.DisplayName,
            ProvisionMarker = identity.ProvisionMarker!,
            CorrelationId = "corr-1"
        };

        var result = await handler.HandleAsync(msg, CancellationToken.None);

        Assert.Equal(JobExecutionDisposition.Completed, result.Disposition);
        Assert.Equal(ForgejoIdentityStatus.Failed, identity.Status);
        Assert.Equal("FORGEJO_UNAVAILABLE", identity.LastErrorCode);
        Assert.Equal(1, identity.AttemptCount);
        outbox.Verify(x => x.EnqueueScheduledAsync(
            WorkerQueueNames.ForgejoIdentityProvision,
            It.Is<ForgejoIdentityProvisionJobMessage>(m => m.UserId == user.Id && m.AttemptCount == 1),
            It.Is<DateTimeOffset>(t => t > Now),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void GitRepository_ReconfigureAndAbandon_IncrementProvisionGenerationAndGuardReadyRepos()
    {
        var projectId = Guid.NewGuid();
        var repo = GitRepository.RequestHosted(projectId, "old-name", "main", false, Now);
        Assert.Equal(1, repo.ProvisionGeneration);

        repo.FailProvisioning("FORGEJO_UNAVAILABLE", Now);
        repo.ReconfigureFailedHostedProvisioning("new-name", "develop", true, Now.AddMinutes(1));
        Assert.Equal(2, repo.ProvisionGeneration);
        Assert.Equal("new-name", repo.HostedName);
        Assert.Equal("develop", repo.DefaultBranch);
        Assert.True(repo.AutoAnalyzeEnabled);
        Assert.Equal(GitRepositoryStatus.ProvisioningPending, repo.GitRepositoryStatus);
        Assert.Null(repo.LastErrorCode);

        repo.FailProvisioning("FORGEJO_UNAVAILABLE", Now.AddMinutes(2));
        repo.AbandonFailedHostedSetup(Now.AddMinutes(3));
        Assert.Equal(3, repo.ProvisionGeneration);
        Assert.NotNull(repo.DeletedAt);
        Assert.Equal(GitRepositoryStatus.Disabled, repo.GitRepositoryStatus);

        // Ready repository must NEVER allow abandoning failed setup
        var readyRepo = GitRepository.RequestHosted(projectId, "ready-repo", "main", false, Now);
        readyRepo.BeginProvisioning(Now);
        readyRepo.CompleteProvisioning("42", "https://git.example/org/ready-repo.git", Now);
        Assert.Throws<InvalidOperationException>(() => readyRepo.AbandonFailedHostedSetup(Now));
    }

    [Fact]
    public async Task LinkRepositoryHandler_ReplacesFailedHostedSetupCleanly_AndBlocksIfProviderRepoExists()
    {
        var projectId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var failedHosted = GitRepository.RequestHosted(projectId, "failed-repo", "main", false, Now);
        failedHosted.FailProvisioning("FORGEJO_UNAVAILABLE", Now);

        var repos = new Mock<IGitRepositoryRepository>();
        repos.Setup(x => x.GetByProjectIdAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(failedHosted);
        var auth = new Mock<IAuthorizationService>();
        auth.Setup(x => x.HasPermissionAsync(actorId, projectId, Permissions.RepositoryManage, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var uow = new Mock<IUnitOfWork>();
        var activity = new Mock<IActivityWriter>();
        var clock = new Mock<IClock>();
        clock.SetupGet(x => x.UtcNow).Returns(Now.AddMinutes(5));
        var jobs = new Mock<IJobRepository>();
        jobs.Setup(x => x.HasActiveHostedProvisionJobAsync(failedHosted.Id, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var provider = new Mock<IHostedGitService>();
        provider.SetupGet(x => x.IsConfigured).Returns(true);
        provider.Setup(x => x.FindOwnedRepositoryAsync(failedHosted.ProvisionIdentity!, It.IsAny<CancellationToken>()))
            .ReturnsAsync((HostedRepositoryProvisionResult?)null);

        var handler = new LinkRepositoryCommandHandler(repos.Object, auth.Object, uow.Object, activity.Object, clock.Object, jobs.Object, provider.Object);
        var result = await handler.Handle(new LinkRepositoryCommand(
            projectId, "https://github.com/godotengine/godot-demo-projects.git", "GitHub", "main", null, false, actorId, "corr-2"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("ExternalLinked", result.Value!.Mode);
        Assert.NotNull(failedHosted.DeletedAt);
        jobs.Verify(x => x.CancelHostedProvisionJobsAsync(failedHosted.Id, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Once);

        // Now verify provider-detected repo triggers RecoveryRequired instead of silent replacement
        var uncertainHosted = GitRepository.RequestHosted(projectId, "uncertain-repo", "main", false, Now);
        uncertainHosted.FailProvisioning("FORGEJO_UNAVAILABLE", Now);
        repos.Setup(x => x.GetByProjectIdAsync(projectId, It.IsAny<CancellationToken>())).ReturnsAsync(uncertainHosted);
        provider.Setup(x => x.FindOwnedRepositoryAsync(uncertainHosted.ProvisionIdentity!, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HostedRepositoryProvisionResult("99", "http://localhost:13000/svc/uncertain.git", "http://localhost:13000/svc/uncertain", "main"));

        var blocked = await handler.Handle(new LinkRepositoryCommand(
            projectId, "https://github.com/godotengine/godot-demo-projects.git", "GitHub", "main", null, false, actorId, "corr-3"), CancellationToken.None);

        Assert.False(blocked.IsSuccess);
        Assert.Equal("REPOSITORY_RECOVERY_REQUIRED", blocked.Error!.Code);
        Assert.Equal(GitRepositoryStatus.RecoveryRequired, uncertainHosted.GitRepositoryStatus);
        Assert.Null(uncertainHosted.DeletedAt);
    }

    [Fact]
    public async Task AbandonFailedHostedHandler_RefusesActiveProvisionJobAndReadyRepo()
    {
        var orgId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var org = Organization.Create("Org", "org", actorId, Now);
        var project = Project.Create(org.Id, "Proj", "proj", null, "4.3", ProjectVisibility.Private, actorId, Now);
        var failed = GitRepository.RequestHosted(project.Id, "broken", "main", false, Now);
        failed.FailProvisioning("FORGEJO_UNAVAILABLE", Now);

        var projects = new Mock<IProjectRepository>();
        projects.Setup(x => x.GetByIdAsync(project.Id, It.IsAny<CancellationToken>())).ReturnsAsync(project);
        var orgs = new Mock<IOrganizationRepository>();
        orgs.Setup(x => x.GetByIdAsync(org.Id, It.IsAny<CancellationToken>())).ReturnsAsync(org);
        var repos = new Mock<IGitRepositoryRepository>();
        repos.Setup(x => x.GetByProjectIdAsync(project.Id, It.IsAny<CancellationToken>())).ReturnsAsync(failed);
        var jobs = new Mock<IJobRepository>();
        jobs.Setup(x => x.HasActiveHostedProvisionJobAsync(failed.Id, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var auth = new Mock<IAuthorizationService>();
        auth.Setup(x => x.HasPermissionAsync(actorId, project.Id, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var provider = new Mock<IHostedGitService>();
        provider.SetupGet(x => x.IsConfigured).Returns(false);
        var clock = new Mock<IClock>();
        clock.SetupGet(x => x.UtcNow).Returns(Now.AddMinutes(1));

        var handler = new AbandonFailedHostedRepositoryCommandHandler(
            projects.Object, orgs.Object, repos.Object, jobs.Object, auth.Object, provider.Object,
            Mock.Of<IUnitOfWork>(), Mock.Of<IActivityWriter>(), Mock.Of<IAuditWriter>(), clock.Object);

        var activeConflict = await handler.Handle(new AbandonFailedHostedRepositoryCommand(project.Id, actorId, "corr-4"), CancellationToken.None);
        Assert.False(activeConflict.IsSuccess);
        Assert.Equal("REPOSITORY_PROVISIONING_IN_PROGRESS", activeConflict.Error!.Code);

        jobs.Setup(x => x.HasActiveHostedProvisionJobAsync(failed.Id, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var ok = await handler.Handle(new AbandonFailedHostedRepositoryCommand(project.Id, actorId, "corr-5"), CancellationToken.None);
        Assert.True(ok.IsSuccess);
        Assert.NotNull(failed.DeletedAt);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode code, object payload)
        => new(code) { Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json") };

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request, cancellationToken));
    }
}
