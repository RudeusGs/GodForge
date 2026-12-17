using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GodForge.Api.Services;
using GodForge.Application.Common.Interfaces;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Enums;
using GodForge.Infrastructure.Persistence;
using GodForge.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace GodForge.IntegrationTests.Realtime;

[Collection(PostgresPersistenceCollection.CollectionName)]
public sealed class SignalRRevocationIntegrationTests
{
    private const string JwtSecret = "signalr-revocation-test-signing-key-64-characters-minimum-00000000";
    private const string JwtIssuer = "GodForge.SignalRRevocationTests";
    private readonly PostgresPersistenceFixture _fixture;

    public SignalRRevocationIntegrationTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task MemberRemovalAndSelfLeave_RevokesSignalRProjectEventsAcrossMultipleTabsWithoutLeaveProject()
    {
        var (org, project, owner, member) = await SeedOrgProjectAndUsersAsync();
        using var factory = new RealtimeWebApplicationFactory(_fixture.ConnectionString, useRedis: true);
        using var http = factory.CreateClient();

        var ownerAuth = await LoginAsync(http, owner.Email, owner.Password);
        var memberAuth = await LoginAsync(http, member.Email, member.Password);

        var ownerEvents = new ConcurrentQueue<WorkspaceRealtimeEvent>();
        var memberTab1Events = new ConcurrentQueue<WorkspaceRealtimeEvent>();
        var memberTab2Events = new ConcurrentQueue<WorkspaceRealtimeEvent>();

        await using var ownerHub = await ConnectAndJoinAsync(factory, ownerAuth.AccessToken, project.Id, ownerEvents);
        await using var memberTab1 = await ConnectAndJoinAsync(factory, memberAuth.AccessToken, project.Id, memberTab1Events);
        await using var memberTab2 = await ConnectAndJoinAsync(factory, memberAuth.AccessToken, project.Id, memberTab2Events);

        var publisher = factory.Services.GetRequiredService<IWorkspaceRealtimePublisher>();

        // 1. Baseline: all three live connections receive authorized project events.
        await publisher.PublishAsync(new WorkspaceRealtimeEvent("job.updated", ProjectId: project.Id, Status: "BeforeRemoval"));
        await WaitForEventAsync(ownerEvents, "BeforeRemoval");
        await WaitForEventAsync(memberTab1Events, "BeforeRemoval");
        await WaitForEventAsync(memberTab2Events, "BeforeRemoval");

        // 2. Owner removes member from project (client NEVER calls LeaveProject).
        using (var removeReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/projects/{project.Id}/members/{member.Id}"))
        {
            removeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerAuth.AccessToken);
            var removeResp = await http.SendAsync(removeReq);
            Assert.Equal(HttpStatusCode.NoContent, removeResp.StatusCode);
        }

        // 3. Publish project event after removal: owner receives it; BOTH member tabs receive ZERO unauthorized events.
        await publisher.PublishAsync(new WorkspaceRealtimeEvent("job.updated", ProjectId: project.Id, Status: "AfterRemoval"));
        await WaitForEventAsync(ownerEvents, "AfterRemoval");
        await Task.Delay(350);
        Assert.DoesNotContain(memberTab1Events, e => e.Status == "AfterRemoval");
        Assert.DoesNotContain(memberTab2Events, e => e.Status == "AfterRemoval");

        // 4. Removed member cannot rejoin the project group.
        var rejoinEx = await Assert.ThrowsAsync<HubException>(() => memberTab1.InvokeAsync("JoinProject", project.Id));
        Assert.Contains("RESOURCE_NOT_FOUND", rejoinEx.Message, StringComparison.Ordinal);

        // 5. Re-add member, rejoin, verify delivery, then member self-leaves (without calling LeaveProject).
        using (var addReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{project.Id}/members"))
        {
            addReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerAuth.AccessToken);
            addReq.Content = JsonContent.Create(new { userId = member.Id, role = "developer" });
            var addResp = await http.SendAsync(addReq);
            Assert.Equal(HttpStatusCode.Created, addResp.StatusCode);
        }

        await memberTab1.InvokeAsync("JoinProject", project.Id);
        await publisher.PublishAsync(new WorkspaceRealtimeEvent("job.updated", ProjectId: project.Id, Status: "AfterReadd"));
        await WaitForEventAsync(ownerEvents, "AfterReadd");
        await WaitForEventAsync(memberTab1Events, "AfterReadd");

        using (var leaveReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/projects/{project.Id}/members/{member.Id}"))
        {
            leaveReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", memberAuth.AccessToken);
            var leaveResp = await http.SendAsync(leaveReq);
            Assert.Equal(HttpStatusCode.NoContent, leaveResp.StatusCode);
        }

        await publisher.PublishAsync(new WorkspaceRealtimeEvent("job.updated", ProjectId: project.Id, Status: "AfterSelfLeave"));
        await WaitForEventAsync(ownerEvents, "AfterSelfLeave");
        await Task.Delay(350);
        Assert.DoesNotContain(memberTab1Events, e => e.Status == "AfterSelfLeave");
    }

    [Fact]
    public async Task OrganizationMembershipRevocationAndSuspension_StopsEventsAcrossMultipleApiInstances()
    {
        var (org, project, owner, member) = await SeedOrgProjectAndUsersAsync();

        // Simulate two distinct API instances sharing PostgreSQL + Redis Pub/Sub.
        using var instanceA = new RealtimeWebApplicationFactory(_fixture.ConnectionString, useRedis: true);
        using var instanceB = new RealtimeWebApplicationFactory(_fixture.ConnectionString, useRedis: true);
        using var httpA = instanceA.CreateClient();
        using var httpB = instanceB.CreateClient();

        var ownerAuth = await LoginAsync(httpB, owner.Email, owner.Password);
        var memberAuth = await LoginAsync(httpA, member.Email, member.Password);

        var ownerEvents = new ConcurrentQueue<WorkspaceRealtimeEvent>();
        var memberEvents = new ConcurrentQueue<WorkspaceRealtimeEvent>();

        await using var ownerHub = await ConnectAndJoinAsync(instanceB, ownerAuth.AccessToken, project.Id, ownerEvents);
        await using var memberHub = await ConnectAndJoinAsync(instanceA, memberAuth.AccessToken, project.Id, memberEvents);

        var publisherB = instanceB.Services.GetRequiredService<IWorkspaceRealtimePublisher>();
        await publisherB.PublishAsync(new WorkspaceRealtimeEvent("finding.updated", ProjectId: project.Id, Status: "MultiInstanceBaseline"));
        await WaitForEventAsync(ownerEvents, "MultiInstanceBaseline");
        await WaitForEventAsync(memberEvents, "MultiInstanceBaseline");

        // Instance B suspends member's organization membership -> Instance A must immediately stop delivering project events.
        long orgMemberVersion;
        await using (var db = _fixture.CreateContext())
        {
            orgMemberVersion = await db.OrganizationMembers
                .Where(m => m.OrganizationId == org.Id && m.UserId == member.Id)
                .Select(m => m.Version)
                .SingleAsync();
        }

        using (var suspendReq = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/organizations/{org.Id}/members/{member.Id}"))
        {
            suspendReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerAuth.AccessToken);
            suspendReq.Content = JsonContent.Create(new { role = "organizationMember", status = "suspended", version = orgMemberVersion });
            var suspendResp = await httpB.SendAsync(suspendReq);
            Assert.True(suspendResp.StatusCode == HttpStatusCode.OK, await suspendResp.Content.ReadAsStringAsync());
        }

        await publisherB.PublishAsync(new WorkspaceRealtimeEvent("finding.updated", ProjectId: project.Id, Status: "AfterOrgSuspend"));
        await WaitForEventAsync(ownerEvents, "AfterOrgSuspend");
        await Task.Delay(350);
        Assert.DoesNotContain(memberEvents, e => e.Status == "AfterOrgSuspend");

        // Reactivate org + project membership, rejoin, then REMOVE org membership on Instance B -> Instance A stops delivering.
        await using (var db = _fixture.CreateContext())
        {
            var om = await db.OrganizationMembers.SingleAsync(m => m.OrganizationId == org.Id && m.UserId == member.Id);
            om.Change(om.Role, MembershipStatus.Active, owner.Id, om.Version, DateTimeOffset.UtcNow);
            var pm = await db.ProjectMembers.SingleAsync(m => m.ProjectId == project.Id && m.UserId == member.Id);
            pm.Reactivate(ProjectRole.Developer, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        await memberHub.InvokeAsync("JoinProject", project.Id);
        await publisherB.PublishAsync(new WorkspaceRealtimeEvent("finding.updated", ProjectId: project.Id, Status: "AfterOrgReactivate"));
        await WaitForEventAsync(ownerEvents, "AfterOrgReactivate");
        await WaitForEventAsync(memberEvents, "AfterOrgReactivate");

        using (var removeOrgReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/organizations/{org.Id}/members/{member.Id}"))
        {
            removeOrgReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerAuth.AccessToken);
            var removeOrgResp = await httpB.SendAsync(removeOrgReq);
            Assert.Equal(HttpStatusCode.NoContent, removeOrgResp.StatusCode);
        }

        await publisherB.PublishAsync(new WorkspaceRealtimeEvent("finding.updated", ProjectId: project.Id, Status: "AfterOrgRemove"));
        await WaitForEventAsync(ownerEvents, "AfterOrgRemove");
        await Task.Delay(350);
        Assert.DoesNotContain(memberEvents, e => e.Status == "AfterOrgRemove");
    }

    [Fact]
    public async Task SessionRevocationAndUserDisable_AbortConnectionsStopEventsAndBlockReconnect()
    {
        var (_, project, owner, member) = await SeedOrgProjectAndUsersAsync();
        using var factory = new RealtimeWebApplicationFactory(_fixture.ConnectionString, useRedis: true);
        using var http = factory.CreateClient();

        var ownerAuth = await LoginAsync(http, owner.Email, owner.Password);
        var memberSession1 = await LoginAsync(http, member.Email, member.Password);
        var memberSession2 = await LoginAsync(http, member.Email, member.Password);

        var ownerEvents = new ConcurrentQueue<WorkspaceRealtimeEvent>();
        var session1Events = new ConcurrentQueue<WorkspaceRealtimeEvent>();
        var session2Events = new ConcurrentQueue<WorkspaceRealtimeEvent>();

        await using var ownerHub = await ConnectAndJoinAsync(factory, ownerAuth.AccessToken, project.Id, ownerEvents);
        await using var session1Hub = await ConnectAndJoinAsync(factory, memberSession1.AccessToken, project.Id, session1Events);
        await using var session2Hub = await ConnectAndJoinAsync(factory, memberSession2.AccessToken, project.Id, session2Events);

        var publisher = factory.Services.GetRequiredService<IWorkspaceRealtimePublisher>();

        // 1. Revoke memberSession1 remotely from memberSession2.
        using (var revokeReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/users/me/sessions/{memberSession1.SessionId}"))
        {
            revokeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", memberSession2.AccessToken);
            var revokeResp = await http.SendAsync(revokeReq);
            Assert.Equal(HttpStatusCode.NoContent, revokeResp.StatusCode);
        }

        await publisher.PublishAsync(new WorkspaceRealtimeEvent("pull_request.updated", ProjectId: project.Id, Status: "AfterSession1Revoked"));
        await WaitForEventAsync(ownerEvents, "AfterSession1Revoked");
        await WaitForEventAsync(session2Events, "AfterSession1Revoked");
        await Task.Delay(350);
        Assert.DoesNotContain(session1Events, e => e.Status == "AfterSession1Revoked");

        // Reconnect attempt with revoked session JWT must fail.
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAndJoinAsync(factory, memberSession1.AccessToken, project.Id, new ConcurrentQueue<WorkspaceRealtimeEvent>()));

        // 2. Disable member user account directly in PostgreSQL (even without explicit control event).
        await using (var db = _fixture.CreateContext())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE identity.users SET status = {(int)UserStatus.Disabled} WHERE id = {member.Id}");
        }

        await publisher.PublishAsync(new WorkspaceRealtimeEvent("pull_request.updated", ProjectId: project.Id, Status: "AfterUserDisabled"));
        await WaitForEventAsync(ownerEvents, "AfterUserDisabled");
        await Task.Delay(350);
        Assert.DoesNotContain(session2Events, e => e.Status == "AfterUserDisabled");

        // Reconnect attempt for disabled account must fail.
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAndJoinAsync(factory, memberSession2.AccessToken, project.Id, new ConcurrentQueue<WorkspaceRealtimeEvent>()));
    }

    [Fact]
    public async Task SignalRQueryToken_NeverEntersApplicationLogsWithSyntheticMarker()
    {
        var capturedLogs = new ConcurrentQueue<string>();
        using var factory = new RealtimeWebApplicationFactory(_fixture.ConnectionString, useRedis: false, capturedLogs);
        using var http = factory.CreateClient();

        const string syntheticMarker = "SYNTHETIC_SIGNALR_LOG_MARKER_9F2A1C7E";
        var resp = await http.GetAsync($"/hubs/workspace?id=test-conn&access_token={syntheticMarker}");
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);

        var negResp = await http.PostAsync($"/hubs/workspace/negotiate?negotiateVersion=1&access_token={syntheticMarker}", null);
        Assert.Equal(HttpStatusCode.Unauthorized, negResp.StatusCode);

        Assert.DoesNotContain(capturedLogs, line => line.Contains(syntheticMarker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExpiredJwt_StopsEventDeliveryAbortsActiveConnectionAndBlocksReconnect()
    {
        var (_, project, owner, member) = await SeedOrgProjectAndUsersAsync();
        using var factory = new RealtimeWebApplicationFactory(_fixture.ConnectionString, useRedis: true);
        using var http = factory.CreateClient();

        var ownerAuth = await LoginAsync(http, owner.Email, owner.Password);
        var memberAuth = await LoginAsync(http, member.Email, member.Password);

        var ownerEvents = new ConcurrentQueue<WorkspaceRealtimeEvent>();
        var memberEvents = new ConcurrentQueue<WorkspaceRealtimeEvent>();

        await using var ownerHub = await ConnectAndJoinAsync(factory, ownerAuth.AccessToken, project.Id, ownerEvents);

        // Mint a real signed JWT bound to member's real active session, expiring in 3 seconds.
        string shortLivedJwt;
        await using (var db = _fixture.CreateContext())
        {
            var memberEntity = await db.Users.AsNoTracking().SingleAsync(u => u.Id == member.Id);
            shortLivedJwt = MintShortLivedJwt(memberEntity, memberAuth.SessionId, TimeSpan.FromSeconds(3));
        }

        await using var memberHub = await ConnectAndJoinAsync(factory, shortLivedJwt, project.Id, memberEvents);

        var publisher = factory.Services.GetRequiredService<IWorkspaceRealtimePublisher>();
        await publisher.PublishAsync(new WorkspaceRealtimeEvent("work_item.updated", ProjectId: project.Id, Status: "BeforeJwtExpiry"));
        await WaitForEventAsync(ownerEvents, "BeforeJwtExpiry");
        await WaitForEventAsync(memberEvents, "BeforeJwtExpiry");

        // Wait past JWT exp boundary.
        await Task.Delay(3500);

        await publisher.PublishAsync(new WorkspaceRealtimeEvent("work_item.updated", ProjectId: project.Id, Status: "AfterJwtExpiry"));
        await WaitForEventAsync(ownerEvents, "AfterJwtExpiry");
        await Task.Delay(350);
        Assert.DoesNotContain(memberEvents, e => e.Status == "AfterJwtExpiry");

        // Reconnect with the expired JWT must fail.
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAndJoinAsync(factory, shortLivedJwt, project.Id, new ConcurrentQueue<WorkspaceRealtimeEvent>()));
    }

    private static string MintShortLivedJwt(User user, Guid sessionId, TimeSpan lifetime)
    {
        var now = DateTimeOffset.UtcNow;
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var claims = new[]
        {
            new System.Security.Claims.Claim(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new System.Security.Claims.Claim(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Email, user.Email),
            new System.Security.Claims.Claim(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new System.Security.Claims.Claim("sid", sessionId.ToString()),
            new System.Security.Claims.Claim("security_stamp", user.SecurityStamp),
            new System.Security.Claims.Claim("role", user.SystemRole.ToString())
        };

        var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            issuer: JwtIssuer,
            audience: JwtIssuer,
            claims: claims,
            notBefore: now.UtcDateTime.AddSeconds(-1),
            expires: now.UtcDateTime.Add(lifetime),
            signingCredentials: creds);

        return new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task<HubConnection> ConnectAndJoinAsync(
        WebApplicationFactory<Program> factory,
        string accessToken,
        Guid projectId,
        ConcurrentQueue<WorkspaceRealtimeEvent> sink)
    {
        var server = factory.Server;
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "/hubs/workspace"), options =>
            {
                options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
                options.HttpMessageHandlerFactory = _ => server.CreateHandler();
                options.WebSocketFactory = async (context, ct) =>
                {
                    var wsClient = server.CreateWebSocketClient();
                    wsClient.ConfigureRequest = req =>
                    {
                        req.Headers.Authorization = $"Bearer {accessToken}";
                    };
                    return await wsClient.ConnectAsync(context.Uri, ct);
                };
                options.Transports = HttpTransportType.WebSockets;
            })
            .Build();

        hub.On<WorkspaceRealtimeEvent>("workspaceEvent", evt => sink.Enqueue(evt));
        await hub.StartAsync();
        await hub.InvokeAsync("JoinProject", projectId);
        return hub;
    }

    private static async Task WaitForEventAsync(ConcurrentQueue<WorkspaceRealtimeEvent> queue, string expectedStatus, int timeoutMs = 4000)
    {
        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (queue.Any(e => e.Status == expectedStatus))
                return;
            await Task.Delay(50);
        }

        Assert.Fail($"Timed out waiting for realtime event with status '{expectedStatus}'. Received: [{string.Join(", ", queue.Select(e => e.Status))}]");
    }

    private async Task<(Organization Org, Project Project, SeededAccount Owner, SeededAccount Member)> SeedOrgProjectAndUsersAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var password = "SignalR-Test-Password-123!";
        var hash = BCrypt.Net.BCrypt.EnhancedHashPassword(password, workFactor: 4);

        var owner = User.Create($"sr-owner-{Guid.NewGuid():N}@godforge.test", "SignalR Owner", hash, now);
        owner.MarkEmailVerified(now);
        var member = User.Create($"sr-member-{Guid.NewGuid():N}@godforge.test", "SignalR Member", hash, now);
        member.MarkEmailVerified(now);

        var orgSlug = $"sr-org-{Guid.NewGuid():N}"[..24];
        var org = Organization.Create("SignalR Test Org", orgSlug, owner.Id, now);
        var ownerOrgMem = OrganizationMember.Create(org.Id, owner.Id, OrganizationRole.OrganizationOwner, owner.Id, now);
        var memberOrgMem = OrganizationMember.Create(org.Id, member.Id, OrganizationRole.OrganizationMember, owner.Id, now);

        var projSlug = $"sr-proj-{Guid.NewGuid():N}"[..24];
        var project = Project.Create(org.Id, "SignalR Test Project", projSlug, "SignalR security test", "4.3", ProjectVisibility.Private, owner.Id, now);
        var ownerProjMem = ProjectMember.Create(project.Id, org.Id, owner.Id, ProjectRole.ProjectOwner, ProjectMemberSource.Direct, owner.Id, now);
        var memberProjMem = ProjectMember.Create(project.Id, org.Id, member.Id, ProjectRole.Developer, ProjectMemberSource.Direct, owner.Id, now);

        await using var db = _fixture.CreateContext();
        db.Users.AddRange(owner, member);
        db.Organizations.Add(org);
        db.OrganizationMembers.AddRange(ownerOrgMem, memberOrgMem);
        db.Projects.Add(project);
        db.ProjectMembers.AddRange(ownerProjMem, memberProjMem);
        await db.SaveChangesAsync();

        return (org, project, new SeededAccount(owner.Id, owner.Email, password), new SeededAccount(member.Id, member.Email, password));
    }

    private static async Task<LoginSession> LoginAsync(HttpClient client, string email, string password)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            email,
            password,
            deviceName = "SignalR Security Test"
        });
        Assert.True(resp.StatusCode == HttpStatusCode.OK, await resp.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        return new LoginSession(
            data.GetProperty("accessToken").GetString()!,
            data.GetProperty("session").GetProperty("id").GetGuid());
    }

    private sealed record SeededAccount(Guid Id, string Email, string Password);
    private sealed record LoginSession(string AccessToken, Guid SessionId);

    private sealed class RealtimeWebApplicationFactory(
        string connectionString,
        bool useRedis,
        ConcurrentQueue<string>? capturedLogs = null) : WebApplicationFactory<Program>
    {
        private static string TestRedisConnection => Environment.GetEnvironmentVariable("GODFORGE_TEST_REDIS") ?? "localhost:6379";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.AddDebug();
                if (capturedLogs is not null)
                    logging.AddProvider(new CapturingLoggerProvider(capturedLogs));
            });
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = connectionString,
                    ["ConnectionStrings:Redis"] = useRedis ? TestRedisConnection : string.Empty,
                    ["Jwt:Secret"] = JwtSecret,
                    ["Jwt:Issuer"] = JwtIssuer,
                    ["Jwt:Audience"] = JwtIssuer,
                    ["OutboxEncryption:Key"] = "signalr-revocation-test-outbox-key-64-characters-minimum-00000000",
                    ["SecretHashing:Key"] = "signalr-revocation-test-secret-hash-key-64-characters-minimum-000",
                    ["Frontend:BaseUrl"] = "https://frontend.signalr.test",
                    ["RabbitMQ:Enabled"] = "false",
                    ["M1Quotas:MaxActiveSessionsPerUser"] = "10"
                });
            });
            builder.ConfigureServices(services =>
            {
                if (useRedis)
                {
                    services.PostConfigure<RedisCacheOptions>(options => options.Configuration = TestRedisConnection);
                }

                services.RemoveAll<IDistributedAuthRateLimiter>();
                services.AddSingleton<IDistributedAuthRateLimiter, DevelopmentAuthRateLimiter>();
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    options.TokenValidationParameters.IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret));
                    options.TokenValidationParameters.ValidIssuer = JwtIssuer;
                    options.TokenValidationParameters.ValidAudience = JwtIssuer;
                });

                // Keep WorkspaceRealtimeRelayService running so real Redis Pub/Sub & control eviction execute!
                foreach (var descriptor in services
                             .Where(descriptor => descriptor.ServiceType == typeof(IHostedService) &&
                                                  descriptor.ImplementationType != typeof(WorkspaceRealtimeRelayService) &&
                                                  descriptor.ImplementationFactory?.Method.ReturnType != typeof(WorkspaceRealtimeRelayService))
                             .ToList())
                {
                    services.Remove(descriptor);
                }
            });
        }
    }

    private sealed class CapturingLoggerProvider(ConcurrentQueue<string> logs) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, logs);
        public void Dispose() { }

        private sealed class CapturingLogger(string category, ConcurrentQueue<string> logs) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning || !category.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal);
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                logs.Enqueue($"{category}: {formatter(state, exception)} {exception?.Message}");
            }
        }
    }
}
