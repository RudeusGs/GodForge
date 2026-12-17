using GodForge.Application.Common.Interfaces;
using GodForge.Application.Common.Models;
using GodForge.Application.Common.Models.Messages;
using GodForge.Application.Features.Profiles;
using GodForge.Domain.Entities.Core;
using GodForge.Domain.Entities.Identity;
using GodForge.Domain.Entities.Ops;
using GodForge.Domain.Entities.Repo;
using GodForge.Domain.Enums;
using GodForge.Infrastructure;
using GodForge.Infrastructure.HostedGit;
using GodForge.Infrastructure.Persistence;
using GodForge.Infrastructure.Persistence.Repositories.Profiles;
using GodForge.IntegrationTests.Persistence;
using GodForge.Worker;
using GodForge.Worker.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace GodForge.IntegrationTests.Profiles;

[Collection(PostgresPersistenceCollection.CollectionName)]
public sealed class UserProfileSystemIntegrationTests(PostgresPersistenceFixture fixture)
{
    private ServiceProvider BuildServices(IHostedGitService? hostedGit = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = fixture.ConnectionString,
                ["OutboxEncryption:Key"] = new string('x', 64),
                ["MinIO:Enabled"] = "false",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddInfrastructure(configuration);
        services.AddWorkerServices();
        if (hostedGit is not null)
            services.AddSingleton(hostedGit);
        return services.BuildServiceProvider();
    }

    private static RepositoryCommitDto MakeCommit(string shaPrefix, string email, DateTimeOffset ts, long? providerAuthorId = null, int parentCount = 1)
    {
        var sha = shaPrefix.PadRight(40, '0')[..40];
        var parents = Enumerable.Range(1, parentCount).Select(i => $"p{i}{shaPrefix}".PadRight(40, '1')[..40]).ToArray();
        return new RepositoryCommitDto(sha, sha[..8], $"Commit {shaPrefix}", "Author", ts, parents, new string('b', 40), email, providerAuthorId);
    }

    [Fact]
    public async Task GitEmailAttribution_IsCaseInsensitive_AndBlocksUnverifiedEmails()
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = fixture.CreateContext();

        var verifiedUser = User.Create($"MixedCase.{Guid.NewGuid():N}@Example.Test", "Verified Dev", "hash", now);
        verifiedUser.MarkEmailVerified(now);
        var unverifiedUser = User.Create($"unverified.{Guid.NewGuid():N}@example.test", "Unverified Dev", "hash", now);

        var org = Organization.Create("AttrOrg", $"attr-{Guid.NewGuid():N}", verifiedUser.Id, now);
        var project = Project.Create(org.Id, "AttrProj", "attr-proj", null, "4.4", ProjectVisibility.Private, verifiedUser.Id, now);
        var repo = GitRepository.CreateHosted(project.Id, "https://forgejo.example/s/attr.git", Guid.NewGuid().ToString("N"), "main", false, now);
        repo.UpdateGitRepositoryStatus(GitRepositoryStatus.Ready, now);

        db.Users.AddRange(verifiedUser, unverifiedUser);
        db.Organizations.Add(org);
        db.Projects.Add(project);
        db.GitRepositories.Add(repo);
        db.OrganizationMembers.Add(OrganizationMember.CreateOwner(org.Id, verifiedUser.Id, now));
        db.ProjectMembers.Add(ProjectMember.Create(project.Id, org.Id, verifiedUser.Id, ProjectRole.ProjectOwner, ProjectMemberSource.Direct, verifiedUser.Id, now));
        await db.SaveChangesAsync();

        var store = new HostedWebhookStore(db);
        var lowerEmailCommit = MakeCommit($"a{Guid.NewGuid():N}"[..10], verifiedUser.Email.ToLowerInvariant(), now.AddHours(-2));
        var unverifiedCommit = MakeCommit($"b{Guid.NewGuid():N}"[..10], unverifiedUser.Email.ToLowerInvariant(), now.AddHours(-1));

        var save = await store.SaveHistoricalCommitsAsync(repo.Id, project.Id, [lowerEmailCommit, unverifiedCommit], true, now, default);
        await db.SaveChangesAsync();

        Assert.Equal(2, save.NewlyPersistedCommits);
        Assert.Equal(1, save.NewlyAttributedContributions);

        var verifiedCount = await db.Contributions.CountAsync(c => c.UserId == verifiedUser.Id && c.Category == ContributionCategories.Git);
        var unverifiedCount = await db.Contributions.CountAsync(c => c.UserId == unverifiedUser.Id);
        Assert.Equal(1, verifiedCount);
        Assert.Equal(0, unverifiedCount);
    }

    [Fact]
    public async Task RepositorySyncHandler_IngestsMultiCommitPush_MultiPageHistory_DeduplicatesBranches_AndResumesAfterRestart()
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = fixture.CreateContext();

        var owner = User.Create($"hist.{Guid.NewGuid():N}@example.test", "History Dev", "hash", now);
        owner.MarkEmailVerified(now);
        var org = Organization.Create("HistOrg", $"hist-{Guid.NewGuid():N}", owner.Id, now);
        var project = Project.Create(org.Id, "HistProj", "hist-proj", null, "4.4", ProjectVisibility.Private, owner.Id, now);
        var providerId = Guid.NewGuid().ToString("N");
        var repo = GitRepository.CreateHosted(project.Id, "https://forgejo.example/s/hist.git", providerId, "main", false, now);
        repo.UpdateGitRepositoryStatus(GitRepositoryStatus.Ready, now);

        db.Users.Add(owner);
        db.Organizations.Add(org);
        db.Projects.Add(project);
        db.GitRepositories.Add(repo);
        db.OrganizationMembers.Add(OrganizationMember.CreateOwner(org.Id, owner.Id, now));
        db.ProjectMembers.Add(ProjectMember.Create(project.Id, org.Id, owner.Id, ProjectRole.ProjectOwner, ProjectMemberSource.Direct, owner.Id, now));
        await db.SaveChangesAsync();

        // Build 65 commits (page 1 = 50, page 2 = 15) + a feature branch sharing the first 5 commits!
        var allMainCommits = Enumerable.Range(0, 65)
            .Select(i => MakeCommit($"{i:x4}abcd", owner.Email.ToLowerInvariant(), now.AddDays(-i - 1)))
            .ToList();
        var newestSha = allMainCommits[0].Sha;
        var featureBranchCommits = allMainCommits.Take(5).ToList(); // Exact same SHAs on another branch -> must NOT double count!

        var failPage2Once = true;
        var mockProvider = new Mock<IHostedGitService>();
        mockProvider.Setup(p => p.BranchesAsync(providerId, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new RepositoryBranchDto("main", newestSha, true, false),
                new RepositoryBranchDto("feature/shared", newestSha, false, false),
            ]);
        mockProvider.Setup(p => p.CommitsAsync(providerId, "main", 1, RepositorySyncHandler.CommitPageSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync(allMainCommits.Take(50).ToList());
        mockProvider.Setup(p => p.CommitsAsync(providerId, "main", 2, RepositorySyncHandler.CommitPageSize, It.IsAny<CancellationToken>()))
            .Returns<string, string, int, int, CancellationToken>((_, _, _, _, _) =>
            {
                if (failPage2Once)
                {
                    failPage2Once = false;
                    throw new HostedGitException("FORGEJO_UNAVAILABLE", retryable: true);
                }
                return Task.FromResult<IReadOnlyList<RepositoryCommitDto>>(allMainCommits.Skip(50).ToList());
            });
        mockProvider.Setup(p => p.CommitsAsync(providerId, "main", 3, RepositorySyncHandler.CommitPageSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        mockProvider.Setup(p => p.CommitsAsync(providerId, "feature/shared", 1, RepositorySyncHandler.CommitPageSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync(featureBranchCommits);

        // Attempt 1: fails on page 2 -> page 1 (50 commits) & checkpoint page 2 must survive restart!
        var job1 = Job.Create(project.Id, repo.Id, JobType.FetchRepository, "repository.sync", 0, null, $"bf1:{Guid.NewGuid():N}", 3, owner.Id, "corr-1", now, now);
        db.Jobs.Add(job1);
        await db.SaveChangesAsync();

        var msg1 = new RepositorySyncJobMessage
        {
            JobId = job1.Id,
            ProjectId = project.Id,
            OrganizationId = org.Id,
            RepositoryId = repo.Id,
            Branch = "main",
            FullBackfill = true,
            InputHash = job1.IdempotencyKey,
            CorrelationId = "corr-1",
            CreatedAt = now
        };

        await using var sp = BuildServices(mockProvider.Object);
        await using (var s1 = sp.CreateAsyncScope())
        {
            await s1.ServiceProvider.GetRequiredService<RepositorySyncHandler>().HandleAsync(msg1, default);
        }

        await using (var check1 = fixture.CreateContext())
        {
            var persistedAfterCrash = await check1.GitCommits.CountAsync(c => c.RepositoryId == repo.Id);
            var repoAfterCrash = await check1.GitRepositories.SingleAsync(r => r.Id == repo.Id);
            Assert.Equal(50, persistedAfterCrash);
            Assert.Equal(2, repoAfterCrash.HistoryCheckpointPage);
        }

        // Attempt 2 (restart/retry): resumes at checkpoint page 2 and completes all 65 commits + feature branch dedup
        var job2 = Job.Create(project.Id, repo.Id, JobType.FetchRepository, "repository.sync", 0, null, $"bf2:{Guid.NewGuid():N}", 3, owner.Id, "corr-2", now, now);
        db.Jobs.Add(job2);
        await db.SaveChangesAsync();

        var msg2 = msg1 with { JobId = job2.Id, InputHash = job2.IdempotencyKey, CorrelationId = "corr-2" };
        await using (var s2 = sp.CreateAsyncScope())
        {
            await s2.ServiceProvider.GetRequiredService<RepositorySyncHandler>().HandleAsync(msg2, default);
        }

        // Duplicate sync run must be idempotent (zero duplicate contributions)
        var job3 = Job.Create(project.Id, repo.Id, JobType.FetchRepository, "repository.sync", 0, null, $"bf3:{Guid.NewGuid():N}", 3, owner.Id, "corr-3", now, now);
        db.Jobs.Add(job3);
        await db.SaveChangesAsync();
        await using (var s3 = sp.CreateAsyncScope())
        {
            await s3.ServiceProvider.GetRequiredService<RepositorySyncHandler>().HandleAsync(msg1 with { JobId = job3.Id, InputHash = job3.IdempotencyKey }, default);
        }

        await using var finalDb = fixture.CreateContext();
        var totalCommits = await finalDb.GitCommits.CountAsync(c => c.RepositoryId == repo.Id);
        var totalContribs = await finalDb.Contributions.CountAsync(c => c.UserId == owner.Id && c.RepositoryId == repo.Id);
        var finalRepo = await finalDb.GitRepositories.SingleAsync(r => r.Id == repo.Id);

        Assert.Equal(65, totalCommits);
        Assert.Equal(65, totalContribs); // Multi-branch + duplicate delivery did NOT double count!
        Assert.True(finalRepo.HistoryIsComplete);
        Assert.Equal("completed", finalRepo.HistoryBackfillStatus);
        Assert.Equal(newestSha, finalRepo.CurrentCommitHash); // HEAD was NOT overwritten by older historical commits!
    }

    [Fact]
    public async Task Contributions_RespectTimezones_LeapYear_HistoricalPreRegistration_AndNeverLeakPrivateIds()
    {
        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        await using var db = fixture.CreateContext();

        var owner = User.Create($"tz.{Guid.NewGuid():N}@example.test", "Timezone Dev", "hash", now);
        owner.MarkEmailVerified(now);
        var outsider = User.Create($"out.{Guid.NewGuid():N}@example.test", "Outsider", "hash", now);
        outsider.MarkEmailVerified(now);

        var org = Organization.Create("PrivateStudio", $"priv-{Guid.NewGuid():N}", owner.Id, now);
        var secretProject = Project.Create(org.Id, "TopSecretGame", "top-secret", null, "4.4", ProjectVisibility.Private, owner.Id, now);
        var secretRepo = GitRepository.CreateHosted(secretProject.Id, "https://forgejo.example/s/secret.git", Guid.NewGuid().ToString("N"), "main", false, now);

        var profile = UserProfile.Create(owner.Id, "Bio", "Asia/Ho_Chi_Minh", "vi-VN", null, now);
        profile.Update("Bio", "Asia/Ho_Chi_Minh", "vi-VN", null, null, null, null, null, null, "public", showPrivateContributions: true, now);

        db.Users.AddRange(owner, outsider);
        db.UserProfiles.Add(profile);
        db.Organizations.Add(org);
        db.Projects.Add(secretProject);
        db.GitRepositories.Add(secretRepo);
        db.OrganizationMembers.Add(OrganizationMember.CreateOwner(org.Id, owner.Id, now));
        db.ProjectMembers.Add(ProjectMember.Create(secretProject.Id, org.Id, owner.Id, ProjectRole.ProjectOwner, ProjectMemberSource.Direct, owner.Id, now));
        // Outsider has a stale ProjectMember row while their OrganizationMember is REMOVED -> canonical auth MUST deny!
        var removedOrgMember = OrganizationMember.Create(org.Id, outsider.Id, OrganizationRole.OrganizationMember, owner.Id, now);
        removedOrgMember.Change(OrganizationRole.OrganizationMember, MembershipStatus.Removed, owner.Id, 1, now);
        db.OrganizationMembers.Add(removedOrgMember);
        db.ProjectMembers.Add(ProjectMember.Create(secretProject.Id, org.Id, outsider.Id, ProjectRole.Developer, ProjectMemberSource.Direct, owner.Id, now));

        var historicalTime = now.AddMonths(-1);
        var finding = GodForge.Domain.Entities.Collab.FindingState.Create(secretProject.Id, "test", "RULE", null, null, null, "low", historicalTime);
        db.FindingStates.Add(finding);
        foreach (var (previous, next) in new[] { ("open", "in_progress"), ("in_progress", "resolved"), ("resolved", "resolved") })
            db.FindingStatusHistories.Add(GodForge.Domain.Entities.Collab.FindingStatusHistory.Create(
                finding.Id, previous, next, owner.Id, null, null, historicalTime));
        // 1. Timezone boundary commit: 2026-05-10T18:30:00Z = May 10 in UTC, May 11 in Asia/Ho_Chi_Minh (+07:00)
        // 2. Leap year commit: 2024-02-29T10:00:00Z
        // 3. Pre-registration historical commit: 2022-06-15T10:00:00Z
        db.Contributions.AddRange(
            Contribution.Create(owner.Id, secretProject.Id, secretRepo.Id, "commit_created", "git", $"{secretRepo.Id:N}:aaa1", new DateTimeOffset(2026, 5, 10, 18, 30, 0, TimeSpan.Zero), AttributionSources.EmailVerified, now),
            Contribution.Create(owner.Id, secretProject.Id, secretRepo.Id, "commit_created", "git", $"{secretRepo.Id:N}:bbb2", new DateTimeOffset(2024, 2, 29, 10, 0, 0, TimeSpan.Zero), AttributionSources.EmailVerified, now),
            Contribution.Create(owner.Id, secretProject.Id, secretRepo.Id, "commit_created", "git", $"{secretRepo.Id:N}:ccc3", new DateTimeOffset(2022, 6, 15, 10, 0, 0, TimeSpan.Zero), AttributionSources.EmailVerified, now)
        );
        await db.SaveChangesAsync();

        await using var sp = BuildServices();
        await using var scope = sp.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IContributionQueryService>();

        // Scenario 8: UTC vs Asia/Ho_Chi_Minh date boundary
        var utcCal = await queries.GetContributionCalendarAsync(owner.Id, owner.Id, new ContributionQueryParams("year", 2026, "UTC"));
        var vnCal = await queries.GetContributionCalendarAsync(owner.Id, owner.Id, new ContributionQueryParams("year", 2026, "Asia/Ho_Chi_Minh"));
        Assert.Equal(1, utcCal!.DeveloperInsights.FindingsResolved);
        Assert.Equal(1, utcCal.Days.Single(d => d.Date == "2026-05-10").Count);
        Assert.Equal(0, utcCal.Days.Single(d => d.Date == "2026-05-11").Count);
        Assert.Equal(0, vnCal!.Days.Single(d => d.Date == "2026-05-10").Count);
        Assert.Equal(1, vnCal.Days.Single(d => d.Date == "2026-05-11").Count);

        // Scenario 9: Leap year 2024 has 366 days including 2024-02-29
        var leapCal = await queries.GetContributionCalendarAsync(owner.Id, owner.Id, new ContributionQueryParams("year", 2024, "UTC"));
        Assert.Equal(366, leapCal!.Days.Count);
        Assert.Equal(1, leapCal.Days.Single(d => d.Date == "2024-02-29").Count);

        // Scenario 10: Historical contribution BEFORE registration (2022) appears in AvailableYears
        Assert.Contains(2022, utcCal.AvailableYears);

        // Scenarios 11 & 12: Revoked org member viewing owner's public profile gets anonymous count ONLY and ZERO ProjectId/OrganizationId/RepositoryId/names!
        var outsiderCal = await queries.GetContributionCalendarAsync(owner.Id, outsider.Id, new ContributionQueryParams("year", 2026, "UTC"));
        var outsiderTimeline = await queries.GetContributionTimelineAsync(owner.Id, outsider.Id, new ContributionTimelineQueryParams("year", 2026, null, "UTC", "all", null, 20));
        Assert.NotNull(outsiderCal);
        Assert.Equal(0, outsiderCal.DeveloperInsights.TotalUserInitiatedActions);
        Assert.Equal(1, outsiderCal.TotalContributions);
        Assert.Equal(1, outsiderCal.ActivityOverview.PrivateContributionsCount);
        Assert.Empty(outsiderCal.ActivityOverview.Repositories);

        var timelineItem = outsiderTimeline!.Groups.SelectMany(g => g.Items).Single();
        Assert.True(timelineItem.IsPrivateAnonymous);
        Assert.Null(timelineItem.ProjectId);
        Assert.Null(timelineItem.OrganizationId);
        Assert.Null(timelineItem.RepositoryId);
        Assert.Null(timelineItem.ProjectName);
        Assert.Null(timelineItem.RepositoryName);
    }

    [Fact]
    public async Task SocialPrivacy_ConcurrentFollowAndStar_ReadmeConcurrency_ProfilePatch_Usernames_AndPinsOver30Projects()
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = fixture.CreateContext();

        var owner = User.Create($"soc1.{Guid.NewGuid():N}@example.test", "Same Name", "hash", now);
        owner.MarkEmailVerified(now);
        var other = User.Create($"soc2.{Guid.NewGuid():N}@example.test", "Same Name", "hash", now);
        other.MarkEmailVerified(now);

        var ownerProfile = UserProfile.Create(owner.Id, "Initial Bio", "Asia/Ho_Chi_Minh", "vi-VN", null, now);
        ownerProfile.Update("Initial Bio", "Asia/Ho_Chi_Minh", "vi-VN", null, null, null, null, null, null, "private", false, now);

        var org = Organization.Create("BigOrg", $"big-{Guid.NewGuid():N}", owner.Id, now);
        db.Users.AddRange(owner, other);
        db.UserProfiles.Add(ownerProfile);
        db.Organizations.Add(org);
        db.OrganizationMembers.Add(OrganizationMember.CreateOwner(org.Id, owner.Id, now));
        db.ForgejoIdentities.Add(ForgejoIdentity.Bind(owner.Id, Random.Shared.NextInt64(1000, long.MaxValue), "forgejo-login-immutable", now));

        // Create 35 projects (> 30) to verify pagination & pin outside page 1!
        var projects = new List<Project>();
        for (var i = 1; i <= 35; i++)
        {
            var p = Project.Create(org.Id, $"Project {i:00}", $"proj-{i:00}-{Guid.NewGuid():N}"[..24], null, "4.4", ProjectVisibility.Private, owner.Id, now.AddMinutes(-i));
            projects.Add(p);
            db.Projects.Add(p);
            db.ProjectMembers.Add(ProjectMember.Create(p.Id, org.Id, owner.Id, ProjectRole.ProjectOwner, ProjectMemberSource.Direct, owner.Id, now));
        }
        await db.SaveChangesAsync();

        await using var sp = BuildServices();

        // Scenarios 15, 16, 17: Backfill colliding usernames + rename without touching ForgejoIdentity + previous-username redirect!
        await using (var s = sp.CreateAsyncScope())
        {
            var profileSvc = s.ServiceProvider.GetRequiredService<IProfileService>();
            var u1 = await profileSvc.EnsureUserHasUsernameAsync(owner.Id, owner.DisplayName, now);
            var u2 = await profileSvc.EnsureUserHasUsernameAsync(other.Id, other.DisplayName, now);
            Assert.NotEqual(u1.ToLowerInvariant(), u2.ToLowerInvariant());
            Assert.DoesNotContain("@", u1);

            var renamed = await profileSvc.UpdateUsernameAsync(owner.Id, $"renamed-{Guid.NewGuid():N}"[..18], now.AddSeconds(5));
            Assert.True(renamed.IsSuccess);

            var resolvedOld = await profileSvc.ResolveUsernameAsync(u1);
            Assert.NotNull(resolvedOld);
            Assert.Equal(owner.Id, resolvedOld.UserId);
            Assert.Equal(renamed.Value, resolvedOld.CanonicalUsername);
            Assert.Equal(u1, resolvedOld.RedirectedFromUsername);

            // ForgejoIdentity login remains completely untouched!
            await using var verifyDb = fixture.CreateContext();
            var fi = await verifyDb.ForgejoIdentities.SingleAsync(f => f.UserId == owner.Id);
            Assert.Equal("forgejo-login-immutable", fi.Login);
        }

        // Scenario 13: Private profile cannot be followed (404 PROFILE_NOT_FOUND)
        await using (var s = sp.CreateAsyncScope())
        {
            var social = s.ServiceProvider.GetRequiredService<IProfileSocialService>();
            var followRes = await social.SetFollowAsync(other.Id, owner.Id, true, now);
            Assert.False(followRes.IsSuccess);
            Assert.Equal("PROFILE_NOT_FOUND", followRes.Error!.Code);
        }

        // Scenario 21: Profile update without timezone/locale preserves existing Asia/Ho_Chi_Minh and vi-VN!
        await using (var s = sp.CreateAsyncScope())
        {
            var profileSvc = s.ServiceProvider.GetRequiredService<IProfileService>();
            var patched = await profileSvc.UpdateProfileAsync(
                owner.Id,
                new UpdateProfilePatch(
                    null, false, "Updated Bio Only", true,
                    null, false, null, false, null, false, null, false,
                    null, false, null, false,
                    null, false, // HasTimezone = false
                    null, false, // HasLocale = false
                    "public", true, null, false),
                now.AddMinutes(1));
            Assert.True(patched.IsSuccess);
            Assert.Equal("Updated Bio Only", patched.Value!.Bio);
            Assert.Equal("Asia/Ho_Chi_Minh", patched.Value.Timezone);
            Assert.Equal("vi-VN", patched.Value.Locale);
        }

        // Scenario 14: Concurrent follow & star requests are idempotent with exact DB count = 1
        var starTargetProject = projects[0].Id;
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var sc = sp.CreateAsyncScope();
            var social = sc.ServiceProvider.GetRequiredService<IProfileSocialService>();
            var fRes = await social.SetFollowAsync(other.Id, owner.Id, true, now.AddMinutes(2));
            Assert.True(fRes.IsSuccess);
            var sRes = await social.SetProjectStarAsync(owner.Id, starTargetProject, true, now.AddMinutes(2));
            Assert.True(sRes.IsSuccess);
        }));
        await using (var checkSocial = fixture.CreateContext())
        {
            Assert.Equal(1, await checkSocial.UserFollowers.CountAsync(f => f.FollowerId == other.Id && f.FollowingId == owner.Id));
            Assert.Equal(1, await checkSocial.UserStars.CountAsync(s => s.UserId == owner.Id && s.ProjectId == starTargetProject));
        }

        // Scenario 20: Concurrent README update enforces ExpectedVersion & returns PROFILE_README_VERSION_CONFLICT
        await using (var s = sp.CreateAsyncScope())
        {
            var readmeSvc = s.ServiceProvider.GetRequiredService<IProfileReadmeService>();
            var r1 = await readmeSvc.UpdateReadmeAsync(owner.Id, "# V1", 0, now);
            Assert.True(r1.IsSuccess);
            Assert.Equal(1, r1.Value!.ReadmeVersion);

            var r2 = await readmeSvc.UpdateReadmeAsync(owner.Id, "# V2", 1, now.AddSeconds(1));
            Assert.True(r2.IsSuccess);
            Assert.Equal(2, r2.Value!.ReadmeVersion);

            var stale = await readmeSvc.UpdateReadmeAsync(owner.Id, "# Stale overwrite", 1, now.AddSeconds(2));
            Assert.False(stale.IsSuccess);
            Assert.Equal("PROFILE_README_VERSION_CONFLICT", stale.Error!.Code);
        }

        // Scenarios 22, 23, 24: >30 projects paginated + pin #35 outside page 1 + atomic failure preserves existing pins!
        await using (var s = sp.CreateAsyncScope())
        {
            var resSvc = s.ServiceProvider.GetRequiredService<IProfileResourceService>();
            var page1 = await resSvc.GetProjectsAsync(owner.Id, owner.Id, new ProfileProjectsQueryParams(Page: 1, PageSize: 12));
            var page3 = await resSvc.GetProjectsAsync(owner.Id, owner.Id, new ProfileProjectsQueryParams(Page: 3, PageSize: 12));
            Assert.Equal(35, page1!.TotalCount);
            Assert.Equal(12, page1.Items.Count);
            Assert.Equal(11, page3!.Items.Count);

            var project35Id = projects[34].Id;
            var pinOk = await resSvc.UpdatePinsAsync(owner.Id, [new ProfilePinInputDto("project", project35Id)], now);
            Assert.True(pinOk.IsSuccess);

            var pins = await resSvc.GetPinsAsync(owner.Id, owner.Id);
            Assert.Single(pins!);
            Assert.Equal(project35Id, pins![0].Project!.Id);

            // Attempt to replace with an unauthorized project -> MUST fail and preserve existing pin #35!
            var pinFail = await resSvc.UpdatePinsAsync(owner.Id, [new ProfilePinInputDto("project", Guid.NewGuid())], now);
            Assert.False(pinFail.IsSuccess);

            var pinsAfterFail = await resSvc.GetPinsAsync(owner.Id, owner.Id);
            Assert.Single(pinsAfterFail!);
            Assert.Equal(project35Id, pinsAfterFail![0].Project!.Id);
        }
    }
}
