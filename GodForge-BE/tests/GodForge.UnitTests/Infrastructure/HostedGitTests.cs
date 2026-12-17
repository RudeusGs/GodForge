using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Analysis;
using GodForge.Application.Features.Repositories;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Configuration;
using GodForge.Infrastructure.HostedGit;
using Microsoft.Extensions.Options;

namespace GodForge.UnitTests.Infrastructure;

public sealed class HostedGitTests
{
    [Fact]
    public void ManualRetryUsesTheCurrentlyAuthorizedRequester()
    {
        var now = DateTimeOffset.UtcNow;
        var originalRequester = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var job = GodForge.Domain.Entities.Ops.Job.Create(Guid.NewGuid(), Guid.NewGuid(), JobType.ProvisionHostedRepository,
            "repository.hosted.provision", 0, null, "stable-operation", 3, originalRequester, "retry", now, now);
        var id = job.Id;
        job.MarkRunning(now);
        job.MarkFailed("FORGEJO_UNAVAILABLE", "Unavailable", now);
        job.RetryHostedProvision(now, actor);
        Assert.Equal(originalRequester, job.TriggeredBy);
        Assert.Equal(actor, job.RetriedBy);
        Assert.Equal(actor, job.EffectiveActorId);
        Assert.Equal(id, job.Id);
        Assert.Equal("stable-operation", job.IdempotencyKey);
    }

    [Theory]
    [InlineData("https://example.test/game.git?token=credential")]
    [InlineData("https://example.test/game.git#credential")]
    public void LinkedUrlsCannotPersistQueryOrFragmentCredentials(string remote)
    {
        var command = new GodForge.Application.Features.Repositories.Commands.LinkRepository.LinkRepositoryCommand(
            Guid.NewGuid(), remote, "Generic", "main", null, false, Guid.NewGuid(), "validation");
        Assert.False(new GodForge.Application.Features.Repositories.Commands.LinkRepository.LinkRepositoryCommandValidator().Validate(command).IsValid);
    }

    private static ForgejoSettings Settings() => new() { Enabled = true, BaseUrl = "http://forgejo:3000", PublicUrl = "http://localhost:3000", AllowLocalHttp = true, ApiToken = "server-only", WebhookSecret = new string('s', 32) };
    [Theory]
    [InlineData("../secret")]
    [InlineData("%2e%2e/secret")]
    [InlineData("%252e%252e/secret")]
    [InlineData("a\\b")]
    [InlineData("/etc/passwd")]
    [InlineData("a//b")]
    [InlineData("a/./b")]
    [InlineData("a\u0000b")]
    [InlineData("C:/secret")]
    public async Task UnsafePathNeverCallsProvider(string path)
    {
        var handler = new Stub(_ => throw new Exception("Network access must not occur."));
        var service = new ForgejoHostedGitService(new HttpClient(handler), Options.Create(Settings()));
        var error = await Assert.ThrowsAsync<HostedGitException>(() => service.BlobAsync("1", new string('a', 40), path, default));
        Assert.Equal("REPOSITORY_PATH_INVALID", error.Code);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData("main", true)]
    [InlineData("feature/godot", true)]
    [InlineData("../main", false)]
    [InlineData("main.lock", false)]
    [InlineData("-main", false)]
    [InlineData("main@{1}", false)]
    [InlineData("main%2fother", false)]
    public void GitBranchBounds(string branch, bool expected) => Assert.Equal(expected, RepositoryInput.ValidBranch(branch));

    [Theory]
    [InlineData(ProjectRole.ProjectOwner, "admin")]
    [InlineData(ProjectRole.Maintainer, "write")]
    [InlineData(ProjectRole.Developer, "write")]
    [InlineData(ProjectRole.Reviewer, "read")]
    [InlineData(ProjectRole.Viewer, "read")]
    public void ProviderRoleIsLeastPrivilege(ProjectRole role, string permission) => Assert.Equal(permission, HostedPermissionMapping.For(role));

    [Fact]
    public void SignatureUsesExactBodyAndRejectsMissingMalformedAndWrongSecret()
    {
        var settings = Settings();
        var verifier = new ForgejoWebhookSignature(Options.Create(settings));
        var body = Encoding.UTF8.GetBytes(" {\"repository\":{\"id\":1}}\n");
        var signature = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(settings.WebhookSecret), body));
        Assert.True(verifier.Verify(body, signature));
        Assert.False(verifier.Verify(body[..^1], signature));
        Assert.False(verifier.Verify(body, ""));
        Assert.False(verifier.Verify(body, new string('z', 64)));
        settings.WebhookSecret = new string('x', 32);
        Assert.False(verifier.Verify(body, signature));
    }

    [Fact]
    public void PendingRepositoryDoesNotInventProviderIdentity()
    {
        var repo = GitRepository.RequestHosted(Guid.NewGuid(), "godot", "main", false, DateTimeOffset.UtcNow);
        Assert.Null(repo.HostedRepositoryId);
        Assert.Empty(repo.CloneUrlSanitized);
        Assert.Equal(GitRepositoryStatus.ProvisioningPending, repo.GitRepositoryStatus);
        Assert.Throws<InvalidOperationException>(() => repo.CompleteProvisioning("1", "https://forgejo.example/a/b.git", DateTimeOffset.UtcNow));
        repo.BeginProvisioning(DateTimeOffset.UtcNow);
        repo.CompleteProvisioning("1", "https://forgejo.example/a/b.git", DateTimeOffset.UtcNow);
        Assert.Equal(GitRepositoryStatus.Ready, repo.GitRepositoryStatus);
    }

    [Fact]
    public async Task TimeoutRecoveryFindsSameOwnedRepositoryWithoutSecondCreation()
    {
        var marker = Guid.NewGuid().ToString("N");
        var handler = new Stub(request => request.RequestUri!.AbsolutePath == "/api/v1/user"
            ? Json(new { id = 2, login = "service", is_admin = false })
            : Json(new { id = 7, description = $"GodForge managed repository: {marker}", @private = true, owner = new { id = 2 } }));
        var provider = new ForgejoHostedGitService(new HttpClient(handler), Options.Create(Settings()));
        var result = await provider.ProvisionAsync(new("", "godot-123", true, "main", marker));
        Assert.Equal("7", result.ProviderRepositoryId);
        Assert.Equal("http://localhost:3000/service/godot-123.git", result.CloneUrl);
        Assert.DoesNotContain(handler.Methods, method => method == HttpMethod.Post);
    }

    [Fact]
    public async Task NameCollisionCannotAdoptUnrelatedRepository()
    {
        var handler = new Stub(request => request.RequestUri!.AbsolutePath == "/api/v1/user"
            ? Json(new { id = 2, login = "service", is_admin = false })
            : Json(new { id = 7, description = "unrelated", @private = true, owner = new { id = 2 } }));
        var provider = new ForgejoHostedGitService(new HttpClient(handler), Options.Create(Settings()));
        var error = await Assert.ThrowsAsync<HostedGitException>(() => provider.ProvisionAsync(new("", "godot-123", true, "main", Guid.NewGuid().ToString("N"))));
        Assert.Equal("FORGEJO_IDENTITY_CONFLICT", error.Code);
    }

    [Fact]
    public async Task OversizedChunkedProviderBodyIsBounded()
    {
        var handler = new Stub(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(new byte[4 * 1024 * 1024 + 1])) });
        var provider = new ForgejoHostedGitService(new HttpClient(handler), Options.Create(Settings()));
        var error = await Assert.ThrowsAsync<HostedGitException>(() => provider.BranchesAsync("1", 1, 20, default));
        Assert.Equal("FORGEJO_RESPONSE_TOO_LARGE", error.Code);
    }

    [Theory]
    [InlineData("http://169.254.169.254", false)]
    [InlineData("http://example.com", false)]
    [InlineData("http://forgejo:3000", true)]
    [InlineData("https://user:secret@example.com", false)]
    [InlineData("https://example.com/?token=secret", false)]
    public void DevelopmentTransportIsNarrow(string endpoint, bool expected)
    {
        var settings = Settings(); settings.BaseUrl = endpoint;
        Assert.Equal(expected, settings.HasSafeEndpoints);
        settings.AllowLocalHttp = false;
        Assert.False(settings.HasSafeEndpoints);
    }

    [Fact]
    public async Task MergePullRequest_RequiresExpectedHeadSha_SendsHeadCommitId_AndMapsHeadMismatch()
    {
        var capturedBodies = new List<string>();
        var statusToReturn = HttpStatusCode.OK;
        var handler = new Stub(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/repositories/7")
                return Json(new { id = 7, name = "godot", full_name = "service/godot", default_branch = "main", owner = new { login = "service" } });
            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/pulls/3/merge", StringComparison.Ordinal))
            {
                capturedBodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                // Forgejo 15 returns HTTP 200 with an empty body on successful merge.
                return statusToReturn == HttpStatusCode.OK
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(string.Empty) }
                    : new HttpResponseMessage(statusToReturn)
                    {
                        Content = new StringContent("{\"message\":\"head_commit_id mismatch\"}", Encoding.UTF8, "application/json")
                    };
            }
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/pulls/3", StringComparison.Ordinal))
            {
                return Json(new
                {
                    id = 30,
                    number = 3,
                    title = "Fix physics",
                    body = "",
                    state = "closed",
                    draft = false,
                    merged = true,
                    mergeable = true,
                    merged_commit_sha = new string('c', 40),
                    html_url = "http://localhost:3000/service/godot/pulls/3",
                    @base = new { @ref = "main", sha = new string('a', 40) },
                    head = new { @ref = "feature/gf-001", sha = new string('b', 40) }
                });
            }
            return Json(new { });
        });

        var provider = new ForgejoHostedGitService(new HttpClient(handler), Options.Create(Settings()));

        // Missing/invalid expectedHeadCommitSha must fail closed before calling Forgejo.
        var missingErr = await Assert.ThrowsAsync<HostedGitException>(() =>
            provider.MergePullRequestAsync("7", 3, new ProviderMergePullRequestRequest("merge", null, null, false, ExpectedHeadCommitSha: null)));
        Assert.Equal("PULL_REQUEST_HEAD_SHA_REQUIRED", missingErr.Code);

        // Valid 40-char head SHA sends head_commit_id in JSON payload.
        var headSha = new string('b', 40);
        var merged = await provider.MergePullRequestAsync("7", 3, new ProviderMergePullRequestRequest("merge", null, null, false, ExpectedHeadCommitSha: headSha));
        Assert.True(merged.Merged);
        var mergeBody = Assert.Single(capturedBodies);
        Assert.Contains($"\"head_commit_id\":\"{headSha}\"", mergeBody, StringComparison.Ordinal);

        // 409 Conflict from Forgejo maps cleanly to PULL_REQUEST_HEAD_MISMATCH.
        statusToReturn = HttpStatusCode.Conflict;
        var raceErr = await Assert.ThrowsAsync<HostedGitException>(() =>
            provider.MergePullRequestAsync("7", 3, new ProviderMergePullRequestRequest("merge", null, null, false, ExpectedHeadCommitSha: headSha)));
        Assert.Equal("PULL_REQUEST_HEAD_MISMATCH", raceErr.Code);
    }

    [Fact]
    public async Task BranchProtection_EnforcesDirectPushBlockingAndVerifiesReadBack()
    {
        var capturedPayloads = new List<string>();
        var exists = false;
        var readBackEnablePush = false;
        var handler = new Stub(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/repositories/7")
                return Json(new { id = 7, name = "godot", full_name = "service/godot", default_branch = "main", owner = new { login = "service" } });
            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/branch_protections", StringComparison.Ordinal))
            {
                exists = true;
                capturedPayloads.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return Json(new { branch_name = "main", enable_push = readBackEnablePush });
            }
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/branch_protections/main", StringComparison.Ordinal))
            {
                if (!exists) return new HttpResponseMessage(HttpStatusCode.NotFound);
                return Json(new { branch_name = "main", enable_push = readBackEnablePush, enable_force_push = false, dismiss_stale_approvals = true, block_on_rejected_reviews = true });
            }
            return Json(new { });
        });

        var provider = new ForgejoHostedGitService(new HttpClient(handler), Options.Create(Settings()));
        var enabledResult = await provider.ProtectionAsync("7", "main", true, default);
        Assert.True(enabledResult);

        var body = Assert.Single(capturedPayloads);
        Assert.Contains("\"enable_push\":false", body, StringComparison.Ordinal);
        Assert.Contains("\"enable_force_push\":false", body, StringComparison.Ordinal);
        Assert.Contains("\"block_on_rejected_reviews\":true", body, StringComparison.Ordinal);
        Assert.Contains("\"dismiss_stale_approvals\":true", body, StringComparison.Ordinal);

        // Read-back returns true when direct pushes are blocked, false if Forgejo rule allows direct pushes.
        Assert.True(await provider.ProtectionAsync("7", "main", null, default));
        readBackEnablePush = true;
        Assert.False(await provider.ProtectionAsync("7", "main", null, default));
    }

    [Fact]
    public async Task SyncBranchProtectionPolicy_SynchronizesApprovalsStaleDismissalAndMergeWhitelistAndVerifiesReadBack()
    {
        var capturedPayloads = new List<string>();
        var readBackApprovals = 2;
        var readBackMergeWhitelist = true;
        var readBackWhitelistUsers = new[] { "godforge-service" };
        var readBackWhitelistTeams = Array.Empty<string>();
        var includeEnablePush = true;
        string? serviceLogin = "godforge-service";

        var handler = new Stub(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/user")
                return Json(serviceLogin is null ? new { id = 2, is_admin = false } : new { id = 2, login = serviceLogin, is_admin = false });
            if (request.RequestUri.AbsolutePath == "/api/v1/repositories/7")
                return Json(new { id = 7, name = "godot", full_name = "godforge-service/godot", default_branch = "main", owner = new { login = "godforge-service" } });
            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/branch_protections", StringComparison.Ordinal))
            {
                capturedPayloads.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return Json(new { branch_name = "main" });
            }
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/branch_protections/main", StringComparison.Ordinal))
            {
                if (capturedPayloads.Count == 0) return new HttpResponseMessage(HttpStatusCode.NotFound);
                var dict = new Dictionary<string, object?>
                {
                    ["branch_name"] = "main",
                    ["enable_push_whitelist"] = false,
                    ["push_whitelist_deploy_keys"] = false,
                    ["required_approvals"] = readBackApprovals,
                    ["dismiss_stale_approvals"] = true,
                    ["block_on_rejected_reviews"] = true,
                    ["enable_merge_whitelist"] = readBackMergeWhitelist,
                    ["merge_whitelist_usernames"] = readBackWhitelistUsers,
                    ["merge_whitelist_teams"] = readBackWhitelistTeams,
                    ["apply_to_admins"] = false
                };
                if (includeEnablePush) dict["enable_push"] = false;
                return Json(dict);
            }
            return Json(new { });
        });

        var provider = new ForgejoHostedGitService(new HttpClient(handler), Options.Create(Settings()));
        var status = await provider.SyncBranchProtectionPolicyAsync("7", "main",
            new ProviderBranchProtectionPolicy(RequiredApprovals: 2, DismissStaleApprovals: true, BlockOnRejectedReviews: true, BlockDirectPush: true, RestrictMergeToServiceAccount: true));

        Assert.True(status.Verified);
        Assert.True(status.DirectPushBlocked);
        Assert.True(status.ForcePushBlocked);
        Assert.True(status.MergeWhitelistEnforced);
        Assert.Equal(2, status.RequiredApprovals);
        Assert.False(status.ApplyToAdmins);
        Assert.Contains("administrator exception", status.AdminExceptionNote!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["godforge-service"], status.MergeWhitelistUsernames);

        var body = Assert.Single(capturedPayloads);
        Assert.Contains("\"required_approvals\":2", body, StringComparison.Ordinal);
        Assert.Contains("\"dismiss_stale_approvals\":true", body, StringComparison.Ordinal);
        Assert.Contains("\"enable_merge_whitelist\":true", body, StringComparison.Ordinal);
        Assert.Contains("godforge-service", body, StringComparison.Ordinal);

        // Regression 1: Wrong merge_whitelist_usernames membership MUST fail verification even when enable_merge_whitelist=true!
        readBackWhitelistUsers = ["godforge-service", "rogue-dev"];
        var extraUser = await provider.SyncBranchProtectionPolicyAsync("7", "main",
            new ProviderBranchProtectionPolicy(RequiredApprovals: 2, DismissStaleApprovals: true, BlockOnRejectedReviews: true, BlockDirectPush: true, RestrictMergeToServiceAccount: true));
        Assert.False(extraUser.Verified);
        Assert.False(extraUser.MergeWhitelistEnforced);
        readBackWhitelistUsers = ["godforge-service"];

        // Regression 2: Non-empty merge_whitelist_teams MUST fail verification!
        readBackWhitelistTeams = ["devs"];
        var teamBypass = await provider.SyncBranchProtectionPolicyAsync("7", "main",
            new ProviderBranchProtectionPolicy(RequiredApprovals: 2, DismissStaleApprovals: true, BlockOnRejectedReviews: true, BlockDirectPush: true, RestrictMergeToServiceAccount: true));
        Assert.False(teamBypass.Verified);
        readBackWhitelistTeams = [];

        // Regression 3: Missing `enable_push` field in Forgejo response MUST NOT be treated as confirmed protection!
        includeEnablePush = false;
        var missingField = await provider.SyncBranchProtectionPolicyAsync("7", "main",
            new ProviderBranchProtectionPolicy(RequiredApprovals: 2, DismissStaleApprovals: true, BlockOnRejectedReviews: true, BlockDirectPush: true, RestrictMergeToServiceAccount: true));
        Assert.False(missingField.Verified);
        Assert.False(missingField.DirectPushBlocked);
        includeEnablePush = true;

        // Regression 4: Missing/unidentifiable service account login MUST fail closed!
        serviceLogin = null;
        var missingServiceLogin = await provider.SyncBranchProtectionPolicyAsync("7", "main",
            new ProviderBranchProtectionPolicy(RequiredApprovals: 2, DismissStaleApprovals: true, BlockOnRejectedReviews: true, BlockDirectPush: true, RestrictMergeToServiceAccount: true));
        Assert.False(missingServiceLogin.Verified);
        Assert.Contains("failing closed", missingServiceLogin.Detail, StringComparison.OrdinalIgnoreCase);
        serviceLogin = "godforge-service";

        // Regression 5: Mismatched required_approvals MUST fail verification.
        readBackApprovals = 0;
        var mismatched = await provider.SyncBranchProtectionPolicyAsync("7", "main",
            new ProviderBranchProtectionPolicy(RequiredApprovals: 2, DismissStaleApprovals: true, BlockOnRejectedReviews: true, BlockDirectPush: true, RestrictMergeToServiceAccount: true));
        Assert.False(mismatched.Verified);
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public List<HttpMethod> Methods { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { Calls++; Methods.Add(request.Method); return Task.FromResult(response(request)); }
    }
}
